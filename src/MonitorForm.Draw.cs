using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;
using WinTimer = System.Windows.Forms.Timer;

partial class MonitorForm
{
    #region Ubicación y dibujo
    List<string> VisibleItems()
    {
        var keys = new List<string> { "neo" }; // el isotipo de Neo, siempre a la izquierda de todo: abre los ajustes
        if (Config.Flag("ShowResources")) keys.Add("res");
        if (Config.Flag("ShowJira") && jira.Configured) keys.Add("jira");
        if (Config.Flag("ShowRepos") && repos.Any(r => r.Changes > 0)) keys.Add("wt");
        if (Updater.Available) keys.Add("update");
        if (Config.Flag("ShowMeeting") && calendarConfigured) keys.Add("meet");
        return keys;
    }

    void Reposition()
    {
        if (taskbar.Width == 0) return;
        var size = ComputeLayout();
        int margin = (int)(8 * scale), x, y;
        if (vertical)
        {
            size.Width = Math.Min(size.Width, taskbar.Width - 4);
            x = taskbar.Left + (taskbar.Width - size.Width) / 2;
            y = taskbar.Top + margin;
        }
        else
        {
            size.Height = Math.Min(size.Height, taskbar.Height - 4);
            // Posición elegida arrastrando el widget; siempre dentro de la barra.
            offset = Math.Max(0, Math.Min(offset, taskbar.Width - size.Width - 2 * margin));
            x = taskbar.Left + margin + offset;
            y = taskbar.Top + (taskbar.Height - size.Height) / 2;
        }
        var bounds = new Rectangle(new Point(x, y), size);
        if (bounds != Bounds) Bounds = bounds;
    }

    // Medidas del botón de Inicio de Windows 11: fondo de 40 × 40 px con el ícono de 24 px centrado (8 px de relleno)
    // y esquinas de 4 px. Los indicadores van pegados y del mismo ancho; solo la barra separa el logo de Neo del resto.
    // En taskbars más bajos (Windows 10, íconos pequeños) todo se achica para caber en la barra real.
    float BoxH
    {
        get
        {
            float bar = vertical ? taskbar.Width : taskbar.Height;
            return bar > 0 ? Math.Min(40 * scale, bar - 4 * scale) : 40 * scale;
        }
    }
    float SeparatorSpace { get { return 9 * scale; } }
    float HPad { get { return 10 * scale; } }
    float GlyphSize { get { return 16 * scale; } }

    // Los indicadores entran y salen animando su ancho, así los demás se acomodan sin saltos.
    Size ComputeLayout()
    {
        layout.Clear();
        separatorAlpha = Math.Min(presence["neo"], Order.Where(k => k != "neo").Max(k => presence[k]));
        using (var probe = new Bitmap(1, 1))
        using (var g = Graphics.FromImage(probe))
        {
            float pos = 0;
            bool separated = false;
            foreach (var k in Order)
            {
                float p = presence[k];
                if (p <= 0.001f) continue;
                float e = Anim.EaseInOut(p);
                if (k != "neo" && !separated && layout.Any(i => i.Key == "neo"))
                {
                    pos += SeparatorSpace * separatorAlpha;
                    separated = true;
                }
                float size = (vertical ? BoxH : ItemWidth(g, k)) * e;
                layout.Add(new KeyValuePair<string, RectangleF>(k, vertical ? new RectangleF(0, pos, BoxH, size) : new RectangleF(pos, 0, size, BoxH)));
                pos += size;
            }
            int box = (int)Math.Ceiling(BoxH), length = Math.Max(1, (int)Math.Ceiling(pos));
            return vertical ? new Size(box, length) : new Size(length, box);
        }
    }

    // Ancho del isotipo de Neo: es dos veces más ancho que alto, así que a 24 px queda de 12 de alto, el peso visual
    // de un glifo de 16.
    float NeoWidth { get { return 24 * scale; } }

    float ItemWidth(Graphics g, string key)
    {
        // Todos los botones miden lo mismo que uno con un glifo de 16 px (CPU y RAM también), salvo el logo.
        // Solo el calendario lleva texto, y solo cuando hay una reunión en curso o cerca.
        // Relleno horizontal de 10 px a cada lado.
        if (vertical) return BoxH;
        if (key == "neo") return HPad + NeoWidth + HPad;
        if (key != "meet" || Line(key) == "") return HPad + GlyphSize + HPad;
        return HPad + GlyphSize + 6 * scale + Measure(g, Line(key)) + HPad + 2 * scale;
    }

    float Measure(Graphics g, string text)
    {
        return g.MeasureString(text, textFont, PointF.Empty, StringFormat.GenericTypographic).Width;
    }

    // Texto corto junto al ícono; el detalle está en el panel y el estado en el punto de color.
    string Line(string key)
    {
        if (key != "meet") return "";
        bool inProgress;
        var m = CurrentMeeting(out inProgress);
        if (m == null) return "";
        // El nombre de la reunión y, si no ha empezado, cuánto falta.
        return inProgress ? Fmt.Cut(m.Title, 24) : Fmt.Cut(m.Title, 16) + " · " + Fmt.Until(m.Start - DateTime.Now);
    }

    // Mismo color que el texto nativo del taskbar.
    Color Fg() { return lightTheme ? Color.Black : Color.White; }

    // Cómo se ve la columna de un valor: su alto en cuartos de píxel y su color (ver DrawBar).
    int BarLook(float v)
    {
        float h = (float)Math.Round(16 * scale), filled = h * Anim.Clamp(v / 100f);
        int height = filled < 0.5f ? 0 : (int)Math.Round(4 * Math.Max(filled, Math.Round(4 * scale)));
        return height * 4 + (v >= 85 ? 2 : v >= 60 ? 1 : 0);
    }

    static Color Level(float v, Color normal) { return v >= 85 ? High : v >= 60 ? Warn : normal; }

    string ItemAt(Point screen)
    {
        var local = new PointF(screen.X - Left, screen.Y - Top);
        foreach (var item in layout) if (presence[item.Key] > 0.5f && item.Value.Contains(local)) return item.Key;
        return null;
    }

    // El ícono del calendario en la pantalla, sin el texto que lleva al lado. Si está apagado en Ajustes, el logo.
    Rectangle CalendarIcon()
    {
        var meet = AnchorFor("meet");
        var r = meet ?? AnchorFor("neo") ?? Bounds;
        if (meet.HasValue && !vertical) { r.X += (int)HPad; r.Width = (int)GlyphSize; }
        return r;
    }

    Rectangle? AnchorFor(string key)
    {
        foreach (var item in layout)
            if (item.Key == key) return Rectangle.Round(new RectangleF(Left + item.Value.X, Top + item.Value.Y, item.Value.Width, item.Value.Height));
        return null;
    }

    void Render()
    {
        if (!IsHandleCreated || Width <= 0 || Height <= 0) return;
        using (var bmp = new Bitmap(Width, Height, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(bmp))
            {
                // Alfa 1: invisible, pero la ventana sigue recibiendo el mouse.
                g.Clear(Color.FromArgb(1, 0, 0, 0));
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                Color fg = Fg();
                var extra = layout.FirstOrDefault(i => i.Key != "neo"); // la barra separadora va justo después del logo
                if (extra.Key != null && separatorAlpha > 0.01f)
                    using (var p = new Pen(Anim.Fade(Color.FromArgb(46, fg), separatorAlpha), 1))
                    {
                        float mid = SeparatorSpace * separatorAlpha / 2;
                        if (vertical) g.DrawLine(p, Width * 0.3f, extra.Value.Top - mid, Width * 0.7f, extra.Value.Top - mid);
                        else g.DrawLine(p, extra.Value.Left - mid, Height * 0.3f, extra.Value.Left - mid, Height * 0.7f);
                    }
                // Hover como los botones nativos: más claro que el taskbar, con un borde muy suave.
                Color hoverFill = lightTheme ? Color.FromArgb(180, 255, 255, 255) : Color.FromArgb(22, 255, 255, 255);
                Color hoverEdge = lightTheme ? Color.FromArgb(14, 0, 0, 0) : Color.FromArgb(18, 255, 255, 255);
                foreach (var item in layout)
                {
                    var r = item.Value;
                    float hl = highlight[item.Key] * presence[item.Key];
                    if (hl > 0.01f)
                        using (var path = Native.RoundRect(new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), 4 * scale))
                        {
                            using (var b = new SolidBrush(Anim.Fade(hoverFill, hl))) g.FillPath(b, path);
                            using (var p = new Pen(Anim.Fade(hoverEdge, hl), 1)) g.DrawPath(p, path);
                        }
                    var state = g.Save();
                    g.IntersectClip(r);
                    DrawItem(g, item.Key, r, presence[item.Key]);
                    g.Restore(state);
                }
            }
            Native.ApplyBitmap(Handle, bmp, Left, Top, 255);
        }
    }

    void DrawItem(Graphics g, string key, RectangleF r, float a)
    {
        int t = Environment.TickCount & int.MaxValue;
        float pulse = 0.35f + 0.65f * (0.5f + 0.5f * (float)Math.Cos(2 * Math.PI * (t % 1400) / 1400.0));
        Color fg = Fg();
        if (key == "res")
        {
            DrawBars(g, r, a, pulse);
            return;
        }
        if (key == "neo")
        {
            // El tono del texto de Windows 11 (TextFillColorPrimary): negro al 89 % en modo claro, blanco en oscuro.
            Color tone = lightTheme ? Color.FromArgb(228, 0, 0, 0) : Color.White;
            float w = Math.Min(NeoWidth, r.Width);
            Logos.DrawNeo(g, r, w, Anim.Fade(tone, a));
            return;
        }

        // Íconos siempre en el color del texto (se leen igual que los nativos); el estado va en un punto de color,
        // como los indicadores que Windows pone sobre los íconos de las apps.
        // El glifo de 16 px va centrado en el espacio de 24 px, igual que el anillo.
        float iconX = vertical || key != "meet" ? r.X + (r.Width - GlyphSize) / 2 : r.X + HPad;
        var icon = new RectangleF(iconX, r.Y + (r.Height - GlyphSize) / 2, GlyphSize, GlyphSize);
        Color? badge = null;
        switch (key)
        {
            case "meet":
                bool inProgress;
                var m = CurrentMeeting(out inProgress);
                DrawGlyph(g, icon, a, Icons.Calendar, fg);
                if (m != null) badge = inProgress ? Blue : (m.Start - DateTime.Now).TotalMinutes <= 5 ? Warn : (Color?)null;
                break;
            case "jira":
                DrawLogo(g, icon, a, "jira", fg); // sin punto: el conteo ya está en el texto y los errores en la tarjeta
                break;
            case "wt":
                DrawLogo(g, icon, a, "git", fg); // sin punto: el texto ya dice cuántos repos tienen cambios
                break;
            case "update":
                if (Updater.Installing) DrawSpinner(g, icon, a, Environment.TickCount);
                else { DrawGlyph(g, icon, a, Icons.Download, fg); badge = Blue; }
                break;
        }
        if (badge.HasValue) DrawBadge(g, icon, a, badge.Value, 1);
        if (!vertical && key == "meet" && Line(key) != "") DrawLine(g, key, icon.Right + 6 * scale, r, a);
    }

    // CPU y RAM como dos columnas verticales, sin texto (los porcentajes en el tooltip): a la izquierda la CPU y a la
    // derecha la memoria. Cada una de 4 × 16 px (el alto de un glifo), con las puntas redondas y 3 px entre ellas; se
    // llenan de abajo hacia arriba sobre un riel tenue, naranja desde 60 % y rojas desde 85 %. Con la CPU sobre 90 % por
    // más de 30 s, su columna late.
    void DrawBars(Graphics g, RectangleF r, float a, float pulse)
    {
        Color fg = Fg();
        float w = (float)Math.Round(4 * scale), h = (float)Math.Round(16 * scale), gap = (float)Math.Round(3 * scale);
        // En píxeles enteros y con PixelOffsetMode.Half: los bordes caen justo en el borde de un píxel y se ven nítidos.
        float x = (float)Math.Round(r.X + (r.Width - (2 * w + gap)) / 2), y = (float)Math.Round(r.Y + (r.Height - h) / 2);
        var offset = g.PixelOffsetMode;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        Color track = Color.FromArgb(lightTheme ? 45 : 60, fg);
        DrawBar(g, new RectangleF(x, y, w, h), shownCpu / 100f, Anim.Fade(track, a), Anim.Fade(Level(shownCpu, fg), a * (hotSeconds >= 30 ? pulse : 1f)));
        DrawBar(g, new RectangleF(x + w + gap, y, w, h), shownRam / 100f, Anim.Fade(track, a), Anim.Fade(Level(shownRam, fg), a));
        g.PixelOffsetMode = offset;
    }

    static void DrawBar(Graphics g, RectangleF r, float frac, Color track, Color fill)
    {
        using (var p = Pill(r)) using (var b = new SolidBrush(track)) g.FillPath(b, p);
        float h = r.Height * Math.Max(0, Math.Min(1, frac));
        if (h < 0.5f) return;
        h = Math.Max(h, r.Width); // nunca más bajo que su ancho: así la punta sigue redonda
        using (var p = Pill(new RectangleF(r.X, r.Bottom - h, r.Width, h))) using (var b = new SolidBrush(fill)) g.FillPath(b, p);
    }

    // Rectángulo vertical con las puntas en semicírculo.
    static GraphicsPath Pill(RectangleF r)
    {
        var p = new GraphicsPath();
        float d = Math.Min(r.Height, r.Width);
        p.AddArc(r.X, r.Y, d, d, 180, 180);
        p.AddArc(r.X, r.Bottom - d, d, d, 0, 180);
        p.CloseFigure();
        return p;
    }

    void DrawLogo(Graphics g, RectangleF box, float a, string key, Color color)
    {
        // El logo de Jira pesa más a la derecha (las tres flechas apuntan hacia allá): centrado por su contorno se ve
        // corrido, así que va un píxel a la izquierda para que quede centrado a la vista.
        if (key == "jira") box.Offset(-1 * scale, 0);
        // Mismo grosor de línea que los glifos de Segoe Fluent Icons a 16 px.
        Logos.Draw(g, key, box, Anim.Fade(color, a), LogoStroke * scale);
    }

    const float LogoStroke = 1f;
    // Centrado por el dibujo real del glifo y no por la caja de la fuente: la caja incluye el ascendente y el
    // descendente, y con ella el calendario quedaba un píxel arriba. El origen va en píxeles enteros para que el
    // hinting lo deje nítido.
    void DrawGlyph(Graphics g, RectangleF box, float a, string glyph, Color color)
    {
        var ink = GlyphInk(glyph);
        float x = (float)Math.Round(box.X + box.Width / 2 - (ink.X + ink.Width / 2));
        float y = (float)Math.Round(box.Y + box.Height / 2 - (ink.Y + ink.Height / 2));
        using (var b = new SolidBrush(Anim.Fade(color, a)))
            g.DrawString(glyph, glyphFont, b, x, y, StringFormat.GenericTypographic);
    }

    readonly Dictionary<string, RectangleF> glyphInks = new Dictionary<string, RectangleF>();
    RectangleF GlyphInk(string glyph)
    {
        RectangleF r;
        if (glyphInks.TryGetValue(glyph, out r)) return r;
        using (var p = new GraphicsPath())
        {
            p.AddString(glyph, glyphFont.FontFamily, (int)glyphFont.Style, glyphFont.Size, PointF.Empty, StringFormat.GenericTypographic);
            r = p.GetBounds();
        }
        return glyphInks[glyph] = r;
    }

    void DrawSpinner(Graphics g, RectangleF box, float a, int t)
    {
        float stroke = 2 * scale, inset = stroke / 2 + 0.5f * scale;
        var circle = new RectangleF(box.X + inset, box.Y + inset, box.Width - 2 * inset, box.Height - 2 * inset);
        using (var pen = new Pen(Anim.Fade(Fg(), a), stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(pen, circle, (t % 1100) * 360f / 1100 - 90, 100);
    }

    // Punto de estado en la esquina inferior derecha del ícono, con un borde del color del taskbar para separarlo.
    void DrawBadge(Graphics g, RectangleF icon, float a, Color color, float pulse)
    {
        float d = 8 * scale, ring = 1.5f * scale;
        float cx = icon.Right - 1 * scale, cy = icon.Bottom - 1 * scale;
        Color taskbarColor = lightTheme ? Color.FromArgb(238, 238, 238) : Color.FromArgb(28, 28, 28);
        using (var b = new SolidBrush(Anim.Fade(taskbarColor, a))) g.FillEllipse(b, cx - d / 2 - ring, cy - d / 2 - ring, d + 2 * ring, d + 2 * ring);
        using (var b = new SolidBrush(Anim.Fade(color, a * pulse))) g.FillEllipse(b, cx - d / 2, cy - d / 2, d, d);
    }

    void DrawLine(Graphics g, string key, float x, RectangleF r, float a)
    {
        var fmt = new StringFormat(StringFormat.GenericTypographic) { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        using (var b = new SolidBrush(Anim.Fade(Fg(), a)))
            g.DrawString(Line(key), textFont, b, new RectangleF(x, r.Y, r.Right - x, r.Height), fmt);
    }


    // Hay una app a pantalla completa. here: en la pantalla de la barra (es la que la esconde; en otra pantalla, no estorba).
    // Una ventana maximizada no cuenta, aunque su marco se salga de la pantalla o esa pantalla no tenga barra de tareas.
    bool FullscreenApp(out bool here)
    {
        here = false;
        IntPtr fg = Native.GetForegroundWindow();
        if (fg == IntPtr.Zero || Native.IsOurs(fg)) return false;
        var sb = new StringBuilder(64);
        Native.GetClassName(fg, sb, sb.Capacity);
        string cls = sb.ToString();
        if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd") return false;
        if (Native.IsZoomed(fg) && (Native.GetWindowLong(fg, -16) & 0x40000) != 0) return false; // GWL_STYLE, WS_THICKFRAME
        Native.RECT r;
        if (!Native.GetWindowRect(fg, out r)) return false;
        var screen = Screen.FromHandle(fg);
        var b = screen.Bounds;
        if (r.Left > b.Left || r.Top > b.Top || r.Right < b.Right || r.Bottom < b.Bottom) return false;
        here = screen.Bounds == Screen.FromRectangle(taskbar).Bounds;
        return true;
    }
    #endregion

}
