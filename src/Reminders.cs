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

// Los avisos de las reuniones: una tarjeta junto al ícono del calendario, con una flecha que lo apunta, a la hora de cada recordatorio del evento y al empezar. No le
// quita el teclado a nadie y se va sola.
class Reminders : Form
{
    class Alert { public Meeting M; public DateTime Until; }

    const int LateMinutes = 5; // si a la hora no se pudo mostrar (equipo suspendido, pantalla completa), hasta cuándo vale
    public float S = 1;
    public Action<Meeting> Join;
    readonly HashSet<string> done = new HashSet<string>();
    readonly List<Alert> alerts = new List<Alert>();
    readonly List<KeyValuePair<RectangleF, KeyValuePair<string, Action>>> hits = new List<KeyValuePair<RectangleF, KeyValuePair<string, Action>>>();
    Font bold, body, icons;
    string hover;
    bool light;
    Rectangle anchor;
    // La sombra va en otra ventana, que deja pasar los clics: cae sobre los íconos de la barra.
    readonly FloatWindow shadow = new FloatWindow();
    string shadowFor;
    Point origin; // dónde empieza la tarjeta dentro de la ventana: la flecha ocupa el lado de la barra
    uint edge;

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern bool PlaySound(string sound, IntPtr module, uint flags);

    public Reminders()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x80 | 0x80000 | 0x08000000 | 0x8; // TOOLWINDOW | LAYERED | NOACTIVATE | TOPMOST
            return cp;
        }
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x21) { m.Result = (IntPtr)3; return; } // WM_MOUSEACTIVATE → MA_NOACTIVATE
        base.WndProc(ref m);
    }

    // Las reuniones que toca avisar ahora; cada aviso sale una sola vez, y si la reunión cambia de hora, otra vez.
    public static List<Meeting> Due(IEnumerable<Meeting> all, DateTime now, HashSet<string> done)
    {
        var list = new List<Meeting>();
        foreach (var m in all)
        {
            if (m.Declined || (m.End > m.Start && now >= m.End)) continue; // las que no duran nada (un recordatorio) también avisan
            bool due = false;
            foreach (int min in (m.Whole ? m.Reminders : m.Reminders.Concat(new[] { 0 })).Distinct())
            {
                var at = m.Start.AddMinutes(-min);
                if (now < at || (now - at).TotalMinutes >= LateMinutes || (min > 0 && now >= m.Start)) continue;
                due |= done.Add(m.Id + "|" + m.Start.Ticks + "|" + min);
            }
            if (due) list.Add(m);
        }
        return list;
    }

    // Lo llama el reloj de la barra cada segundo. at: el ícono del calendario en la pantalla.
    public void Check(List<Meeting> all, DateTime now, bool quiet, bool lightTheme, Rectangle at, uint side)
    {
        if (quiet) { if (Visible) Hide(); return; } // a pantalla completa, si así se eligió: podría ser una presentación
        var due = Due(all, now, done);
        foreach (var m in due)
        {
            alerts.RemoveAll(a => a.M.Id == m.Id);
            alerts.Add(new Alert { M = m, Until = m.Whole || now < m.Start ? now.AddMinutes(1) : m.Start.AddMinutes(LateMinutes) });
        }
        // Lo que se canceló, se movió o se rechazó mientras se mostraba.
        foreach (var a in alerts) a.M = all.FirstOrDefault(x => x.Id == a.M.Id && x.Start == a.M.Start && !x.Declined);
        bool over = Visible && Bounds.Contains(Cursor.Position); // con el mouse encima no se va
        alerts.RemoveAll(a => a.M == null || (now >= a.Until && !over));
        light = lightTheme; anchor = at; edge = side;
        Draw();
        if (due.Count > 0) PlaySound("Notification.Default", IntPtr.Zero, 0x10000 | 0x1 | 0x2); // ALIAS | ASYNC | NODEFAULT: el sonido de avisos de Windows
    }

    static string When(Meeting m, DateTime now)
    {
        if (m.Whole) return m.Start.Date <= now.Date ? "Hoy, todo el día" : m.Start.Date == now.Date.AddDays(1) ? "Mañana, todo el día" : m.Start.ToString("dddd d 'de' MMMM", new CultureInfo("es")) + ", todo el día";
        string hours = "  ·  " + Fmt.Hour(m.Start);
        int late = (int)(now - m.Start).TotalMinutes;
        if (now < m.Start) return "Empieza en " + Fmt.Until(m.Start - now) + hours;
        return (late < 1 ? "Empieza ahora" : "Empezó hace " + late + " min") + hours;
    }

    const float Arrow = 8, Radius = 10; // la flecha: alto y mitad de su base

    // La tarjeta va centrada con el ícono, sin salirse de la pantalla; tip es hasta dónde se corre la flecha sobre ese lado
    // para seguir apuntándolo cuando la tarjeta topa con un borde.
    public static Rectangle Place(Rectangle icon, uint side, Size card, Rectangle screen, float s, out float tip)
    {
        int away = (int)((Arrow + 4) * s), margin = (int)(8 * s);
        bool flat = side != Native.ABE_LEFT && side != Native.ABE_RIGHT;
        float cx = icon.X + icon.Width / 2f, cy = icon.Y + icon.Height / 2f;
        int x = (int)Math.Round(cx - card.Width / 2f), y = (int)Math.Round(cy - card.Height / 2f);
        if (side == Native.ABE_TOP) y = icon.Bottom + away;
        else if (side == Native.ABE_LEFT) x = icon.Right + away;
        else if (side == Native.ABE_RIGHT) x = icon.Left - away - card.Width;
        else y = icon.Top - away - card.Height;
        x = Math.Max(screen.Left + margin, Math.Min(x, screen.Right - margin - card.Width));
        y = Math.Max(screen.Top + margin, Math.Min(y, screen.Bottom - margin - card.Height));
        float corner = (Radius + Arrow) * s;
        tip = flat ? Math.Max(corner, Math.Min(cx - x, card.Width - corner)) : Math.Max(corner, Math.Min(cy - y, card.Height - corner));
        return new Rectangle(x, y, card.Width, card.Height);
    }

    // El contorno de la tarjeta con su flecha, de una sola línea.
    static GraphicsPath Outline(RectangleF r, uint side, float tip, float s)
    {
        float a = Arrow * s, d = 2 * Radius * s;
        var path = new GraphicsPath();
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        if (side == Native.ABE_TOP) path.AddLines(new[] { new PointF(r.Left + tip - a, r.Top), new PointF(r.Left + tip, r.Top - a), new PointF(r.Left + tip + a, r.Top) });
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        if (side == Native.ABE_RIGHT) path.AddLines(new[] { new PointF(r.Right, r.Top + tip - a), new PointF(r.Right + a, r.Top + tip), new PointF(r.Right, r.Top + tip + a) });
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        if (side == Native.ABE_BOTTOM) path.AddLines(new[] { new PointF(r.Left + tip + a, r.Bottom), new PointF(r.Left + tip, r.Bottom + a), new PointF(r.Left + tip - a, r.Bottom) });
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        if (side == Native.ABE_LEFT) path.AddLines(new[] { new PointF(r.Left, r.Top + tip + a), new PointF(r.Left - a, r.Top + tip), new PointF(r.Left, r.Top + tip - a) });
        path.CloseFigure();
        return path;
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible) { Native.Notice = IntPtr.Zero; shadow.Hide(); shadowFor = null; }
    }

    // Encima de todo, también de los paneles y ventanas de la propia app: la tarjeta y, justo debajo, su sombra.
    public void Raise()
    {
        if (!Visible) return;
        Native.Raise(Handle);
        Native.KeepBelow(shadow.Handle, Handle);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) shadow.Dispose();
        base.Dispose(disposing);
    }

    // Larga y difusa, de un gris azulado: en negro se vería como una mancha. Solo se calcula cuando cambia la tarjeta.
    void DrawShadow(Rectangle card, float tip)
    {
        string key = card + "|" + tip + "|" + edge + "|" + light;
        if (key == shadowFor) return;
        shadowFor = key;
        Native.Notice = shadow.Handle;
        int spread = (int)(36 * S), blur = (int)(11 * S), drop = (int)(8 * S);
        int w = card.Width + 2 * spread, h = card.Height + 2 * spread;
        var tone = light ? Color.FromArgb(62, 74, 98) : Color.FromArgb(30, 36, 48);
        float strength = light ? 0.42f : 0.6f;
        using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(bmp))
            using (var path = Outline(new RectangleF(spread, spread, card.Width, card.Height), edge, tip, S))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillPath(Brushes.White, path);
            }
            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            var px = new int[w * h];
            Marshal.Copy(data.Scan0, px, 0, px.Length);
            var mask = px.Select(v => (float)((v >> 24) & 255)).ToArray();
            for (int i = 0; i < 3; i++) { Blur(mask, w, h, blur, 1, w); Blur(mask, h, w, blur, w, 1); } // tres promedios seguidos se ven como un desenfoque gaussiano
            for (int i = 0; i < px.Length; i++) px[i] = (int)(mask[i] * strength + 0.5f) << 24 | (tone.ToArgb() & 0xFFFFFF);
            Marshal.Copy(px, 0, data.Scan0, px.Length);
            bmp.UnlockBits(data);
            shadow.Open(bmp, card.X - spread, card.Y - spread + drop);
        }
    }

    // Promedio móvil de cada fila (o columna): count valores separados por step, en lines líneas separadas por next.
    static void Blur(float[] v, int count, int lines, int radius, int step, int next)
    {
        var line = new float[count];
        for (int l = 0; l < lines; l++)
        {
            int at = l * next;
            for (int i = 0; i < count; i++) line[i] = v[at + i * step];
            float sum = 0;
            for (int i = 0; i <= radius && i < count; i++) sum += line[i];
            for (int i = 0; i < count; i++)
            {
                v[at + i * step] = Math.Max(0, sum) / (2 * radius + 1);
                if (i + radius + 1 < count) sum += line[i + radius + 1];
                if (i - radius >= 0) sum -= line[i - radius];
            }
        }
    }

    void Draw()
    {
        if (alerts.Count == 0) { hover = null; if (Visible) Hide(); return; }
        if (bold == null)
        {
            bold = InfoPopup.PickFont(new[] { "Segoe UI Variable Text Semibold", "Segoe UI Semibold" }, 14f * S);
            body = InfoPopup.PickFont(new[] { "Segoe UI Variable Text", "Segoe UI" }, 12f * S);
            icons = InfoPopup.PickFont(new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" }, 12f * S);
        }
        var th = new Theme(light);
        var now = DateTime.Now;
        int w = (int)(380 * S), row = (int)(66 * S), h = row * alerts.Count;
        float tip;
        var card = Place(anchor, edge, new Size(w, h), Screen.FromRectangle(anchor).Bounds, S, out tip);
        int extra = (int)Math.Ceiling(Arrow * S) + 1;
        bool flat = edge != Native.ABE_LEFT && edge != Native.ABE_RIGHT;
        origin = new Point(edge == Native.ABE_LEFT ? extra : 0, edge == Native.ABE_TOP ? extra : 0);
        var window = new Rectangle(card.X - origin.X, card.Y - origin.Y, w + (flat ? 0 : extra), h + (flat ? extra : 0));
        DrawShadow(card, tip); // antes que la tarjeta, para quedar debajo
        hits.Clear();
        using (var bmp = new Bitmap(window.Width, window.Height, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = Theme.Hint;
                g.Clear(Color.Transparent);
                g.TranslateTransform(origin.X, origin.Y);
                using (var path = Outline(new RectangleF(0.5f, 0.5f, w - 1, h - 1), edge, tip, S))
                {
                    using (var b = new SolidBrush(th.Card)) g.FillPath(b, path);
                    using (var p = new Pen(th.Line, 1)) g.DrawPath(p, path);
                }
                var one = new StringFormat(StringFormat.GenericTypographic) { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
                var center = new StringFormat(one) { Alignment = StringAlignment.Center };
                for (int i = 0; i < alerts.Count; i++)
                {
                    var alert = alerts[i];
                    var m = alert.M;
                    float t = i * row, pad = 16 * S, btn = 32 * S, by = t + (row - btn) / 2, end = w - 12 * S;
                    if (i > 0) using (var p = new Pen(th.Rule, 1)) g.DrawLine(p, pad, t, w - pad, t);
                    // Cerrar
                    var close = new RectangleF(end - btn, by, btn, btn);
                    string id = "close:" + m.Id;
                    if (hover == id) using (var path = Native.RoundRect(close, btn / 2)) using (var b = new SolidBrush(th.Hover)) g.FillPath(b, path);
                    g.TextRenderingHint = TextRenderingHint.AntiAlias; // los íconos, en grises: ClearType tiñe los trazos finos
                    using (var b = new SolidBrush(th.Muted)) g.DrawString(Icons.Cancel, icons, b, new RectangleF(close.X, close.Y + 1, btn, btn), center);
                    g.TextRenderingHint = Theme.Hint;
                    hits.Add(new KeyValuePair<RectangleF, KeyValuePair<string, Action>>(close, new KeyValuePair<string, Action>(id, () => alerts.Remove(alert))));
                    end = close.X - 6 * S;
                    if (m.Link != "")
                    {
                        float bw = 88 * S;
                        var join = new RectangleF(end - bw, by, bw, btn);
                        id = "join:" + m.Id;
                        using (var path = Native.RoundRect(join, btn / 2)) using (var b = new SolidBrush(hover == id ? Anim.Mix(th.Active, th.Card, 0.15f) : th.Active)) g.FillPath(b, path);
                        using (var b = new SolidBrush(th.Page))
                        {
                            g.TextRenderingHint = TextRenderingHint.AntiAlias;
                            g.DrawString(Icons.Join, icons, b, new RectangleF(join.X + 12 * S, join.Y + 1, 16 * S, btn), center);
                            g.TextRenderingHint = Theme.Hint;
                            g.DrawString("Unirse", body, b, new RectangleF(join.X + 34 * S, join.Y, bw - 40 * S, btn), one);
                        }
                        hits.Add(new KeyValuePair<RectangleF, KeyValuePair<string, Action>>(join, new KeyValuePair<string, Action>(id, () => { alerts.Remove(alert); if (Join != null) Join(m); })));
                        end = join.X - 10 * S;
                    }
                    using (var b = new SolidBrush(th.Text)) g.DrawString(m.Title, bold, b, new RectangleF(pad, t + 13 * S, end - pad, 20 * S), one);
                    using (var b = new SolidBrush(th.Muted)) g.DrawString(When(m, now) + (m.Place != "" ? "  ·  " + m.Place : ""), body, b, new RectangleF(pad, t + 34 * S, end - pad, 18 * S), one);
                }
            }
            Bounds = window;
            Native.ApplyBitmap(Handle, bmp, window.X, window.Y, 255);
        }
        if (!Visible) Show();
        Raise();
    }

    string At(Point p) { p.Offset(-origin.X, -origin.Y); return hits.Where(x => x.Key.Contains(p)).Select(x => x.Value.Key).FirstOrDefault(); }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        string id = At(e.Location);
        Cursor = id != null ? Cursors.Hand : Cursors.Default;
        if (id != hover) { hover = id; Draw(); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (hover != null) { hover = null; Draw(); }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        string id = At(e.Location);
        var hit = hits.FirstOrDefault(x => x.Value.Key == id);
        if (id == null) return;
        hit.Value.Value();
        Draw();
    }
}
