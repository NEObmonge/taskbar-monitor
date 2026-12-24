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

// Panel que aparece sobre el indicador. Se puede usar: el mouse puede entrar y presionar sus botones.
partial class InfoPopup : Form
{
    public Func<string, List<PanelLine>> Source;
    public InfoPopup Above; // menú desplegable que va encima de esta tarjeta
    public float S = 1;
    public bool Light;
    public string Key { get; private set; }
    public Rectangle AnchorRect;
    public uint Edge;

    RectangleF cur;
    float alpha, alphaTarget;
    readonly List<KeyValuePair<RectangleF, PanelAction>> hits = new List<KeyValuePair<RectangleF, PanelAction>>();
    // Mantener pulsada una fila la levanta para moverla dentro de su sección; mantener pulsado el título de una
    // sección colapsa todas y deja mover la sección entre las demás. Al soltar, se avisa el orden nuevo.
    public Action<string, List<string>> ItemsReordered;  // sección (DragScope) y las claves en su orden nuevo
    public Action<List<string>> SectionsReordered;       // las secciones en su orden nuevo
    const int HoldMs = 400;
    bool pressing;
    int pressTick, pressIndex = -1;
    Point pressPoint;
    string dragKey, dragScope;
    bool dragSection;
    int dragTarget;
    float dragY;
    List<PanelLine> shown = new List<PanelLine>();                       // las líneas tal como se dibujaron
    readonly List<RectangleF> lineRects = new List<RectangleF>();          // dónde quedó cada una (con el desplazamiento)
    public bool Dragging { get { return dragKey != null; } }
    public bool Pinned; // fijado puede quedar abierto mucho tiempo: en reposo se redibuja menos
    public string HoverId { get { return hoverId; } }
    public string Held;       // opción que sigue iluminada mientras su submenú está abierto
    public bool IgnoreClick;  // el clic que cierra un menú no hace nada más
    public void Touch() { dirty = true; } // en reposo, el panel se redibuja una vez por segundo: lo que cambie sus datos lo avisa aquí
    public bool Ready { get { return IsOpen && settled; } } // terminó de abrirse
    public bool Interacting { get { return Dragging || resizing; } }
    // La línea arrastrada flota en su propia ventana, apenas más grande y con sombra; las demás se corren con animación
    // para hacerle lugar.
    readonly FloatWindow floating = new FloatWindow();
    bool floatReady;
    float grabOffset, floatTop;       // de dónde se agarró, y dónde está la línea (en el panel)
    float floatCrop, floatH, floatPad; // parte de la línea que flota, su alto y el margen de la sombra
    float bodyShift;                  // al colapsar las secciones, lo que baja la lista para que la agarrada quede bajo el mouse
    bool shiftPending;
    string focusSection;              // la sección recién soltada: la lista se desplaza para que quede donde se soltó
    // Mientras algo se mueve, cada línea se dibuja una sola vez y se reutiliza su imagen.
    readonly Dictionary<string, Bitmap> sprites = new Dictionary<string, Bitmap>();
    List<PanelLine> frozen;           // las líneas no se vuelven a consultar mientras se arrastra o se cambia el ancho
    volatile bool dirty;
    bool moving, busyShown;
    int lastFrame, spritesW;
    readonly Layer layer = new Layer();
    // Dónde se ve cada línea que se mueve (en coordenadas del contenido): se acerca a su lugar cuadro a cuadro.
    readonly Dictionary<string, float> animY = new Dictionary<string, float>();
    string animFor;
    int animTick;
    // Ancho del panel lateral: se cambia arrastrando su borde derecho y se guarda.
    bool resizing;
    int resizeStartX;
    float resizeWidth = -1, resizeStartW;
    static string AnimId(PanelLine l) { return (l.Section ? "s:" : "r:") + l.DragKey; }

    string hoverId, flashId;
    int flashUntil;
    Font underlineFont;
    int hoverStart;
    Font emptyFont, metaFont, titleFont, bodyFont, boldFont, headFont, buttonFont, iconFont, pillFont;

    public InfoPopup()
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
        if (m.Msg == 0x21) { m.Result = (IntPtr)3; return; } // WM_MOUSEACTIVATE → MA_NOACTIVATE: no le quita el foco a nadie
        base.WndProc(ref m);
    }

    public bool IsOpen { get { return Visible && alphaTarget > 0; } }

    public bool Contains(Point screen) { return Visible && Bounds.Contains(screen); }

    // Panel lateral como el de Widgets de Windows: pegado al borde izquierdo, de arriba abajo del área de trabajo y
    // sin redondeo, con ancho fijo y letra de tamaño normal; lo que no cabe se desplaza con la rueda del mouse y el
    // encabezado queda fijo.
    public bool Side;
    float SideWidth { get { return resizeWidth > 0 ? resizeWidth : SavedWidth(S); } }
    // Todos los paneles (y Ajustes) comparten el ancho: al pasar de uno a otro solo cambia el contenido.
    public static float SavedWidth(float s) { return Math.Max(420, Math.Min(900, Config.GetInt("PanelWidth", Config.GetInt("PanelWidth.jira", 520)))) * s; }
    float MinSide { get { return 420 * S; } }
    float MaxSide { get { return 900 * S; } }
    float scroll, contentH;
    int openTick;
    const int SlideMs = 200;
    // La letra del panel lateral: 14 px en vez de los 12 de las tarjetas, y las filas crecen en la misma proporción.
    float T { get { return Side ? 14f / 12f : 1; } }

    // Cuánto se ve un botón del encabezado que aparece y desaparece (de 0 a 1), con la curva de cambiar de panel.
    readonly Dictionary<string, KeyValuePair<bool, int>> presence = new Dictionary<string, KeyValuePair<bool, int>>();

    public void OpenFor(string key, Rectangle anchor, uint edge)
    {
        bool changed = key != Key || (key == "ctx-sub-menu" && anchor != AnchorRect), wasOpen = IsOpen;
        Key = key;
        AnchorRect = anchor;
        Edge = edge;
        if (changed) { hoverId = null; scroll = 0; scrollTick = Environment.TickCount; }
        if (!wasOpen) openTick = Environment.TickCount;
        settled = false;
        var lines = Source(key);
        if (lines == null || lines.Count == 0) { CloseNow(); return; }
        alphaTarget = 1;
        bool swap = swapOld != null && Side;
        holdPush = swap; // se dibuja el panel nuevo, pero lo muestra la transición
        Frame();
        holdPush = false;
        if (swap) StartSwap(new Theme(Light).Page);
    }

    bool holdPush;

    // Abre, cambia y cierra de golpe, sin transiciones.
    public void CloseNow()
    {
        alphaTarget = 0;
        if (Dragging) ResetDrag();
        pressing = resizing = false;
        resizeWidth = -1;
        Key = null;
        Held = hoverId = null;
        IgnoreClick = false;
        StopSwap();
        if (Visible) Hide();
    }

    // Lo llama el reloj de animación (60 veces por segundo): solo se redibuja si algo cambió o se está moviendo; en
    // reposo, 10 veces por segundo alcanza para reflejar los datos nuevos.
    public void Tick()
    {
        if (Key == null) return;
        // Se soltó el botón sin que llegara el aviso (por ejemplo, otra ventana tomó el mouse): se termina igual.
        if (Interacting && (Control.MouseButtons & MouseButtons.Left) == 0) { if (Dragging) Drop(); else EndResize(); return; }
        if (swapping) return;
        int now = Environment.TickCount;
        if (!settled && now - openTick > SlideMs + 40) { settled = true; Frame(); if (Settled != null) Settled(); }
        bool hold = pressing && !Dragging && now - pressTick >= HoldMs && pressIndex >= 0 && pressIndex < shown.Count && shown[pressIndex].DragKey != null;
        if (Dragging) EdgeScroll();
        int hovering = now - hoverStart; // el tooltip aparece entre los 450 y los 600 ms
        if (dirty || moving || busyShown || hold || now - scrollTick < BarHoldMs + BarFadeMs + 60 || now - openTick < SlideMs + 60 || (!Interacting && (now - lastFrame >= (Side ? 1000 : 100) || (hovering > 430 && hovering < 640)))) Frame();
    }

    public void Frame()
    {
        if (Key == null) return;
        if (swapping) { dirty = true; return; } // la transición tiene la pantalla
        dirty = false;
        lastFrame = Environment.TickCount;
        // Pulsación larga sobre algo que se puede mover: empieza el arrastre.
        if (pressing && !Dragging && Environment.TickCount - pressTick >= HoldMs && pressIndex >= 0 && pressIndex < shown.Count)
        {
            var l = shown[pressIndex];
            if (l.DragKey != null)
            {
                dragKey = l.DragKey; dragScope = l.DragScope; dragSection = l.Section;
                dragY = pressPoint.Y;
                var peers = DragPeers(shown);
                dragTarget = Math.Max(0, peers.FindIndex(x => x.DragKey == dragKey));
                hoverId = null;
                textTip = null;
                // Lo que flota de un título es solo la franja del texto, no el espacio que tiene arriba.
                float lineH = pressIndex < lineRects.Count ? lineRects[pressIndex].Height : 0;
                floatH = dragSection ? LineH + 10 * S : lineH;
                floatCrop = dragSection ? lineH - S - floatH : 0;
                grabOffset = pressIndex < lineRects.Count ? Math.Max(0, Math.Min(floatH, pressPoint.Y - lineRects[pressIndex].Top - floatCrop)) : 0;
                floatReady = false;
                shiftPending = dragSection;
                ClearSprites();
                Cursor = GrabCursor.Get(S); // la mano cerrada, agarrando
            }
        }
        if (!Interacting || frozen == null) frozen = Source(Key);
        var lines = Preview(frozen);
        if (lines == null || lines.Count == 0) { CloseNow(); return; }
        float[] heights;
        var size = Measure(lines, out heights);
        contentH = size.Height;
        if (IsSub) size.Height = Math.Min(size.Height, SubMax * S);
        cur = TargetRect(size);
        float scrollBefore = scroll;
        if (focusSection != null)
        {
            int at = lines.FindIndex(x => x.Section && x.DragKey == focusSection);
            if (at >= 0) scroll = topPad + heights.Take(at).Sum() - floatTop;
            focusSection = null;
        }
        scroll = Math.Max(0, Math.Min(scroll, contentH - cur.Height));
        if (shiftPending)
        {
            // Con todo colapsado la lista es corta: se baja para que el título agarrado siga donde está el mouse.
            shiftPending = false;
            int at = lines.FindIndex(x => x.Section && x.DragKey == dragKey);
            float natural = at >= 0 ? topPad + heights.Take(at + 1).Sum() - S - floatH : 0;
            bodyShift = Math.Max(0, Math.Min(dragY - grabOffset - natural, cur.Height - contentH));
        }
        // Al colapsar o expandir cambia el desplazamiento: cada línea arranca desde donde se veía.
        if (scroll != scrollBefore)
            foreach (var k in animY.Keys.ToList()) animY[k] += scroll - scrollBefore;
        alpha = 1;
        if (Side)
        {
            // Sale del borde izquierdo de la pantalla, como el panel de Widgets.
            float e = Anim.EaseOut((Environment.TickCount - openTick) / (float)SlideMs);
            cur.X -= (1 - e) * cur.Width;
        }
        Render(lines, heights, cur);
    }

    // Donde va la ventana flotante según el mouse, sin salirse del panel por arriba ni por abajo.
    Point FloatPosition()
    {
        float y = Math.Max(headerH + 4 * S, Math.Min(cur.Height - floatH - 4 * S, dragY - grabOffset));
        floatTop = y - floatCrop;
        return new Point((int)Math.Round(cur.X + CardM - floatPad), (int)Math.Round(cur.Y + y - floatPad));
    }

    const int BarHoldMs = 700, BarFadeMs = 350;
    int scrollTick = -100000; // cuándo se desplazó por última vez
    float BarAlpha() { return snapshotPath != null ? 0 : Anim.Clamp(1 - (Environment.TickCount - scrollTick - BarHoldMs) / (float)BarFadeMs); }

    void EndResize()
    {
        resizing = false;
        if (resizeWidth > 0) Config.Set("PanelWidth", ((int)Math.Round(resizeWidth / S)).ToString());
        resizeWidth = -1;
        Frame();
        settled = false; // quien tenga una ventana encima la vuelve a acomodar
    }

    // Las líneas que se mueven junto con la arrastrada: las filas de su sección, o los títulos de las secciones.
    List<PanelLine> DragPeers(List<PanelLine> lines)
    {
        return dragSection ? lines.Where(x => x.Section).ToList()
            : lines.Where(x => x.Kind == PanelLine.K.Row && x.DragKey != null && x.DragScope == dragScope).ToList();
    }

    // Lo que se ve mientras se arrastra: la línea arrastrada ya en el lugar donde quedaría. Al mover una sección, todas
    // se colapsan y solo quedan sus títulos.
    List<PanelLine> Preview(List<PanelLine> lines)
    {
        if (lines == null || !Dragging) return lines;
        if (dragSection)
        {
            var heads = lines.Where(x => x.Section).ToList();
            var moving = heads.FirstOrDefault(x => x.DragKey == dragKey);
            if (moving == null) return lines;
            heads.Remove(moving);
            heads.Insert(Math.Max(0, Math.Min(dragTarget, heads.Count)), moving);
            var result = new List<PanelLine>();
            if (lines.Count > 0 && lines[0].Kind == PanelLine.K.Title) result.Add(lines[0]);
            result.AddRange(heads);
            return result;
        }
        var peers = DragPeers(lines);
        var dragged = peers.FirstOrDefault(x => x.DragKey == dragKey);
        if (dragged == null) return lines;
        var order = peers.Where(x => x != dragged).ToList();
        order.Insert(Math.Max(0, Math.Min(dragTarget, order.Count)), dragged);
        // Se reemplazan en los mismos lugares que ocupan las filas de la sección.
        var output = new List<PanelLine>(lines);
        int n = 0;
        for (int i = 0; i < output.Count; i++)
            if (peers.Contains(output[i])) output[i] = order[n++];
        return output;
    }

    Font largeFont;

    // Lo que necesita una línea que se dibuja sola. Al medir no registra nada.
    PaintContext Painting(Graphics g, RectangleF box)
    {
        if (largeFont == null) largeFont = PickFont(new[] { "Segoe UI Variable Display Semibold", "Segoe UI Variable Text Semibold", "Segoe UI Semibold" }, 18f * S);
        return new PaintContext
        {
            G = g, Box = box, S = S, Pad = SubPadV, Line = LineH, Gap = SubGap, Single = GroupRow, Theme = new Theme(Light), Body = bodyFont, Bold = boldFont, Meta = metaFont, Large = largeFont, Icon = iconFont,
            Again = () => busyShown = true,
            OpenMenu = (r, acts) => { if (MenuRequested != null) MenuRequested(acts, RectangleToScreen(Rectangle.Round(r))); },
            Hover = Hov, Width = (text, font) => TextWidth(g, text, font),
            Hit = (r, act) => hits.Add(new KeyValuePair<RectangleF, PanelAction>(r, act)),
            Tip = (r, text) => textHits.Add(new KeyValuePair<RectangleF, string>(r, text)),
            Menu = (r, acts) => ctxHits.Add(new KeyValuePair<RectangleF, List<PanelAction>>(r, acts)),
            Glyph = (icon, r, color) => { using (var b = new SolidBrush(color)) DrawIcon(g, icon, b, new RectangleF(r.X, r.Y + 1, r.Width, r.Height), new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap }); }
        };
    }

    float PanelHeight() { return Side ? PanelDock.AreaOf(Screen.FromRectangle(AnchorRect)).Height : 0; }

    RectangleF TargetRect(SizeF size)
    {
        if (Side)
        {
            var work = PanelDock.AreaOf(Screen.FromRectangle(AnchorRect));
            return new RectangleF(work.Left, work.Top, size.Width, work.Height);
        }
        var screen = Screen.FromRectangle(AnchorRect).Bounds;
        float gap = 10 * S, x = AnchorRect.Left, y;
        if (Edge == Native.ABE_TOP) y = AnchorRect.Bottom + gap;
        else if (Edge == Native.ABE_LEFT) { x = AnchorRect.Right + gap; y = AnchorRect.Top; }
        else if (Edge == Native.ABE_RIGHT) { x = AnchorRect.Left - size.Width - gap; y = AnchorRect.Top; }
        else y = AnchorRect.Top - size.Height - gap;
        // Si no cabe donde toca, se abre del otro lado del botón y, si tampoco, a su costado: nunca encima de él
        // (encajarlo en la pantalla tapaba el botón que abrió el menú, por ejemplo el ⋯ de un worktree abajo).
        if (Edge == Native.ABE_TOP && y + size.Height > screen.Bottom - 4)
        {
            float above = AnchorRect.Top - size.Height - gap;
            if (above >= screen.Top + 4) y = above;
            else { x = AnchorRect.Left - size.Width - 4 * S; if (x < screen.Left + 4) x = AnchorRect.Right + 4 * S; y = screen.Bottom - size.Height - 4; }
        }
        else if (Edge != Native.ABE_TOP && Edge != Native.ABE_LEFT && Edge != Native.ABE_RIGHT && y < screen.Top + 4)
            y = AnchorRect.Bottom + gap;
        x = Math.Max(screen.Left + 4, Math.Min(x, screen.Right - size.Width - 4));
        y = Math.Max(screen.Top + 4, Math.Min(y, screen.Bottom - size.Height - 4));
        return new RectangleF(x, y, size.Width, size.Height);
    }

    // Medir texto es lo más caro de cada cuadro: el ancho de cada texto y el alto de cada título partido se guardan.
    readonly Dictionary<Tuple<Font, string>, float> widths = new Dictionary<Tuple<Font, string>, float>();
    readonly Dictionary<Tuple<Font, string, int>, float> wrapped = new Dictionary<Tuple<Font, string, int>, float>();

    // La forma de una lista en píxeles enteros: con el modo de píxel por defecto la línea de 1 px cae justo sobre una fila
    // o columna de píxeles y se ve fina y nítida, como los bordes nativos.
    GraphicsPath CardPath(RectangleF card)
    {
        float top = (float)Math.Round(card.Y), bottom = (float)Math.Round(card.Bottom);
        return Native.RoundRect(new RectangleF((float)Math.Round(card.X), top, (float)Math.Round(card.Width) - 1, bottom - top - 1), CardR);
    }

    SizeF Measure(List<PanelLine> lines, out float[] heights)
    {
        EnsureFonts();
        heights = new float[lines.Count];
        var grp = Groups(lines);
        using (var probe = new Bitmap(1, 1))
        using (var g = Graphics.FromImage(probe))
        {
            g.TextRenderingHint = Theme.Hint;
            float need = 0;
            if (!Side) foreach (var l in lines) need = Math.Max(need, NaturalWidth(g, l)); // el panel lateral tiene ancho fijo
            panelWidth = Side ? (float)Math.Ceiling(SideWidth) : (float)Math.Ceiling(Math.Max(MinWidth, Math.Min(MaxWidth, need + 2 * Pad)));
            float inner = PanelWidth - 2 * Pad;
            for (int i = 0; i < lines.Count; i++)
            {
                var l = lines[i];
                switch (l.Kind)
                {
                    case PanelLine.K.Title: heights[i] = Ctl; break;
                    case PanelLine.K.Muted: heights[i] = 19 * T * S + (i > 0 && (grp[i - 1] >= 0 || lines[i - 1].Kind == PanelLine.K.Paint) ? 10 * S : 0); break; // aire después de una lista
                    case PanelLine.K.Header: heights[i] = l.Left == "" ? 8 * S : (i <= (Side ? 1 : 0) ? 0 : (Side ? 18 : 12) * S) + 19 * T * S + 6 * S; break;
                    case PanelLine.K.Row:
                        int sub = grp[i] >= 0 ? SubLines(g, l, SubWidth(l)) : 0;
                        heights[i] = sub > 0 ? (float)Math.Round(2 * SubPadV + LineH + SubGap + sub * LineH + MetaHeight(g, l, SubWidth(l))) : grp[i] >= 0 ? GroupRow : Ctl;
                        break;
                    case PanelLine.K.Paint: heights[i] = (float)Math.Round(l.PaintHeight(Painting(g, new RectangleF(CardM, 0, PanelWidth - 2 * CardM, 0)))); break;
                    case PanelLine.K.Empty: break; // ocupa lo que sobra, ver abajo
                    default: heights[i] = g.MeasureString(l.Left, bodyFont, (int)inner).Height + 4 * S; break;
                }
            }
        }
        // Arriba y abajo: si la primera o la última línea se ilumina al pasar el mouse, su fondo queda a Inset del borde,
        // igual que a los lados; si no, el texto queda a Pad.
        Func<PanelLine, bool> lit = l => l.RowAct != null || (l.Kind == PanelLine.K.Title && l.AllButtons.Any());
        // El borde de lo que se ilumina (fila completa, o un botón de 22 px centrado en su línea) queda a Inset.
        var hs = heights;
        Func<int, float> edgePad = i => !lit(lines[i]) ? Pad : lines[i].RowAct != null ? Inset : Inset - (hs[i] - Ctl) / 2;
        topPad = lines.Count > 0 ? edgePad(0) : Pad;
        // Encabezado con fondo propio: el título y sus botones a Inset del borde dentro de una franja con una línea
        // debajo; el contenido empieza después, con el mismo margen que tendría al tope de la tarjeta.
        headerH = 0;
        if (lines.Count > 0 && lines[0].Kind == PanelLine.K.Title)
        {
            float gap = Side ? 8 * S : lines.Count < 2 ? 0 : lit(lines[1]) && lines[1].RowAct != null ? Inset : lit(lines[1]) ? Inset - (hs[1] - Ctl) / 2 : Pad - 4 * S;
            if (Side)
            {
                topPad = (SideHeader - HdrBtn) / 2;
                headerH = SideHeader;
                hs[0] = HdrBtn + topPad + gap;
            }
            else
            {
                topPad = Inset;
                headerH = Inset + HdrCtl + Inset;
                hs[0] = HdrCtl + Inset + gap;
            }
        }
        if (IsMenu) topPad = lines.Count > 0 && lines[0].Kind == PanelLine.K.Header ? 10 * S : 8 * S;
        bottomPad = Side ? 12 * S : IsMenu ? 8 * S : lines.Count > 0 ? edgePad(lines.Count - 1) : Pad;
        int empty = lines.FindIndex(l => l.Kind == PanelLine.K.Empty);
        if (empty >= 0) heights[empty] = Math.Max(180 * S, (float)Math.Floor(PanelHeight() - topPad - bottomPad - heights.Sum()));
        return new SizeF(PanelWidth, topPad + bottomPad + heights.Sum());
    }

    // Rectángulo en pantalla de un botón de la tarjeta (para abrir un menú debajo).
    public Rectangle? ButtonRect(string id)
    {
        foreach (var h in hits)
            if (h.Value.Id == id)
                return new Rectangle(Left + (int)h.Key.X, Top + (int)h.Key.Y, (int)h.Key.Width, (int)h.Key.Height);
        return null;
    }

    string snapshotPath;

    // Guarda la tarjeta de un indicador como imagen, tal como se dibuja, sin mostrarla (para revisar el diseño).
    public bool snapshotHover;
    HashSet<string> snapshotForced;
    bool Hov(string id) { return hoverId == id || Held == id || (snapshotForced != null && snapshotForced.Contains(id)); }

    public void Snapshot(string key, string path)
    {
        string before = Key;
        Key = key;
        var lines = Source(key);
        Key = before;
        if (lines == null || lines.Count == 0) return;
        float[] heights;
        Key = key;
        var size = Measure(lines, out heights);
        snapshotPath = path;
        // Para revisar el diseño: "hover" ilumina la primera fila y el primer botón de cada línea a la vez.
        string hoverBefore = hoverId;
        var forced = new HashSet<string>();
        if (snapshotHover)
            foreach (var l in lines)
            {
                if (l.RowAct != null) forced.Add(l.RowAct.Id);
                var b = l.AllButtons.FirstOrDefault(); if (b != null) forced.Add(b.Id);
            }
        snapshotForced = forced;
        float contentBefore = contentH, scrollBefore = scroll;
        contentH = size.Height; scroll = 0; // la imagen lleva todo el contenido, sin desplazar
        try { Render(lines, heights, new RectangleF(0, 0, size.Width, size.Height)); }
        finally { snapshotPath = null; Key = before; snapshotForced = null; hoverId = hoverBefore; contentH = contentBefore; scroll = scrollBefore; }
    }

    readonly List<KeyValuePair<RectangleF, string>> textHits = new List<KeyValuePair<RectangleF, string>>();
    string textTip;
    Point lastMouse = new Point(-1, -1);

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || !Side || IgnoreClick) return;
        if (OnEdge(e.Location))
        {
            resizing = true;
            resizeStartX = Cursor.Position.X;
            resizeStartW = PanelWidth;
            return;
        }
        pressing = true;
        pressTick = Environment.TickCount;
        pressPoint = e.Location;
        pressIndex = lineRects.FindIndex(r => r.Contains(e.Location));
    }

    // El borde derecho del panel lateral (6 px) cambia su ancho.
    bool OnEdge(Point p) { return Side && p.X >= Width - 6 * S; }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (resizing)
        {
            float next = Math.Max(MinSide, Math.Min(MaxSide, resizeStartW + Cursor.Position.X - resizeStartX));
            if (next != resizeWidth) { resizeWidth = next; Frame(); }
            return;
        }
        if (!Dragging && !pressing && OnEdge(e.Location))
        {
            Cursor = Cursors.SizeWE;
            if (hoverId != null) { hoverId = null; dirty = true; }
            return;
        }
        if (Dragging)
        {
            // Primero se mueve la ventana flotante (inmediato); el panel solo se redibuja si cambia el lugar donde caería.
            dragY = e.Y;
            if (floatReady) floating.Location = FloatPosition();
            UpdateTarget();
            if (dirty) Frame();
            return;
        }
        if (pressing && (Math.Abs(e.X - pressPoint.X) > SystemInformation.DragSize.Width || Math.Abs(e.Y - pressPoint.Y) > SystemInformation.DragSize.Height))
            pressing = false; // se movió antes de tiempo: no es una pulsación larga
        PanelAction over = null;
        foreach (var h in hits) if (h.Key.Contains(e.Location)) over = h.Value;
        lastMouse = e.Location;
        string text = null;
        foreach (var t in textHits) if (t.Key.Contains(e.Location)) text = t.Value;
        if (text != textTip) { textTip = text; hoverStart = Environment.TickCount; dirty = true; }
        string id = over != null ? over.Id : null;
        // La mano solo sobre lo que se puede presionar; se ajusta en cada movimiento.
        Cursor = over != null && over.Enabled ? Cursors.Hand : Cursors.Default;
        if (id == hoverId) return;
        hoverId = id;
        hoverStart = Environment.TickCount;
        dirty = true;
    }

    // La rueda desplaza el panel lateral cuando su contenido no cabe (tres filas por paso, como Windows).
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if ((!Side && !IsSub) || !IsOpen) return;
        float next = Math.Max(0, Math.Min(contentH - cur.Height, scroll - e.Delta / 120f * 3 * Ctl));
        if (next == scroll) return;
        scroll = next;
        scrollTick = Environment.TickCount;
        Frame();
        if (lastMouse.X >= 0) OnMouseMove(new MouseEventArgs(MouseButtons.None, 0, lastMouse.X, lastMouse.Y, 0)); // lo que quedó bajo el mouse
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        dirty = true;
        hoverId = null;
        textTip = null;
        lastMouse = new Point(-1, -1);
    }

    readonly List<KeyValuePair<RectangleF, List<PanelAction>>> ctxHits = new List<KeyValuePair<RectangleF, List<PanelAction>>>();
    public Action<List<PanelAction>, Rectangle> MenuRequested; // lo mismo, desde un botón: el botón en pantalla
    public Action<List<PanelAction>, Point, Rectangle> ContextRequested; // clic derecho: acciones, mouse y la fila en pantalla

    protected override void OnMouseUp(MouseEventArgs e)
    {
        pressing = false;
        dirty = true;
        if (resizing) { EndResize(); return; }
        if (e.Button == MouseButtons.Left && Dragging) { Drop(); return; } // no es un clic
        if (e.Button == MouseButtons.Right)
        {
            foreach (var h in ctxHits)
                if (h.Key.Contains(e.Location) && ContextRequested != null)
                {
                    var tl = PointToScreen(new Point((int)h.Key.X, (int)h.Key.Y));
                    ContextRequested(h.Value, PointToScreen(e.Location), new Rectangle(tl.X, tl.Y, (int)h.Key.Width, (int)h.Key.Height));
                    break;
                }
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        if (IgnoreClick) { IgnoreClick = false; return; }
        // De atrás hacia adelante: un botón dentro de una fila clicable tiene prioridad sobre la fila.
        foreach (var h in Enumerable.Reverse(hits))
        {
            if (!h.Key.Contains(e.Location)) continue;
            var act = h.Value;
            if (!act.Enabled) break;
            if (act.IsBusy) return; // ya está trabajando
            bool ran = false;
            try { act.Run(); ran = true; } catch (Exception ex) { Program.LogError(ex); }
            dirty = true;
            if (ran && act.Done != null) { flashId = act.Id; flashUntil = Environment.TickCount + 1200; }
            break;
        }
    }
}
