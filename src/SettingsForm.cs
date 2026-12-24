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

// Ajustes de cada persona. Es el contenido de un panel como los demás: el panel pone el fondo, el encabezado, las
// animaciones y cuándo se cierra; esta ventana, sin bordes, va encima con los controles de verdad (cajas de texto) y se
// queda guardada mientras no se ve. Todo se aplica al momento: no hay botón de guardar.
class SettingsForm : Form
{
    readonly float s;
    readonly bool light;
    readonly Action onChanged;
    readonly Color page, cardFill, cardBorder, fg, muted, fieldFill, fieldLine, accent, good, bad;
    readonly Font bodyFont, sectionFont, smallFont, iconFont;
    readonly ToolTip tips = new ToolTip { InitialDelay = 250, AutoPopDelay = 30000, ReshowDelay = 100 };
    readonly FlowLayoutPanel flow;
    readonly Panel view;     // lo que se ve de la lista, debajo del encabezado
    readonly Control bar;    // barra de desplazamiento fina
    readonly WinTimer barFade = new WinTimer { Interval = 30 };
    readonly Action onReload; // los ajustes cambiaron todos (importar): hay que armar la pantalla de nuevo
    public Action<bool> Scrolled = on => { }; // para la línea debajo del encabezado del panel
    bool waitingFocus;
    int scrollY, hold, scrollTick;       // hold > 0: hay un diálogo o un inicio de sesión en curso y no se cierra solo
    readonly int contentW;
    readonly WinTimer calDelay = new WinTimer { Interval = 700 }, jiraDelay = new WinTimer { Interval = 700 };
    readonly FieldBox jiraSite, jiraEmail, jiraToken;
    FieldBox calUrl; // solo sin cuenta de Google
    Label calStatus;
    readonly Label jiraStatus;
    readonly Card reposCard, googleCard;
    FlowLayoutPanel googleActions;
    int googleRowY;
    bool? calendarWithGoogle; // con qué se armó la tarjeta del calendario
    int calVersion, jiraVersion;

    public SettingsForm(bool light, Size size, Action onChanged, Action onReload)
    {
        this.onReload = onReload;
        this.light = light;
        this.onChanged = onChanged;
        s = DeviceDpi / 96f;
        var theme = new Theme(light);
        accent = theme.Active; // la app no usa el color de acento de Windows: lo activo va en gris oscuro, o claro en modo oscuro
        page = theme.Page; cardFill = theme.Card; cardBorder = theme.Edge; fg = theme.Text; muted = theme.Muted; fieldFill = theme.Field; fieldLine = theme.FieldLine;
        good = light ? Color.FromArgb(15, 123, 15) : Color.FromArgb(108, 203, 95);
        bad = light ? Color.FromArgb(196, 43, 28) : Color.FromArgb(255, 153, 164);
        // Los mismos tamaños que los demás paneles: texto de 14 px, encabezados seminegrita y título de 20 px.
        bodyFont = InfoPopup.PickFont(new[] { "Segoe UI Variable Text", "Segoe UI" }, 14f * s);
        smallFont = InfoPopup.PickFont(new[] { "Segoe UI Variable Text", "Segoe UI" }, 12f * s);
        sectionFont = InfoPopup.PickFont(new[] { "Segoe UI Variable Text Semibold", "Segoe UI Semibold" }, 14f * s);
        iconFont = InfoPopup.PickFont(new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" }, 12f * s);

        Text = "TaskBar Monitor";
        AutoScaleMode = AutoScaleMode.None;
        Font = bodyFont;
        BackColor = page;
        ForeColor = fg;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { } // el de la app
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        KeyPreview = true;
        StartPosition = FormStartPosition.Manual;
        Bounds = new Rectangle(-32000, -32000, size.Width, size.Height);
        contentW = Width + S(7) - 2 * S(12); // termina 7 px antes que el panel: ahí está el borde que cambia el ancho
        view = new Panel { Dock = DockStyle.Fill, BackColor = page };
        Controls.Add(view);
        view.Size = ClientSize;
        bar = new Control { BackColor = page, Width = Math.Max(2, S(2)), Visible = false };
        view.Controls.Add(bar);
        barFade.Tick += (o, e) =>
        {
            // Aparece al desplazarse y se desvanece al dejar de hacerlo, como en los demás paneles.
            float a = Anim.Clamp(1 - (Environment.TickCount - scrollTick - 700) / 350f);
            bar.BackColor = Anim.Mix(page, fg, 0.35f * a);
            if (a <= 0) { bar.Visible = false; barFade.Stop(); }
        };
        flow = new BufferedFlow
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = page, Width = view.Width,
            Padding = new Padding(S(12), 0, 0, 0), Location = Point.Empty
        };
        view.Controls.Add(flow);
        // El alto de la lista es el de sus tarjetas (el automático de Windows Forms se queda corto).
        flow.Layout += (o, e) =>
        {
            int bottom = flow.Controls.Count == 0 ? 0 : flow.Controls.Cast<Control>().Max(c => c.Bottom) + S(16);
            if (flow.Height != bottom) flow.Height = bottom;
        };
        flow.SizeChanged += (o, e) => ScrollTo(scrollY);

        Section("Indicadores", "Los íconos de la barra de tareas. Los que apagues dejan de verse; algunos aparecen solo cuando hay algo que mostrar.");
        var card = NewCard();
        ToggleRow(card, "Recursos", "Uso de CPU (columna izquierda) y RAM (derecha). El clic abre el Administrador de tareas.", "ShowResources");
        ToggleRow(card, "Jira", "Muestra cuántos tickets asignados tienes por hacer y te deja abrirlos.", "ShowJira");
        ToggleRow(card, "Git", "Avisa cuando un repositorio o alguno de sus worktrees tiene cambios sin commit.", "ShowRepos");
        ToggleRow(card, "Calendario", "Muestra cuánto falta para tu próxima reunión, desde una hora antes, y te deja unirte.", "ShowMeeting");
        card.Finish();

        Section("Jira", null);
        card = NewCard();
        jiraSite = FieldRow(card, "Sitio", "Por ejemplo tuempresa.atlassian.net, o solo tuempresa.", Config.Get("JiraSite", ""), false, null);
        card.Separator();
        jiraEmail = FieldRow(card, "Correo", null, Config.Get("JiraEmail", ""), false, null);
        card.Separator();
        jiraToken = FieldRow(card, "Token de API", "Atlassian pide el correo junto con el token. Se guarda cifrado en este equipo.",
            Config.GetSecret("JiraToken"), true, Link("Crear token", "https://id.atlassian.com/manage-profile/security/api-tokens", cardFill));
        jiraStatus = InlineStatus(card);
        card.Separator();
        var clickUrl = FieldRow(card, "Mi tablero de Jira",
            "La dirección que abre el botón Tablero del panel de Jira. Si la dejas vacía, abre tus tickets abiertos.",
            Config.Get("JiraClickUrl", ""), false, null);
        clickUrl.Box.TextChanged += (o, e) => Config.Set("JiraClickUrl", clickUrl.Box.Text.Trim());
        card.Finish();
        foreach (var f in new[] { jiraSite, jiraEmail, jiraToken }) f.Box.TextChanged += (o, e) => Restart(jiraDelay);
        jiraDelay.Tick += (o, e) => { jiraDelay.Stop(); ApplyJira(true); };

        Section("Git", "Agrega cada repositorio que quieras seguir. Sus worktrees se detectan solos, estén en la carpeta que estén, y aparecen " +
            "o desaparecen cuando los creas o los eliminas.");
        reposCard = NewCard();
        BuildRepos();

        // Mismo orden que los indicadores del taskbar: el calendario al final.
        Section("Calendario", null);
        googleCard = NewCard();
        BuildCalendar();
        calDelay.Tick += (o, e) => { calDelay.Stop(); ApplyCalendar(true); };

        Section("General", null);
        card = NewCard();
        ToggleRow(card, "Al fijar un panel, acomodar las ventanas", "Encendido: las demás ventanas se achican o se corren para quedar al lado del panel fijado, y vuelven a su lugar " +
            "al soltarlo. Apagado: el panel queda fijo por encima de ellas, sin moverlas.", "DockWhenPinned");
        card.Separator();
        Row(card, "Exportar ajustes", "Guarda tus preferencias en un archivo para pasárselo a otra persona o a otro equipo. " +
            "No incluye tokens, la sesión de Google ni tu correo.", Link("Exportar…", ExportSettings));
        card.Separator();
        Row(card, "Importar ajustes", "Aplica las preferencias de un archivo exportado. Tus sesiones no cambian; si el archivo trae otro sitio de Jira, hay que volver a poner el token.", Link("Importar…", ImportSettings));
        card.Separator();
        var version = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, BackColor = cardFill, Margin = new Padding(0) };
        FillVersion(version); // antes de la fila: así se ubica con su tamaño real
        version.Size = version.PreferredSize;
        Row(card, "Versión " + Updater.CurrentText, "La app revisa si hay una versión nueva al abrir y cada 6 horas; si la hay, aparece un ícono en el taskbar para actualizar.", version);
        versionCard = card;
        card.Separator();
        var auto = MakeToggle(Config.Get("AutoUpdate", "0") == "1");
        auto.CheckedChanged += (o, e) => Config.Set("AutoUpdate", auto.Checked ? "1" : "0");
        Row(card, "Actualizar automáticamente", "Cuando sale una versión nueva se instala sola, mientras no tengas ningún panel abierto. La app se reinicia en un momento.", auto);
        card.Finish();

    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= 0x80; return cp; } // WS_EX_TOOLWINDOW: no aparece en Alt+Tab
    }

    // Hay un diálogo abierto o un inicio de sesión en el navegador: el panel no se cierra por eso.
    public bool Busy { get { return hold > 0; } }

    // Cómo se ve ahora, para que el panel lo anime.
    public Bitmap Picture()
    {
        if (!Visible) { Location = new Point(-32000, -32000); Show(); }
        bar.Visible = false;
        var b = new Bitmap(view.Width, view.Height, PixelFormat.Format32bppPArgb);
        view.DrawToBitmap(b, new Rectangle(Point.Empty, view.Size));
        return b;
    }

    // Va a verse otra vez: las conexiones se vuelven a comprobar.
    public void Renew(bool fromStart)
    {
        if (fromStart) ScrollTo(0);
        BuildRepos(); // pudo cambiar cuántos worktrees hay
        UpdateGoogleRow();
        TestCalendar();
        if (jiraSite.Box.Text.Trim() != "" && jiraEmail.Box.Text.Trim() != "" && jiraToken.Box.Text.Trim() != "")
            TestJira(Jira.Normalize(jiraSite.Box.Text), jiraEmail.Box.Text.Trim(), jiraToken.Box.Text.Trim());
    }

    // Se deja de ver: lo que se escribió recién también se guarda.
    public void Park()
    {
        Flush();
        choices.CloseNow();
        Hide();
    }

    void Flush()
    {
        if (calDelay.Enabled) { calDelay.Stop(); ApplyCalendar(false); }
        if (jiraDelay.Enabled) { jiraDelay.Stop(); ApplyJira(false); }
    }

    // Abre un diálogo sin que el panel se cierre por perder el foco.
    T ShowModal<T>(Func<T> show)
    {
        hold++;
        try { return show(); }
        finally { hold--; if (!IsDisposed) Activate(); }
    }

    DialogResult Say(string text) { return ShowModal(() => MessageBox.Show(this, text, "Ajustes")); }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        scrollTick = Environment.TickCount;
        barFade.Start();
        ScrollTo(scrollY - (int)(e.Delta / 120f * S(105)));
    }

    void ScrollTo(int y)
    {
        int max = Math.Max(0, flow.Height - view.Height);
        scrollY = Math.Max(0, Math.Min(y, max));
        flow.Top = -scrollY;
        Scrolled(scrollY > 0);
        if (max == 0 || !Visible) return;
        int track = view.Height - S(8), thumb = Math.Max(S(24), track * view.Height / flow.Height);
        bar.Bounds = new Rectangle(view.Width - bar.Width, S(4) + (track - thumb) * scrollY / max, bar.Width, thumb);
        bar.BringToFront();
        bar.BackColor = Anim.Mix(page, fg, 0.35f);
        bar.Visible = scrollTick != 0;
    }

    // Al pasar con Tab a un campo que no se ve, la lista se desplaza hasta él.
    void Reveal(Control c)
    {
        int top = flow.PointToClient(c.PointToScreen(Point.Empty)).Y;
        if (top - scrollY < S(8)) ScrollTo(top - S(40));
        else if (top + c.Height - scrollY > view.Height - S(8)) ScrollTo(top + c.Height - view.Height + S(24));
    }

    // Al volver a la ventana, la cuenta de Google refleja lo que haya cambiado (por ejemplo, si se agregó google-oauth.json).
    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (waitingFocus) { waitingFocus = false; hold--; }
        UpdateGoogleRow();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        Flush();
        base.OnFormClosing(e);
    }

    int RowH { get { return S(44); } }
    int S(float v) { return (int)Math.Round(v * s); }

    static void Restart(WinTimer t) { t.Stop(); t.Start(); }

    static string WrapText(string text, int width)
    {
        var sb = new StringBuilder();
        int col = 0;
        foreach (var word in text.Split(' '))
        {
            if (col > 0 && col + word.Length > width) { sb.Append('\n'); col = 0; }
            else if (col > 0) { sb.Append(' '); col++; }
            sb.Append(word);
            col += word.Length;
        }
        return sb.ToString();
    }

    Label MakeLabel(string text, Font font, Color color, Color bg)
    {
        var l = new SmoothLabel { Text = text, Font = font, ForeColor = color, BackColor = bg, AutoSize = false };
        l.Size = l.GetPreferredSize(Size.Empty);
        return l;
    }

    HelpIcon Help(string text, Color bg)
    {
        var h = new HelpIcon(s) { BackColor = bg, Ink = muted };
        tips.SetToolTip(h, WrapText(text, 60));
        return h;
    }

    void Section(string title, string help)
    {
        var row = new FlowLayoutPanel
        {
            AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, BackColor = page,
            Margin = new Padding(S(14), flow.Controls.Count == 0 ? S(8) : S(18), 0, S(6)) // alineado con el texto de las listas
        };
        row.Controls.Add(new SmoothLabel { Text = title, Font = sectionFont, ForeColor = muted, BackColor = page, AutoSize = true, Margin = new Padding(0) });
        if (help != null)
        {
            var h = Help(help, page);
            h.Margin = new Padding(S(6), S(3), 0, 0);
            row.Controls.Add(h);
        }
        flow.Controls.Add(row);
    }

    Card NewCard()
    {
        var c = new Card(s, contentW, page, cardFill, cardBorder) { Rule = new Theme(light).Rule };
        flow.Controls.Add(c);
        return c;
    }

    readonly InfoPopup choices = new InfoPopup();

    // El menú de opciones puede salirse del panel: un clic ahí no es un clic afuera.
    public bool MenuContains(Point screen) { return choices.IsOpen && choices.Contains(screen); }

    // Botón con la opción elegida: abre un menú como los de los paneles. options es { valor, texto } por fila.
    Control Select(string[,] options, string key, string def)
    {
        Func<string> current = () =>
        {
            for (int i = 0; i < options.GetLength(0); i++) if (options[i, 0] == Config.Get(key, def)) return options[i, 1];
            return options[0, 1];
        };
        var b = new ChoiceButton(s, bodyFont, iconFont) { BackColor = cardFill, ForeColor = accent, Text = current() };
        b.Click += (o, e) =>
        {
            if (choices.IsOpen) { choices.CloseNow(); return; }
            choices.S = s;
            choices.Light = light;
            choices.Source = k => Enumerable.Range(0, options.GetLength(0)).Select(i =>
            {
                var row = PanelLine.Row(options[i, 1], "").OnClick(new PanelAction { Id = "opt" + i, Run = () => { choices.CloseNow(); Config.Set(key, options[i, 0]); b.Text = current(); } });
                row.Check = options[i, 0] == Config.Get(key, def);
                return row;
            }).ToList();
            var at = b.RectangleToScreen(b.ClientRectangle);
            choices.OpenFor("opt-menu", new Rectangle(at.Right - S(220), at.Top, S(220), at.Height), Native.ABE_TOP);
            int away = 0;
            var watch = new WinTimer { Interval = 30 };
            watch.Tick += (x, y) =>
            {
                // Se cierra con un clic fuera o al alejar el mouse un momento, como los demás menús.
                var p = Cursor.Position;
                var near = Rectangle.Union(choices.Bounds, at);
                near.Inflate(S(24), S(24));
                if (near.Contains(p)) away = 0; else if (away == 0) away = Environment.TickCount;
                bool outside = Native.KeyDown(1) && !choices.Contains(p) && !at.Contains(p);
                if (IsDisposed || outside || (away != 0 && Environment.TickCount - away > 300)) choices.CloseNow();
                if (!choices.IsOpen) { watch.Dispose(); return; }
                choices.Tick();
            };
            watch.Start();
        };
        return b;
    }

    ToggleSwitch MakeToggle(bool value)
    {
        var t = new ToggleSwitch(s)
        {
            Accent = accent, Track = cardFill, TrackBorder = muted, Thumb = muted,
            OnThumb = light ? Color.White : Color.Black, BackColor = cardFill
        };
        t.Checked = value;
        return t;
    }

    ToggleSwitch ToggleRow(Card card, string title, string help, string key)
    {
        var t = MakeToggle(Config.Flag(key));
        t.CheckedChanged += (o, e) => { Config.Set(key, t.Checked ? "1" : "0"); onChanged(); };
        if (card.HasRows) card.Separator();
        Row(card, title, help, t);
        return t;
    }

    // Un ajuste que solo tiene sentido con otro encendido: va debajo de ese, con sangría, y desaparece al apagarlo.
    void NestedToggle(Card card, ToggleSwitch parent, string title, string help, string key)
    {
        int without = card.Y, count = card.Controls.Count;
        card.Indent = S(20);
        ToggleRow(card, title, help, key);
        card.Indent = 0;
        int with = card.Y;
        var mine = card.Controls.Cast<Control>().Skip(count).ToList();
        Action update = () =>
        {
            foreach (var c in mine) c.Visible = parent.Checked;
            card.Y = parent.Checked ? with : without;
            card.Finish();
        };
        parent.CheckedChanged += (o, e) => update();
        update();
    }

    // Fila de una línea: título (con su "?") a la izquierda y el control a la derecha.
    void Row(Card card, string title, string help, Control right)
    {
        int h = RowH;
        var l = MakeLabel(title, bodyFont, fg, card.Fill);
        l.Location = new Point(card.Pad + card.Indent, card.Y + (h - l.Height) / 2);
        card.Controls.Add(l);
        if (help != null)
        {
            var hi = Help(help, card.Fill);
            hi.Location = new Point(l.Right + S(4), card.Y + (h - hi.Height) / 2);
            card.Controls.Add(hi);
            lastHelp = hi;
        }
        lastRight = right;
        right.Location = new Point(card.Width - card.Pad - right.Width, card.Y + (h - right.Height) / 2);
        card.Controls.Add(right);
        card.Y += h;
    }

    // Fila con título arriba y caja de texto a todo lo ancho.
    FieldBox FieldRow(Card card, string title, string help, string value, bool secret, Control extra)
    {
        var l = MakeLabel(title, bodyFont, fg, card.Fill);
        l.Location = new Point(card.Pad, card.Y + S(14));
        card.Controls.Add(l);
        if (help != null)
        {
            var hi = Help(help, card.Fill);
            hi.Location = new Point(l.Right + S(4), l.Top + (l.Height - hi.Height) / 2);
            card.Controls.Add(hi);
            lastHelp = hi;
        }
        lastRight = extra;
        if (extra != null)
        {
            extra.Location = new Point(card.Width - card.Pad - extra.Width, l.Top + (l.Height - extra.Height) / 2);
            card.Controls.Add(extra);
        }
        var f = new FieldBox(s, card.Inner, fieldFill, fg, fieldLine, accent, secret, bodyFont) { BackColor = card.Fill };
        f.Box.Text = value;
        f.Box.GotFocus += (o, e) => Reveal(f);
        f.Location = new Point(card.Pad, l.Bottom + S(6));
        card.Controls.Add(f);
        card.Y = f.Bottom + S(14);
        return f;
    }

    Control lastHelp, lastRight; // el "?" y el control de la derecha de la última fila armada

    // El estado de una conexión, en la misma línea que el título: después del "?" y hasta el control de la derecha.
    Label InlineStatus(Card card)
    {
        var l = new SmoothLabel { AutoSize = false, Height = S(20), BackColor = card.Fill, ForeColor = muted, Font = smallFont, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
        l.Location = new Point(lastHelp.Right + S(10), lastHelp.Top + (lastHelp.Height - l.Height) / 2);
        l.Width = Math.Max(S(20), (lastRight != null ? lastRight.Left - S(10) : card.Width - card.Pad) - l.Left);
        card.Controls.Add(l);
        return l;
    }

    Label Link(string text, string url, Color bg)
    {
        var l = MakeLabel(text, smallFont, accent, bg);
        l.Cursor = Cursors.Hand;
        l.Click += (o, e) => Native.Open(url);
        return l;
    }

    Label IconButton(string glyph, string tip, Color bg)
    {
        var b = new SmoothLabel
        {
            Text = glyph, Font = iconFont, ForeColor = muted, BackColor = bg, Size = new Size(S(28), S(28)),
            TextAlign = ContentAlignment.MiddleCenter, Cursor = Cursors.Hand
        };
        b.MouseEnter += (o, e) => { b.BackColor = fieldLine; b.ForeColor = fg; };
        b.MouseLeave += (o, e) => { b.BackColor = bg; b.ForeColor = muted; };
        tips.SetToolTip(b, tip);
        return b;
    }

    void SetStatus(Label l, string text, Color color)
    {
        l.Text = text;
        l.ForeColor = color;
    }

    // Corre la comprobación en segundo plano; solo se muestra el resultado de la última que se pidió.
    void Background(Func<string> work, Action<bool, string> done)
    {
        ThreadPool.QueueUserWorkItem(_ =>
        {
            string result;
            bool ok = true;
            try { result = work(); }
            catch (Exception ex) { ok = false; result = ex.Message; }
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke((Action)(() => { if (!IsDisposed) done(ok, result); })); } catch { }
        });
    }

    void ApplyCalendar(bool test)
    {
        if (calUrl == null) return;
        string url = Calendar.Normalize(calUrl.Box.Text);
        if (url != "" && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            SetStatus(calStatus, "La dirección debe empezar con https://", bad);
            return;
        }
        Config.SetSecret("CalendarIcsUrl", url);
        onChanged();
        if (test) TestCalendar();
    }

    // Comprueba la fuente que va a usar el widget: la cuenta de Google si hay sesión, si no la dirección iCal.
    void TestCalendar()
    {
        bool google = Google.SignedIn && Google.HasClient;
        string url = calUrl == null ? "" : Calendar.Normalize(calUrl.Box.Text);
        if (!google && url == "") { calVersion++; SetStatus(calStatus, "", muted); return; }
        int v = ++calVersion;
        SetStatus(calStatus, "Comprobando…", muted);
        Background(() =>
        {
            if (google) Google.Fetch(DateTime.Today, DateTime.Today.AddDays(1));
            else
            {
                try { Calendar.Fetch(url, DateTime.Today, DateTime.Today.AddDays(1), true); }
                catch (WebException) { throw new Exception("No se pudo leer el calendario. Revisa la dirección."); }
            }
            return "Conectado";
        }, (ok, text) =>
        {
            if (v != calVersion) return;
            FillGoogleActions();
            SetStatus(calStatus, ok ? "● " + text : google && Google.Expired ? "La sesión venció" : text, ok ? good : bad);
        });
    }

    Card versionCard;

    // Al cambiar el texto o el botón, vuelve a pegarlo al borde derecho de la tarjeta, centrado en su fila.
    void AlignVersion(FlowLayoutPanel panel)
    {
        if (versionCard == null) return;
        var size = panel.PreferredSize;
        int center = panel.Top + panel.Height / 2;
        panel.Size = size;
        panel.Location = new Point(versionCard.Width - versionCard.Pad - size.Width, center - size.Height / 2);
    }

    void FillVersion(FlowLayoutPanel panel)
    {
        foreach (Control c in panel.Controls.Cast<Control>().ToList()) c.Dispose();
        if (Updater.Available)
        {
            var button = AccentButton("Actualizar a " + Updater.Latest);
            button.Click += (o, e) =>
            {
                button.Enabled = false;
                Background(() => { Updater.Install(); return ""; }, (ok, text) => { if (!ok) { button.Enabled = true; Say("No se pudo descargar la actualización.\n\n" + text); } });
            };
            panel.Controls.Add(button);
        }
        else
        {
            var check = Link("Buscar actualizaciones", () => { });
            check.Click += (o, e) =>
            {
                check.Text = "Buscando…";
                AlignVersion(panel);
                Background(() => { Updater.Check(); return ""; }, (ok, text) =>
                {
                    if (!ok) check.Text = "No se pudo revisar";
                    else if (Updater.Available) FillVersion(panel);
                    else check.Text = "Estás al día";
                    AlignVersion(panel);
                });
            };
            panel.Controls.Add(check);
        }
        AlignVersion(panel);
    }

    void ExportSettings()
    {
        using (var dlg = new SaveFileDialog { Filter = "Ajustes de TaskBar Monitor (*.json)|*.json", FileName = "taskbar-monitor-ajustes.json" })
        {
            if (ShowModal(() => dlg.ShowDialog(this)) != DialogResult.OK) return;
            try { Config.Export(dlg.FileName); }
            catch (Exception ex) { Say("No se pudo exportar.\n\n" + ex.Message); }
        }
    }

    void ImportSettings()
    {
        using (var dlg = new OpenFileDialog { Filter = "Ajustes de TaskBar Monitor (*.json)|*.json" })
        {
            if (ShowModal(() => dlg.ShowDialog(this)) != DialogResult.OK) return;
            try
            {
                Config.Import(dlg.FileName);
                onChanged();
                onReload();
            }
            catch (Exception ex) { Say("No se pudo importar.\n\n" + ex.Message); }
        }
    }

    // Con la cuenta de Google conectada no hace falta la dirección iCal: la tarjeta se arma según eso.
    void BuildCalendar()
    {
        bool google = Google.SignedIn && Google.HasClient;
        calendarWithGoogle = google;
        googleCard.SuspendLayout();
        googleCard.Reset();
        googleRowY = googleCard.Y;
        googleActions = new FlowLayoutPanel
        {
            AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, BackColor = cardFill, Margin = new Padding(0)
        };
        Row(googleCard, "Cuenta de Google", Google.HasClient
            ? "Inicia sesión para ver tus eventos, responder invitaciones y ver los nombres de los participantes. En la pantalla de Google puedes desmarcar lo que no quieras permitir. La sesión se guarda cifrada en este equipo."
            : "Esta copia no trae el cliente de Google: coloca google-oauth.json junto al .exe. Mientras tanto puedes usar la dirección iCal.",
            googleActions);
        calUrl = null;
        if (!google)
        {
            googleCard.Separator();
            calUrl = FieldRow(googleCard, "O dirección secreta iCal",
                "Alternativa sin iniciar sesión. En Google Calendar: Configuración → tu calendario → Integrar el calendario. " +
                "Se guarda cifrada en este equipo.", Config.GetSecret("CalendarIcsUrl"), true, null);
            calUrl.Box.TextChanged += (o, e) => Restart(calDelay);
        }
        calStatus = InlineStatus(googleCard);
        var notify = ToggleRow(googleCard, "Notificaciones de reuniones", "Un aviso sobre la barra a la hora de cada recordatorio del evento y cuando la reunión empieza, con el botón para unirte.", "ShowReminders");
        NestedToggle(googleCard, notify, "Silenciar a pantalla completa", "Mientras haya una app a pantalla completa (por ejemplo, una presentación) no sale ningún aviso. Si sales de ella antes de 5 minutos, el aviso aparece.", "QuietFullscreen");
        googleCard.Finish();
        googleCard.ResumeLayout();
        FillGoogleActions();
    }

    void UpdateGoogleRow()
    {
        if (googleCard == null) return;
        if (calendarWithGoogle != (Google.SignedIn && Google.HasClient)) { BuildCalendar(); TestCalendar(); return; }
        FillGoogleActions();
    }

    void FillGoogleActions()
    {
        googleActions.SuspendLayout();
        foreach (Control c in googleActions.Controls.Cast<Control>().ToList()) c.Dispose();
        if (!Google.HasClient)
        {
            var l = MutedLabel("No configurado");
            l.Margin = new Padding(0);
            googleActions.Controls.Add(l);
        }
        else if (Google.SignedIn && Google.Expired)
        {
            // La sesión venció: en vez de cerrarla, el botón la restablece.
            var again = AccentButton("Volver a iniciar sesión");
            again.Click += (o, e) => SignInGoogle(again);
            googleActions.Controls.Add(again);
        }
        else if (Google.SignedIn)
        {
            googleActions.Controls.Add(MutedLabel(Config.Get("GoogleEmail", "Sesión iniciada")));
            googleActions.Controls.Add(Link("Cerrar sesión", () =>
            {
                Google.SignOut();
                onChanged();
                UpdateGoogleRow();
                TestCalendar();
            }));
        }
        else
        {
            var button = AccentButton("Iniciar sesión");
            button.Click += (o, e) => SignInGoogle(button);
            googleActions.Controls.Add(button);
        }
        googleActions.ResumeLayout();
        var size = googleActions.PreferredSize;
        googleActions.Size = size;
        googleActions.Location = new Point(googleCard.Width - googleCard.Pad - size.Width, googleRowY + (RowH - size.Height) / 2);
        if (calUrl == null && calStatus != null) calStatus.Width = Math.Max(S(20), googleActions.Left - S(10) - calStatus.Left);
    }

    void SignInGoogle(Control button)
    {
        button.Enabled = false;
        hold++; // el navegador pasa al frente: el panel espera a que termine
        calVersion++;
        SetStatus(calStatus, "Continúa en el navegador…", muted);
        Background(Google.SignIn, (ok, text) =>
        {
            waitingFocus = true; // hasta que la persona vuelva a esta ventana, el panel sigue abierto
            if (!ok) { button.Enabled = true; SetStatus(calStatus, text, bad); return; }
            onChanged();
            UpdateGoogleRow();
            TestCalendar();
        });
    }

    Label MutedLabel(string text)
    {
        var l = MakeLabel(text, bodyFont, muted, cardFill);
        l.AutoEllipsis = true;
        l.Width = Math.Min(l.Width, S(210)); // un correo largo no tapa el título de la fila
        l.Margin = new Padding(0, 0, S(12), 0);
        return l;
    }

    Label Link(string text, Action click)
    {
        var l = MakeLabel(text, bodyFont, accent, cardFill);
        l.Margin = new Padding(0);
        l.Cursor = Cursors.Hand;
        l.Click += (o, e) => click();
        return l;
    }

    FluentButton AccentButton(string text)
    {
        return new FluentButton(s, text, bodyFont)
        {
            Accent = accent, Fore = accent.GetBrightness() > 0.6f ? Color.Black : Color.White,
            BackColor = cardFill, Margin = new Padding(0)
        };
    }

    void ApplyJira(bool test)
    {
        string site = Jira.Normalize(jiraSite.Box.Text), email = jiraEmail.Box.Text.Trim(), token = jiraToken.Box.Text.Trim();
        Config.Set("JiraSite", site);
        Config.Set("JiraEmail", email);
        Config.SetSecret("JiraToken", token);
        onChanged();
        if (site == "" || email == "" || token == "")
        {
            jiraVersion++;
            SetStatus(jiraStatus, site + email + token == "" ? "" : "Falta completar sitio, correo o token", muted);
            return;
        }
        if (test) TestJira(site, email, token);
    }

    void TestJira(string site, string email, string token)
    {
        int v = ++jiraVersion;
        SetStatus(jiraStatus, "Comprobando…", muted);
        Background(() =>
        {
            string name;
            try { name = Jira.Myself(site, email, token); }
            catch (Exception ex) { throw new Exception(Jira.Describe(ex)); }
            var info = Jira.Load(site, email, token);
            if (info.Error != "") throw new Exception(info.Error);
            return "Conectado";
        }, (ok, text) => { if (v == jiraVersion) SetStatus(jiraStatus, (ok ? "● " : "") + text, ok ? good : bad); });
    }

    void SaveRepos(List<string> repos)
    {
        GitRepos.Save(repos);
        onChanged();
        BuildRepos();
    }

    // Un repositorio por fila, con su carpeta y cuántos worktrees tiene.
    void BuildRepos()
    {
        reposCard.SuspendLayout();
        reposCard.Reset();
        foreach (var folder in GitRepos.All())
        {
            var path = folder;
            int h = S(56);
            if (reposCard.HasRows) reposCard.Separator();
            var remove = IconButton(Icons.Cancel, "Dejar de seguir este repositorio", cardFill);
            remove.Click += (o, e) => SaveRepos(GitRepos.All().Where(x => !string.Equals(x, path, StringComparison.OrdinalIgnoreCase)).ToList());
            remove.Location = new Point(reposCard.Width - reposCard.Pad - remove.Width + S(6), reposCard.Y + (h - remove.Height) / 2);
            int n = Directory.Exists(path) ? GitRepos.WorktreesOf(path).Count : -1;
            var count = MakeLabel(n < 0 ? "No se encuentra" : n == 0 ? "Sin worktrees" : n == 1 ? "1 worktree" : n + " worktrees", smallFont, n < 0 ? bad : muted, cardFill);
            count.Location = new Point(remove.Left - S(6) - count.Width, reposCard.Y + (h - count.Height) / 2);
            int room = count.Left - S(12) - reposCard.Pad;
            var name = MakeLabel(Path.GetFileName(path), bodyFont, fg, cardFill);
            var where = MakeLabel(path, smallFont, muted, cardFill);
            foreach (var l in new[] { name, where }) { l.AutoEllipsis = true; l.Width = Math.Min(l.Width, room); }
            int top = reposCard.Y + (h - name.Height - where.Height) / 2;
            name.Location = new Point(reposCard.Pad, top);
            where.Location = new Point(reposCard.Pad, top + name.Height);
            reposCard.Controls.AddRange(new Control[] { name, where, count, remove });
            reposCard.Y += h;
        }
        if (reposCard.HasRows) reposCard.Separator();
        var add = MakeLabel("+  Agregar repositorio", bodyFont, accent, cardFill);
        add.Cursor = Cursors.Hand;
        add.Location = new Point(reposCard.Pad, reposCard.Y + (RowH - add.Height) / 2);
        add.Click += (o, e) =>
        {
            string folder = ShowModal(() => FolderPicker.PickRepo(Handle));
            if (folder == null) return;
            var found = GitRepos.Find(folder);
            if (found.Count == 0) { Say("En esa carpeta no hay ningún repositorio de git."); return; }
            SaveRepos(GitRepos.All().Concat(found).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
        };
        reposCard.Controls.Add(add);
        reposCard.Y += RowH;
        reposCard.Separator();
        Row(reposCard, "Al hacer clic en un worktree, abrir", GitHubDesktop.Installed
            ? "GitHub Desktop abre ese worktree y lo deja seleccionado."
            : "GitHub Desktop no está instalado en este equipo: se abre la carpeta.",
            Select(GitHubDesktop.ClickOptions, "RepoClick", "desktop"));
        reposCard.Finish();
        reposCard.ResumeLayout();
    }
}

// Cápsula con la opción elegida y una flecha.
class ChoiceButton : Control
{
    readonly float s;
    readonly Font iconFont;

    public ChoiceButton(float s, Font font, Font iconFont)
    {
        this.s = s;
        this.iconFont = iconFont;
        Font = font;
        Cursor = Cursors.Hand;
        Size = new Size(1, (int)(32 * s));
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
    }

    // Mide lo que mide su texto; al cambiar la opción, el borde derecho queda donde estaba.
    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        using (var probe = new Bitmap(1, 1))
        using (var g = Graphics.FromImage(probe))
        {
            int right = Right, w = (int)Math.Ceiling(g.MeasureString(Text, Font, PointF.Empty, StringFormat.GenericTypographic).Width + 22 * s);
            SetBounds(right - w, Top, w, Height);
        }
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.TextRenderingHint = Theme.Hint;
        var fmt = new StringFormat(StringFormat.GenericTypographic) { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        var end = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
        using (var b = new SolidBrush(ForeColor))
        {
            g.DrawString(Text, Font, b, new RectangleF(0, 0, Width, Height), fmt);
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit; // los íconos, sin borde de color
            g.DrawString(Icons.Expanded, iconFont, b, new RectangleF(0, s, Width, Height), end);
        }
    }
}

class BufferedFlow : FlowLayoutPanel { public BufferedFlow() { DoubleBuffered = true; } }
