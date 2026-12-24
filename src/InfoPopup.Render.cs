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

// El dibujo de las líneas del panel y de los tooltips.
partial class InfoPopup
{
    // Los íconos y los números sueltos van con el suavizado en grises: ClearType les deja un borde de color.
    void DrawIcon(Graphics g, string icon, Brush brush, RectangleF box, StringFormat format) { DrawGray(g, icon, iconFont, brush, box, format); }
    static void DrawGray(Graphics g, string text, Font font, Brush brush, RectangleF box, StringFormat format)
    {
        var hint = g.TextRenderingHint;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.DrawString(text, font, brush, box, format);
        g.TextRenderingHint = hint;
    }

    void Render(List<PanelLine> lines, float[] heights, RectangleF rect)
    {
        // El fondo es el de la página y las listas van encima.
        var theme = new Theme(Light);
        Color bg = theme.Page;
        Color border = theme.Line, cardFill = theme.Card, cardEdge = theme.Edge, rule = theme.Rule, fg = theme.Text, muted = theme.Muted;
        Color hoverFill = IsMenu ? theme.MenuHover : theme.Hover;
        Color activeFill = theme.Active;

        int w = Math.Max(1, (int)Math.Round(rect.Width)), h = Math.Max(1, (int)Math.Round(rect.Height));
        float pad = Pad, inner = w - 2 * pad;
        hits.Clear();
        busyShown = false;
        look = new HeaderLook();
        if (snapshotPath == null) { lastW = w; lastH = h; }
        using (var bmp = layer.Begin(w, h))
        {
            using (var canvas = Graphics.FromImage(bmp))
            {
                Graphics g = canvas; // cambia a la imagen de una línea cuando se la dibuja aparte
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = Theme.Hint;
                g.Clear(Color.Transparent);
                // El panel lateral llena su ventana de borde a borde: medio píxel de menos dejaba ver lo de atrás.
                using (var path = Side ? Native.RoundRect(new RectangleF(-1, -1, w + 2, h + 2), 0) : Native.RoundRect(new RectangleF(0.5f, 0.5f, w - 1, h - 1), CardRadius))
                {
                    using (var b = new SolidBrush(bg)) g.FillPath(b, path);
                    g.SetClip(path);
                    if (headerH > 0)
                    {
                        Color band = Side ? bg : Light ? Color.FromArgb(240, 240, 240) : Color.FromArgb(44, 44, 44);
                        using (var b = new SolidBrush(band)) g.FillRectangle(b, 0, 0, w, headerH);
                        // En el panel lateral la línea solo aparece cuando hay contenido desplazado debajo, como en Windows 11.
                        if (!Side || scroll > 0 || BodyScrolled)
                            using (var p = new Pen(border, 1)) { var mode = g.SmoothingMode; g.SmoothingMode = SmoothingMode.None; g.DrawLine(p, 0, (float)Math.Round(headerH) - 1, w, (float)Math.Round(headerH) - 1); g.SmoothingMode = mode; }
                    }
                    g.ResetClip();
                    using (var p = new Pen(border, 1))
                        if (Side) { var mode = g.SmoothingMode; g.SmoothingMode = SmoothingMode.None; g.DrawLine(p, w - 1, 0, w - 1, h); g.SmoothingMode = mode; } // pegado a los bordes: solo la línea del lado del escritorio
                        else g.DrawPath(p, path);
                    g.SetClip(path);
                }

                var ellipsis = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap, LineAlignment = StringAlignment.Center };
                var right = new StringFormat(ellipsis) { Alignment = StringAlignment.Far };
                var center = new StringFormat(ellipsis) { Alignment = StringAlignment.Center };
                float y = topPad;
                RectangleF? tipAnchor = null;
                string tipText = null;
                bool flashNow = false; // el aviso de una acción recién hecha ("Copiada") aparece sin esperar
                bool tipLeft = false;  // los tooltips de un texto empiezan donde empieza el texto; los de los botones, alineados a su derecha
                textHits.Clear();
                ctxHits.Clear();
                // Texto recortado con "…": se guarda su zona para mostrarlo completo en un tooltip al pasar el mouse.
                Action<string, Font, RectangleF> clipped = (text, font, area) =>
                {
                    if (string.IsNullOrEmpty(text) || area.Width <= 0) return;
                    if (TextWidth(g, text, font) > area.Width - 2 * S)
                        textHits.Add(new KeyValuePair<RectangleF, string>(area, text));
                };
                // Panel lateral desplazado: el encabezado queda fijo y el resto se corre hacia arriba, recortado debajo
                // de él. Lo que queda fuera de la vista no recibe clics (ver el filtro después del bucle).
                float viewTop = headerH > 0 ? headerH : 0;
                int bodyHits = 0, bodyCtx = 0, bodyText = 0;
                // La fila iluminada (mouse encima o arrastrándose): sus separadores no se dibujan, como en iOS.
                Func<PanelLine, bool> lit = ln => ln.Kind == PanelLine.K.Row && ((ln.RowAct != null && Hov(ln.RowAct.Id)) || (ln.LeftAct != null && Hov(ln.LeftAct.Id)) || (Dragging && ln.DragKey == dragKey && !dragSection));
                // Dónde cae cada línea (con el desplazamiento) y el rectángulo de cada lista, para dibujar los fondos
                // antes que las filas aunque la primera fila de una lista ya no se vea.
                var grp = Groups(lines);
                var tops = new float[lines.Count];
                var cards = new Dictionary<int, RectangleF>();
                {
                    float yy = y;
                    for (int i = 0; i < lines.Count; i++)
                    {
                        if (i == (headerH > 0 ? 1 : 0)) yy += bodyShift - scroll;
                        tops[i] = yy;
                        if (grp[i] >= 0)
                        {
                            RectangleF r;
                            cards[grp[i]] = cards.TryGetValue(grp[i], out r) ? new RectangleF(r.X, r.Y, r.Width, yy + heights[i] - r.Y)
                                : new RectangleF(CardM, yy, w - 2 * CardM, heights[i]);
                        }
                        yy += heights[i];
                    }
                }
                // Cada línea que se mueve se acerca a su lugar nuevo en vez de saltar.
                int nowT = Environment.TickCount;
                float adt = Math.Max(1, Math.Min(40, nowT - animTick));
                animTick = nowT;
                if (animFor != Key) { animY.Clear(); animFor = Key; }
                var shifts = new float[lines.Count];
                var present = new HashSet<string>();
                float sectionShift = 0;                     // cuánto falta para que el título de la sección llegue a su lugar
                var cardShift = new Dictionary<int, float>(); // la tarjeta acompaña al título de su sección
                for (int i = 0; i < lines.Count; i++)
                {
                    if (grp[i] >= 0 && !cardShift.ContainsKey(grp[i])) cardShift[grp[i]] = sectionShift;
                    if (lines[i].DragKey == null) continue;
                    string id = AnimId(lines[i]);
                    float target = tops[i] + scroll, now;
                    // Una fila que recién aparece (se abrió su sección) sale junto con el título de su sección.
                    now = snapshotPath != null || resizing ? target : !animY.TryGetValue(id, out now) ? target + (lines[i].Section ? 0 : sectionShift) : Anim.Approach(now, target, adt, 60, 0.3f);
                    animY[id] = now;
                    present.Add(id);
                    shifts[i] = now - target;
                    if (lines[i].Section) sectionShift = shifts[i];
                }
                foreach (var id in animY.Keys.Where(k => !present.Contains(k)).ToList()) animY.Remove(id);
                foreach (var id in cardShift.Keys) { var r = cards[id]; r.Offset(0, cardShift[id]); cards[id] = r; }
                // Al abrir una sección, sus filas se van descubriendo a medida que baja la siguiente.
                var limits = new float[lines.Count];
                float limit = float.MaxValue;
                for (int i = lines.Count - 1; i >= 0; i--)
                {
                    limits[i] = limit;
                    if (lines[i].Section && !(Dragging && dragSection)) limit = tops[i] + shifts[i];
                }
                moving = shifts.Any(v => Math.Abs(v) > 0.3f);
                bool reuse = snapshotPath == null && (Dragging || moving);
                if (!reuse || spritesW != w) { ClearSprites(); spritesW = w; }
                shown = lines;
                lineRects.Clear();
                for (int i = 0; i < lines.Count; i++) lineRects.Add(new RectangleF(0, tops[i], w, heights[i]));
                for (int i = 0; i < lines.Count; i++)
                {
                    var l = lines[i];
                    if (i == (headerH > 0 ? 1 : 0))
                    {
                        bodyHits = hits.Count; bodyCtx = ctxHits.Count; bodyText = textHits.Count;
                        y += bodyShift - scroll;
                        if (Side || scroll > 0)
                        {
                            if (headerH > 0) g.IntersectClip(new RectangleF(0, headerH, w, h - headerH));
                        }
                        // Los fondos de las listas, con una línea fina entre fila y fila desde donde empieza el texto.
                        foreach (var card in cards)
                        {
                            // En píxeles enteros: con el modo de píxel por defecto la línea de 1 px cae justo sobre una fila o
                            // columna de píxeles y se ve fina y nítida, como los bordes nativos.
                            var clip = g.Save();
                            float until = limits[Array.IndexOf(grp, card.Key)];
                            if (moving && until < card.Value.Bottom - 0.5f) g.IntersectClip(new RectangleF(0, -h, w, Math.Max(0, until + h)));
                            using (var path = CardPath(card.Value))
                            {
                                using (var b = new SolidBrush(cardFill)) g.FillPath(b, path);
                                using (var p = new Pen(cardEdge, 1)) g.DrawPath(p, path);
                            }
                            // En la lista cuyas filas se están moviendo no van separadores; en las demás se quedan.
                            bool unsettled = false;
                            for (int k = 0; k < lines.Count; k++)
                                if (grp[k] == card.Key && (Math.Abs(shifts[k] - cardShift[card.Key]) > 0.3f || (Dragging && lines[k].DragKey != null && lines[k].DragScope == dragScope))) unsettled = true;
                            for (int k = 0; k < lines.Count - 1; k++)
                                if (grp[k] == card.Key && grp[k + 1] == card.Key && !lit(lines[k]) && !lit(lines[k + 1]) && !unsettled)
                                    using (var p = new Pen(rule, 1))
                                    {
                                        // Desde donde empieza el texto (a la derecha del ícono) hasta el mismo margen antes del
                                        // borde derecho: no toca los bordes de la lista.
                                        float ly = (float)Math.Round(tops[k] + cardShift[card.Key] + heights[k]) - 1;
                                        float x0 = (float)Math.Round(card.Value.X + CardPad + (lines[k + 1].Lead != null ? LeadW : 0) + (lines[k + 1].Check.HasValue ? 24 * S : 0) + (lines[k + 1].Icon != null ? 17 * S : 0));
                                        var mode = g.SmoothingMode;
                                        g.SmoothingMode = SmoothingMode.None;
                                        g.DrawLine(p, x0, ly, (float)Math.Round(card.Value.Right - CardPad), ly);
                                        g.SmoothingMode = mode;
                                    }
                            g.Restore(clip);
                        }
                    }
                    // La arrastrada deja su lugar vacío: flota en su propia ventana.
                    bool dragged = Dragging && l.DragKey == dragKey && l.Section == dragSection;
                    if (dragged && floatReady) { y += heights[i]; continue; }
                    // Con listas largas, lo que queda fuera de la vista no se dibuja.
                    if (!dragged && Side && i >= (headerH > 0 ? 1 : 0) && (y + shifts[i] + heights[i] <= viewTop || y + shifts[i] >= h)) { y += heights[i]; continue; }
                    float shift = shifts[i];
                    y += shift;
                    // Mientras algo se mueve, la línea se dibuja una vez en su propia imagen y después solo se copia.
                    string sprite = reuse && l.DragKey != null ? AnimId(l) + "|" + heights[i] : null;
                    Bitmap image = null;
                    float realY = y;
                    int hits0 = hits.Count, ctx0 = ctxHits.Count, text0 = textHits.Count;
                    if (sprite != null)
                    {
                        if (sprites.TryGetValue(sprite, out image) && !dragged)
                        {
                            DrawSprite(canvas, image, y, limits[i]);
                            y += heights[i] - shift;
                            continue;
                        }
                        image = new Bitmap(w, Math.Max(1, (int)Math.Ceiling(heights[i])), PixelFormat.Format32bppPArgb);
                        g = Graphics.FromImage(image);
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.TextRenderingHint = Theme.Hint;
                        // Fondo opaco detrás del texto (lo pide ClearType), sin tocar los bordes ni las esquinas de la lista.
                        using (var b = new SolidBrush(grp[i] >= 0 || dragged ? cardFill : bg))
                            g.FillRectangle(b, CardM + CardR + 1, 2, w - 2 * (CardM + CardR + 1), image.Height - 4);
                        y = 0;
                    }
                    float lh = heights[i], advance = lh;
                    bool grouped = grp[i] >= 0;
                    // En el panel lateral, el texto de las filas de una lista, los encabezados y las notas se alinean con
                    // el texto de dentro de las listas.
                    bool indent = grouped || l.Kind == PanelLine.K.Header || l.Kind == PanelLine.K.Muted;
                    float lpad = indent ? CardM + CardPad : pad, linner = indent ? w - 2 * (CardM + CardPad) : inner;
                    if (i == 0 && headerH > 0) lh = HdrBtn; // el título se centra en su franja; lo demás es el espacio debajo
                    if (i == 0 && headerH > 0 && Side) { lpad = CardM + CardPad; linner = w - lpad - CardM; } // alineado con los títulos de las secciones
                    float textRight = lpad + linner;
                    // Las acciones de una fila van en su menú de clic derecho; si alguna está trabajando, un círculo
                    // de carga al final de la fila lo indica.
                    if (l.Kind == PanelLine.K.Row && l.AllButtons.Any())
                    {
                        ctxHits.Add(new KeyValuePair<RectangleF, List<PanelAction>>(new RectangleF(Inset, y, w - 2 * Inset, lh), l.AllButtons.ToList()));
                        if (l.AllButtons.Any(a => a.IsBusy))
                        {
                            busyShown = true;
                            float d = 12 * S;
                            var arc = new RectangleF(textRight - d, y + (lh - d) / 2, d, d);
                            using (var p = new Pen(fg, 1.5f * S) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                                g.DrawArc(p, arc, (Environment.TickCount / 2) % 360, 270);
                            textRight -= d + 8 * S;
                        }
                    }
                    if (l.RowAct != null)
                    {
                        // Las líneas de un mismo elemento comparten Id, así el fondo de hover las cubre juntas.
                        int buttons = l.Kind == PanelLine.K.Title ? l.AllButtons.Count() : 0;
                        float rowRight = w - Inset - (buttons > 0 ? buttons * HdrCtl + 4 * S : 0); // termina 4 px antes del primer botón
                        var row = grouped ? new RectangleF(CardM, y, w - 2 * CardM, lh) : new RectangleF(Inset, y, rowRight - Inset, lh);
                        if (lit(l) && grouped && sprite == null)
                        {
                            // Dentro de una lista: la misma forma de la lista recortada a la franja de la fila, así el fondo
                            // llega justo hasta el borde y sigue su curva en la primera y la última fila; el borde se vuelve a
                            // dibujar encima para que no quede ni un hueco ni una línea de más.
                            var state = g.Save();
                            float bandTop = (float)Math.Round(y), bandBottom = (float)Math.Round(y + lh);
                            g.IntersectClip(new RectangleF(0, bandTop, w, bandBottom - bandTop));
                            using (var path = CardPath(cards[grp[i]]))
                            {
                                using (var b = new SolidBrush(hoverFill)) g.FillPath(b, path);
                                using (var p = new Pen(cardEdge, 1)) g.DrawPath(p, path);
                            }
                            g.Restore(state);
                        }
                        else if (lit(l) && !grouped)
                            using (var path = Native.RoundRect(row, ControlRadius))
                            using (var b = new SolidBrush(Color.FromArgb(HoverAlpha, fg))) g.FillPath(b, path);
                        hits.Add(new KeyValuePair<RectangleF, PanelAction>(row, l.RowAct));
                    }
                    float buttonRight = Side ? w - CardM : w - Inset; // mismo margen que las listas (o que el hover de las filas)
                    // Si el panel es angosto y no entra todo, el botón de abrir también queda solo con su ícono.
                    bool captions = l.Kind == PanelLine.K.Title && lpad + TextWidth(g, l.Left, titleFont) + (l.Pin != null ? 36 * S : 0) + 12 * S
                        + l.AllButtons.Where(a => a.Shown == null || a.Shown()).Sum(a => (a.Caption == null ? HdrBtn : CaptionWidth(g, a.Caption)) + HdrGap) <= w - CardM + HdrGap;
                    // Botones de tamaño fijo, de derecha a izquierda: confirmar o pasar el mouse nunca mueve lo de alrededor.
                    // Con la búsqueda abierta, los botones con texto quedan solo con su ícono, para darle lugar.
                    float stretched = l.Kind == PanelLine.K.Title ? l.AllButtons.Select(a => a.Stretch == null ? 0 : a.Stretch()).DefaultIfEmpty(0).Max() : 0;
                    if (l.Kind == PanelLine.K.Title) field = null;
                    foreach (var act in l.AllButtons)
                    {
                        if (l.Kind != PanelLine.K.Title) continue; // en las filas, las acciones están en el clic derecho
                        float show = Presence(act);
                        if (show <= 0.01f) continue;
                        Func<Color, Color> cs = col => Anim.Fade(col, show);
                        bool busy = act.IsBusy;
                        bool hover = Hov(act.Id) && act.Enabled;
                        string caption = Side && captions ? act.Caption : null;
                        float bw = caption == null ? HdrBtn : Mid(CaptionWidth(g, caption), HdrBtn, stretched), bh = HdrBtn; // solo los encabezados tienen botones
                        float open = act.Stretch == null ? 0 : stretched;
                        if (open > 0)
                        {
                            // Crece hacia la izquierda, hasta el título.
                            float from = lpad + TextWidth(g, l.Left, titleFont) + (l.Pin != null ? 36 * S : 0) + 12 * S;
                            bw = Mid(HdrBtn, Math.Max(HdrBtn, buttonRight - from), open);
                            if (open < 1) busyShown = true;
                        }
                        var br = new RectangleF(buttonRight - bw, y + (lh - bh) / 2, bw, bh);
                        if (Side) br = new RectangleF((float)Math.Round(br.X), (float)Math.Round(br.Y), (float)Math.Round(bw), (float)Math.Round(bh));
                        buttonRight = br.Left - (Side ? HdrGap : 0); // en las tarjetas, pegados
                        var zoomed = g.Save();
                        if (show < 1)
                        {
                            float zoom = 0.55f + 0.45f * show;
                            g.TranslateTransform(br.X + br.Width / 2, br.Y + br.Height / 2);
                            g.ScaleTransform(zoom, zoom);
                            g.TranslateTransform(-br.X - br.Width / 2, -br.Y - br.Height / 2);
                        }
                        using (var path = Native.RoundRect(new RectangleF(br.X, br.Y, br.Width - 1, br.Height - 1), (br.Height - 1) / 2))
                        {
                            using (var b = new SolidBrush(cs(act.Pressed ? activeFill : hover && open == 0 ? hoverFill : cardFill))) g.FillPath(b, path);
                            using (var p = new Pen(cs(act.Pressed ? activeFill : cardEdge), 1)) g.DrawPath(p, path);
                        }
                        // Con texto, el ícono va a la izquierda y el texto después; sin texto, el ícono centrado.
                        var glyph = open > 0 ? new RectangleF(br.X, br.Y, HdrBtn, br.Height) : caption == null ? br : new RectangleF(br.X + Mid(9 * S, (HdrBtn - 18 * S) / 2, stretched), br.Y, 18 * S, br.Height);
                        Color iconColor = act.Pressed ? bg : act.Enabled ? fg : Color.FromArgb(70, fg);
                        if (busy)
                        {
                            busyShown = true;
                            // Círculo de carga, como el de Windows: un arco que gira.
                            float d = 12 * S;
                            var arc = new RectangleF(glyph.X + (glyph.Width - d) / 2, glyph.Y + (glyph.Height - d) / 2, d, d);
                            using (var p = new Pen(cs(iconColor), 1.5f * S) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                                g.DrawArc(p, arc, (Environment.TickCount / 2) % 360, 270);
                        }
                        else
                            using (var b = new SolidBrush(cs(iconColor)))
                                DrawIcon(g, act.Icon, b, new RectangleF(glyph.X, glyph.Y + 1, glyph.Width, glyph.Height), center);
                        if (open > 0)
                        {
                            // La × del final la cierra; entre la lupa y la × va la caja de texto.
                            var cross = new RectangleF(br.Right - HdrBtn, br.Y, HdrBtn, br.Height);
                            using (var b = new SolidBrush(cs(Anim.Fade(Hov(act.Id + ":close") ? fg : muted, open)))) DrawIcon(g, Icons.Cancel, b, new RectangleF(cross.X, cross.Y + 1, cross.Width, cross.Height), center);
                            field = Rectangle.Round(new RectangleF(br.X + HdrBtn, br.Y + 4 * S, Math.Max(0, br.Width - 2 * HdrBtn), br.Height - 8 * S));
                            // Lo escrito también se dibuja aquí: se ve mientras el panel se mueve, antes de que la caja quede encima.
                            string written = act.Written == null ? "" : act.Written();
                            if (written != "" && field.Value.Width > 0)
                                using (var b = new SolidBrush(cs(fg)))
                                    g.DrawString(written, bodyFont, b, new RectangleF(br.X + HdrBtn, br.Y, field.Value.Width, br.Height), new StringFormat(StringFormat.GenericTypographic) { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.None });
                            NoteButton(act, br, written);
                            look.Buttons[look.Buttons.Count - 1].Field = true;
                            hits.Add(new KeyValuePair<RectangleF, PanelAction>(cross, new PanelAction { Id = act.Id + ":close", Run = act.Clear }));
                            hits.Add(new KeyValuePair<RectangleF, PanelAction>(new RectangleF(br.X, br.Y, Math.Max(1, br.Width - HdrBtn), br.Height), act));
                            g.Restore(zoomed);
                            textRight = br.Left - 10 * S;
                            continue;
                        }
                        if (caption != null && stretched < 0.5f)
                            using (var b = new SolidBrush(cs(Anim.Fade(iconColor, 1 - 2 * stretched))))
                                g.DrawString(caption, bodyFont, b, new RectangleF(glyph.Right + 5 * S, br.Y, stretched > 0 ? Math.Max(1, br.Right - glyph.Right - 10 * S) : br.Right - glyph.Right, br.Height), new StringFormat(StringFormat.GenericTypographic) { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.None }); // al angostarse, el texto no se sale
                        g.Restore(zoomed);
                        if (act.Shown != null && !act.Shown()) continue; // yéndose: ya no se puede tocar
                        if (Side) NoteButton(act, br, caption);
                        hits.Add(new KeyValuePair<RectangleF, PanelAction>(br, act));
                        if (hoverId == act.Id && !busy && !act.Pressed) { tipAnchor = br; tipText = act.Tip; }
                        // El contenido de la fila (texto, etiqueta) queda a 6 px del final de su hover, que a su vez
                        // termina 4 px antes del botón: lo mismo que el texto a la izquierda (hover en 8, texto en 14).
                        textRight = br.Left - 10 * S;
                    }
                    float avail = textRight - lpad;
                    if (l.Pin != null && Side)
                    {
                        // Fijar: solo el ícono, sin fondo, después del título; relleno y amarillo cuando está fijado.
                        float px = lpad + TextWidth(g, l.Left, titleFont) + 6 * S;
                        var pin = new RectangleF((float)Math.Round(px), y + (lh - 28 * S) / 2, 28 * S, 28 * S);
                        PinIcon.Draw(g, new RectangleF(pin.X, pin.Y + 1 * S, pin.Width, pin.Height), iconFont, l.Pin.Pressed, Hov(l.Pin.Id) ? fg : muted);
                        look.Pin = Rectangle.Round(pin); look.PinOn = l.Pin.Pressed;
                        hits.Add(new KeyValuePair<RectangleF, PanelAction>(pin, l.Pin));
                        if (hoverId == l.Pin.Id) { tipAnchor = pin; tipText = l.Pin.Tip; tipLeft = true; }
                    }
                    switch (l.Kind)
                    {
                        case PanelLine.K.Title:
                            using (var b = new SolidBrush(l.LeftColor ?? fg)) g.DrawString(l.Left, titleFont, b, new RectangleF(lpad, y, avail, lh), ellipsis);
                            clipped(l.Left, titleFont, new RectangleF(lpad, y, avail, lh));
                            break;
                        case PanelLine.K.Muted:
                            using (var b = new SolidBrush(l.LeftColor ?? muted)) g.DrawString(l.Left, bodyFont, b, new RectangleF(lpad, y + lh - 19 * T * S, linner, 19 * T * S), ellipsis);
                            clipped(l.Left, bodyFont, new RectangleF(lpad, y + lh - 19 * T * S, linner, 19 * T * S));
                            break;
                        case PanelLine.K.Header:
                            {
                                var hr = new RectangleF(lpad, y + lh - 19 * T * S - 6 * S, linner, 19 * T * S);
                                if (l.Toggle != null)
                                {
                                    // La flecha para abrir o cerrar la sección, al final; el número queda a su izquierda. La zona de
                                    // clic es más grande que el dibujo.
                                    var zone = new RectangleF(hr.Right - 22 * S, hr.Y - 5 * S, 30 * S, hr.Height + 10 * S);
                                    using (var b = new SolidBrush(Hov(l.Toggle.Id) ? fg : muted))
                                        DrawIcon(g, l.Toggle.Icon, b, new RectangleF(hr.Right - 16 * S, hr.Y + 1 * S, 18 * S, hr.Height), center);
                                    hits.Add(new KeyValuePair<RectangleF, PanelAction>(zone, l.Toggle));
                                    if (hoverId == l.Toggle.Id && l.Toggle.Tip != null) { tipAnchor = zone; tipText = l.Toggle.Tip; }
                                    hr.Width -= 24 * S;
                                }
                                float rightW = 0;
                                if (!string.IsNullOrEmpty(l.Right))
                                {
                                    rightW = TextWidth(g, l.Right, bodyFont) + 2 * S;
                                    using (var b = new SolidBrush(muted)) DrawGray(g, l.Right, bodyFont, b, hr, right);
                                }
                                using (var b = new SolidBrush(muted)) g.DrawString(l.Left, headFont, b, new RectangleF(hr.X, hr.Y, hr.Width - rightW - 8 * S, hr.Height), ellipsis);
                            }
                            break;
                        case PanelLine.K.Row:
                            // Con segunda línea, la primera (clave y estado) va arriba y el título debajo.
                            bool two = grouped && !string.IsNullOrEmpty(l.Sub);
                            float ry = two ? y + SubPadV : y, rh = two ? LineH : lh;
                            float rw = 0;
                            if (l.Arrow)
                            {
                                using (var b = new SolidBrush(muted)) DrawIcon(g, Icons.Collapsed, b, new RectangleF(textRight - 12 * S, ry + 1 * S, 16 * S, rh), center);
                                textRight -= 14 * S; avail -= 14 * S;
                            }
                            if (l.Segments != null && l.Segments.Count > 0)
                            {
                                // De derecha a izquierda, separados por un espacio corto.
                                var segFmt = new StringFormat(StringFormat.GenericTypographic) { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
                                float sx = textRight;
                                float sy = y, sh = lh; // centrados en la fila, también si tiene dos líneas
                                for (int k = l.Segments.Count - 1; k >= 0; k--)
                                {
                                    var seg = l.Segments[k];
                                    float sw = g.MeasureString(seg.Key, pillFont, PointF.Empty, segFmt).Width;
                                    sx -= sw;
                                    using (var sb = new SolidBrush(seg.Value)) DrawGray(g, seg.Key, pillFont, sb, new RectangleF(sx, sy, sw + 2 * S, sh), segFmt); // sin el borde de color de ClearType: aquí el color dice algo
                                    if (l.SegmentTips != null && k < l.SegmentTips.Count) // tooltip solo del valor bajo el mouse
                                        textHits.Add(new KeyValuePair<RectangleF, string>(new RectangleF(sx - 3 * S, sy, sw + 6 * S, sh), l.SegmentTips[k]));
                                    sx -= 7 * S;
                                }
                                rw = textRight - sx - 7 * S;
                            }
                            else if (!string.IsNullOrEmpty(l.Right) && l.PlainRight)
                            {
                                var plainFmt = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
                                Font plainFont = l.BoldRight ? boldFont : bodyFont;
                                rw = Math.Min(g.MeasureString(l.Right, plainFont, PointF.Empty, plainFmt).Width + 2 * S, avail * 0.6f);
                                var pr = new RectangleF(textRight - rw, ry, rw, rh);
                                using (var b = new SolidBrush(l.RightColor ?? muted)) g.DrawString(l.Right, plainFont, b, pr, plainFmt);
                                clipped(l.Right, plainFont, pr);
                            }
                            else if (!string.IsNullOrEmpty(l.Right))
                            {
                                // Etiqueta: fondo con un tono claro del color ry el texto en su tono fuerte.
                                bool tinted = l.RightColor.HasValue;
                                Color tone = l.RightColor ?? fg;
                                Color pillBg = tinted ? Color.FromArgb(Light ? 38 : 56, tone) : Color.FromArgb(Light ? 13 : 24, fg);
                                Color pillText = !tinted ? Color.FromArgb(175, fg)
                                    : Light ? Anim.Mix(tone, Color.Black, 0.3f) : Anim.Mix(tone, Color.White, 0.35f);
                                float ph = 18 * S;
                                rw = Math.Min(TextWidth(g, l.Right, pillFont) + 14 * S, avail * 0.6f);
                                var pr = new RectangleF(textRight - rw, ry + (rh - ph) / 2, rw, ph);
                                using (var path = Native.RoundRect(pr, TagRadius)) // 6 px dentro del hover: radio concéntrico
                                using (var b = new SolidBrush(pillBg)) g.FillPath(b, path);
                                var pillFmt = new StringFormat(StringFormat.GenericTypographic)
                                {
                                    Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center,
                                    FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter
                                };
                                using (var b = new SolidBrush(pillText))
                                    g.DrawString(l.Right, pillFont, b, new RectangleF(pr.X + 5 * S, pr.Y + 0.5f * S, pr.Width - 10 * S, pr.Height), pillFmt);
                            }
                            using (var b = new SolidBrush(l.LeftColor ?? fg))
                            {
                                float lx = lpad;
                                if (l.Lead != null)
                                {
                                    float d = (float)Math.Round(16 * S);
                                    l.Lead(g, new RectangleF((float)Math.Round(lx), (float)Math.Round(ry + (rh - d) / 2), d, d), 1);
                                    lx += LeadW;
                                }
                                if (l.Check.HasValue)
                                {
                                    if (l.Check.Value) DrawIcon(g, Icons.Confirm, b, new RectangleF(lpad - 2 * S, ry + 1, 18 * S, rh), center);
                                    lx += 24 * S;
                                }
                                if (l.Icon != null)
                                {
                                    DrawIcon(g, l.Icon, b, new RectangleF(lx - 3 * S, ry + 1, 16 * S, rh), center);
                                    lx += 17 * S; // ícono ry unos 5 px hasta el texto
                                }
                                var leftRect = new RectangleF(lx, ry, avail - rw - 8 * S - (lx - lpad), rh);
                                Font leftFont = two || l.Bold ? boldFont : bodyFont;
                                if (l.LeftAct != null)
                                {
                                    // El texto de la izquierda tiene su propio clic (la clave de Jira se copia): zona justo del
                                    // tamaño del texto, subrayado al pasar el mouse y su aviso al hacer clic.
                                    float tw = Math.Min(leftRect.Width, TextWidth(g, l.Left, leftFont) + 2 * S);
                                    var keyRect = new RectangleF(leftRect.X, leftRect.Y, tw, leftRect.Height);
                                    hits.Add(new KeyValuePair<RectangleF, PanelAction>(keyRect, l.LeftAct));
                                    if (Hov(l.LeftAct.Id))
                                    {
                                        if (underlineFont == null || underlineFont.Size != leftFont.Size) underlineFont = new Font(leftFont, leftFont.Style | FontStyle.Underline);
                                        leftFont = underlineFont;
                                    }
                                    if (flashId == l.LeftAct.Id && Environment.TickCount - flashUntil < 0) { tipAnchor = keyRect; tipText = l.LeftAct.Done; flashNow = true; tipLeft = true; }
                                    else if (hoverId == l.LeftAct.Id && l.LeftAct.Tip != null) { tipAnchor = keyRect; tipText = l.LeftAct.Tip; tipLeft = true; }
                                }
                                g.DrawString(l.Left, leftFont, b, leftRect, ellipsis);
                                clipped(l.Left, leftFont, leftRect);
                                if (l.After != null || l.RightMeta != null)
                                {
                                    // En la línea de la clave: la prioridad a su lado y el principal al final (antes del estado, si se ve).
                                    float ax = lx + TextWidth(g, l.Left, two || l.Bold ? boldFont : bodyFont) + 10 * S, end = textRight - rw - (rw > 0 ? 12 * S : 0);
                                    using (var mb = new SolidBrush(muted))
                                    {
                                        if (l.After != null)
                                        {
                                            float aw = TextWidth(g, l.After, metaFont) + 2 * S;
                                            g.DrawString(l.After, metaFont, mb, new RectangleF(ax, ry - 1 * S, Math.Min(aw, Math.Max(1, end - ax)), rh), new StringFormat(StringFormat.GenericTypographic) { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter });
                                            if (l.AfterTip != null) textHits.Add(new KeyValuePair<RectangleF, string>(new RectangleF(ax, ry, aw, rh), l.AfterTip));
                                            ax += aw + 12 * S;
                                        }
                                        if (l.RightMeta != null && end - ax > 24 * S)
                                        {
                                            var rr = new RectangleF(ax, ry - 1 * S, end - ax, rh);
                                            g.DrawString(l.RightMeta, metaFont, mb, rr, new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter });
                                            clipped(l.RightMeta, metaFont, rr);
                                        }
                                    }
                                }
                                if (two)
                                {
                                    if (l.Lead2 != null)
                                    {
                                        float d = (float)Math.Round(16 * S);
                                        var second = new RectangleF((float)Math.Round(lpad), (float)Math.Round(ry + rh + SubGap + 1 * S + (LineH - d) / 2), d, d);
                                        l.Lead2(g, second, 1);
                                        if (l.Lead2Tip != null) textHits.Add(new KeyValuePair<RectangleF, string>(second, l.Lead2Tip));
                                    }
                                    // El título completo, en hasta dos renglones; si no cabe, termina en "…" y el tooltip lo muestra.
                                    Font subFont = l.Bold ? boldFont : bodyFont;
                                    float sw = textRight - lx;
                                    int n = SubLines(g, l, sw);
                                    var subRect = new RectangleF(lx, ry + rh + SubGap, sw, n * LineH + 2 * S);
                                    g.DrawString(l.Sub, subFont, b, new RectangleF(subRect.X + 1 * S, subRect.Y + 1 * S, subRect.Width - 1 * S, n * LineH), SubFormat);
                                    if (n == 2 && !resizing && WrappedHeight(g, l.Sub, subFont, sw) > subRect.Height + 1) textHits.Add(new KeyValuePair<RectangleF, string>(subRect, l.Sub));
                                    int meta = MetaLines(g, l, sw);
                                    if (meta > 0)
                                    {
                                        var mr = new RectangleF(lx + 1 * S, ry + rh + SubGap + n * LineH + 4 * S, sw - 1 * S, meta * MetaLine);
                                        using (var mb = new SolidBrush(muted)) g.DrawString(l.Meta, metaFont, mb, mr, SubFormat);
                                        if (meta == 2 && !resizing && WrappedHeight(g, l.Meta, metaFont, sw) > mr.Height + 2 * S) textHits.Add(new KeyValuePair<RectangleF, string>(mr, l.Meta));
                                    }
                                }
                            }
                            break;
                        case PanelLine.K.Paint:
                            {
                                int h0 = hits.Count;
                                l.Painter(Painting(g, new RectangleF(CardM, y, w - 2 * CardM, lh)));
                                for (int k = h0; k < hits.Count; k++)
                                {
                                    var act = hits[k].Value;
                                    if (flashId == act.Id && Environment.TickCount - flashUntil < 0) { tipAnchor = hits[k].Key; tipText = act.Done; flashNow = true; }
                                    else if (hoverId == act.Id && act.Tip != null) { tipAnchor = hits[k].Key; tipText = act.Tip; }
                                }
                            }
                            break;
                        case PanelLine.K.Empty:
                            {
                                // En el centro del panel entero, a lo ancho y a lo alto.
                                if (emptyFont == null) emptyFont = PickFont(new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" }, 56f * S);
                                float gap = 16 * S, ih = 56 * S, block = ih + gap + LineH, from = Math.Max((h - block) / 2, y + 20 * S);
                                using (var b = new SolidBrush(Color.FromArgb(150, muted))) DrawGray(g, l.Icon, emptyFont, b, new RectangleF(0, from - 10 * S, w, ih + 20 * S), center);
                                using (var b = new SolidBrush(muted)) g.DrawString(l.Left, bodyFont, b, new RectangleF(lpad, from + ih + gap, w - 2 * lpad, LineH * 2), new StringFormat { Alignment = StringAlignment.Center });
                            }
                            break;
                    }
                    if (sprite != null)
                    {
                        g.Dispose();
                        g = canvas;
                        y = realY;
                        Bitmap previous;
                        if (sprites.TryGetValue(sprite, out previous)) previous.Dispose();
                        sprites[sprite] = image;
                        // Las zonas de clic salieron con las coordenadas de la imagen: vuelven al dejar de moverse.
                        hits.RemoveRange(hits0, hits.Count - hits0);
                        ctxHits.RemoveRange(ctx0, ctxHits.Count - ctx0);
                        textHits.RemoveRange(text0, textHits.Count - text0);
                        if (dragged) OpenFloat(image, w, cardFill, cardEdge);
                        else DrawSprite(canvas, image, y, limits[i]);
                    }
                    y += advance - shift;
                }

                if (BodyImage != null && snapshotPath == null && Side && headerH > 0) { g.ResetClip(); g.SetClip(new RectangleF(0, headerH, w - 1, h - headerH)); g.DrawImageUnscaled(BodyImage, 0, HeaderHeight); }

                if (lines.Count <= 1) { bodyHits = hits.Count; bodyCtx = ctxHits.Count; bodyText = textHits.Count; } // solo encabezado (Ajustes): sus botones no son contenido

                if (Side || IsSub)
                {
                    // Las zonas de clic y de tooltip de las filas, recortadas a lo que se ve.
                    var view = new RectangleF(0, viewTop, w, h - viewTop);
                    for (int k = bodyHits; k < hits.Count; k++) hits[k] = new KeyValuePair<RectangleF, PanelAction>(RectangleF.Intersect(hits[k].Key, view), hits[k].Value);
                    for (int k = bodyCtx; k < ctxHits.Count; k++) ctxHits[k] = new KeyValuePair<RectangleF, List<PanelAction>>(RectangleF.Intersect(ctxHits[k].Key, view), ctxHits[k].Value);
                    for (int k = bodyText; k < textHits.Count; k++) textHits[k] = new KeyValuePair<RectangleF, string>(RectangleF.Intersect(textHits[k].Key, view), textHits[k].Value);
                    hits.RemoveAll(e => e.Key.Width <= 0 || e.Key.Height <= 0);
                    ctxHits.RemoveAll(e => e.Key.Width <= 0 || e.Key.Height <= 0);
                    textHits.RemoveAll(e => e.Key.Width <= 0 || e.Key.Height <= 0);
                    // Barra de desplazamiento fina: aparece al desplazarse y se desvanece al dejar de hacerlo.
                    float maxScroll = contentH - h, shownBar = BarAlpha();
                    if (maxScroll > 0 && shownBar > 0)
                    {
                        float trackTop = viewTop + 4 * S, track = h - trackTop - 4 * S;
                        float thumb = Math.Max(24 * S, track * (h - viewTop) / (contentH - viewTop));
                        var bar = new RectangleF(w - 5 * S, trackTop + (track - thumb) * scroll / maxScroll, 2 * S, thumb);
                        using (var path = Native.RoundRect(bar, S))
                        using (var b = new SolidBrush(Color.FromArgb((int)(90 * shownBar), fg))) g.FillPath(b, path);
                    }
                }
                g.ResetClip();

                // Sin botón debajo: el texto recortado que está bajo el mouse.
                if (!tipAnchor.HasValue && textTip != null)
                    foreach (var t in textHits)
                        if (t.Value == textTip && t.Key.Contains(lastMouse)) { tipAnchor = t.Key; tipText = t.Value; tipLeft = true; }
                // El tooltip aparece cuando el mouse lleva un momento sobre el botón o el texto.
                if (tipAnchor.HasValue && !string.IsNullOrEmpty(tipText) && (Held == null || flashNow)) // con el menú del botón abierto, sin tooltip
                {
                    float ta = flashNow ? 1 : Anim.Clamp((Environment.TickCount - hoverStart - 450) / 150f);
                    if (ta > 0 && !Dragging) DrawTip(g, tipText, tipAnchor.Value, w, ta, fg, bg, tipLeft);
                }
            }

            if (snapshotPath != null) { bmp.Save(snapshotPath); return; }
            int x = (int)Math.Round(rect.X), top = (int)Math.Round(rect.Y);
            var bounds = new Rectangle(x, top, w, h);
            if (Bounds != bounds) Bounds = bounds;
            if (holdPush) return;
            layer.Push(Handle, x, top, w, h, (byte)(255 * Anim.Clamp(alpha)));
        }
        if (!Visible) Show();
        if (Above != null && Above.Visible)
        {
            if (Over != IntPtr.Zero) Native.KeepBelow(Over, Above.Handle);
            Native.KeepBelow(Handle, Over != IntPtr.Zero ? Over : Above.Handle);
        }
        else if (Over != IntPtr.Zero) Native.KeepBelow(Handle, Over);
        else if (floating.Visible) Native.KeepBelow(Handle, floating.Handle);
        else Native.KeepOnTop(Handle);
    }

    // El gráfico se desliza continuamente: el último punto entra desde la derecha durante el segundo que dura.
    void DrawTip(Graphics g, string text, RectangleF anchor, int panelWidth, float a, Color fg, Color bg, bool left)
    {
        // Los textos largos se parten en varias líneas para no salirse de la tarjeta.
        var size = g.MeasureString(text, buttonFont, (int)(panelWidth - 24 * S));
        float tw = size.Width + 12 * S, th = size.Height + 6 * S;
        float x = Math.Max(Inset, Math.Min(left ? anchor.Left - 6 * S : anchor.Right - tw, panelWidth - tw - Inset));
        float y = anchor.Top - th - 4 * S;
        if (y < Inset) y = anchor.Bottom + 4 * S;
        var r = new RectangleF(x, y, tw, th);
        using (var path = Native.RoundRect(r, ControlRadius))
        using (var b = new SolidBrush(Anim.Fade(fg, a * 0.94f))) g.FillPath(b, path);
        var fmt = new StringFormat { Alignment = left ? StringAlignment.Near : StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using (var b = new SolidBrush(Anim.Fade(bg, a))) g.DrawString(text, buttonFont, b, left ? new RectangleF(r.X + 6 * S, r.Y, r.Width - 6 * S, r.Height) : r, fmt);
    }
}
