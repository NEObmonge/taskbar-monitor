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

partial class MonitorForm : Form
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string AppName = "TaskBar Monitor";
    static readonly string[] Order = { "neo", "res", "jira", "wt", "update", "meet" }; // el calendario siempre al final

    static readonly Color Warn = Color.FromArgb(239, 159, 39);
    static readonly Color High = Color.FromArgb(226, 75, 74);
    static readonly Color Blue = Color.FromArgb(55, 138, 221);

    readonly WinTimer timer = new WinTimer { Interval = 1000 };
    readonly WinTimer animTimer = new WinTimer { Interval = 16 };
    readonly WinTimer hoverTimer = new WinTimer { Interval = 40 };
    readonly InfoPopup popup = new InfoPopup { Side = true }; // panel lateral, se abre con clic
    readonly HoverTip tip = new HoverTip();                  // el nombre del indicador, al pasar el mouse
    readonly Reminders reminders = new Reminders();         // los avisos de las reuniones
    SettingsForm settings;

    long prevIdle, prevKernel, prevUser;
    float cpu, ram, shownCpu, shownRam;
    int hotSeconds, lastFrameTick, hoverSince;
    bool tipBlocked, escWasDown;
    IntPtr foregroundAtOpen, mouseHook;
    int openedAt;
    Native.HookProc mouseHookProc; // referencia viva: si el recolector la libera, el hook cae
    bool lightTheme, vertical;
    readonly float scale;
    readonly Font textFont, glyphFont;
    readonly Dictionary<string, float> presence = new Dictionary<string, float>(), highlight = new Dictionary<string, float>();
    readonly List<KeyValuePair<string, RectangleF>> layout = new List<KeyValuePair<string, RectangleF>>();
    float separatorAlpha;
    string hovered;
    Rectangle taskbar;
    uint edge = Native.ABE_BOTTOM;
    string notice, noticeKey;
    int noticeUntil;

    // Lo actualiza el hilo de fondo; la interfaz solo lee estas instantáneas.
    readonly CalendarStore calendar = new CalendarStore();
    string calendarSource; // de qué cuenta o dirección es lo que hay cargado
    volatile List<RepoInfo> repos = new List<RepoInfo>();
    volatile JiraInfo jira = new JiraInfo();
    volatile bool refreshCalendar, refreshJira, refreshRepos, calendarConfigured, loadingJira, loadingCalendar;
    readonly HashSet<string> removingWorktrees = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    volatile string calendarError = "";
    readonly InfoPopup menu = new InfoPopup();    // menú desplegable de una tarjeta, o de clic derecho
    readonly InfoPopup submenu = new InfoPopup(); // el que se abre al pasar por una opción del menú
    volatile string popupKey;                  // la tarjeta abierta, para el hilo de trabajo
    bool docked;                              // el panel fijado tiene su espacio reservado
    string reopenKey;                          // panel fijado que se escondió por una app a pantalla completa
    int lastBarTick;
    float timeCpu;
    volatile float utility = -1;
    PerformanceCounter utilityCounter;
    bool utilityFailed;
    CalendarView calendarView;
    int calDay; // días desde hoy que muestra la tarjeta del calendario; vuelve a hoy al cerrarla
    string lastCalendarDetail;

    // sample: solo arma los paneles, sin datos propios ni nada andando (para las capturas de tools\screenshots.cs).
    public MonitorForm(bool sample = false)
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        scale = DeviceDpi / 96f;
        // Las mismas que usa el taskbar de Windows 11: texto Segoe UI Variable a 12 px y glifos Segoe Fluent Icons.
        textFont = InfoPopup.PickFont(new[] { "Segoe UI Variable Text", "Segoe UI" }, 12f * scale);
        glyphFont = InfoPopup.PickFont(new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" }, 16f * scale);
        foreach (var k in Order) { presence[k] = k == "res" ? 1 : 0; highlight[k] = 0; }
        popup.S = scale;
        popup.Source = Panel;
        reminders.S = scale;
        reminders.Join = m => BrowserTabs.Open(m.Link, BrowserTabs.HintFor(m.Link));
        menu.Source = k => k == "jira-menu" ? JiraMenu() : k == "ctx-menu" ? MenuLines(ctxActions) : k.StartsWith("repo-menu:") ? RepoMenu(k.Substring(10)) : null;
        popup.ContextRequested = OpenContextMenu;
        popup.MenuRequested = ToggleButtonMenu;
        popup.ItemsReordered = TicketsReordered;
        popup.SectionsReordered = SectionsReordered;
        popup.Settled = PlaceSettings;
        popup.Above = menu;
        menu.Above = submenu;
        if (sample) return;
        if (Installer.Installed) { RegisterStartup(); Safe(Installer.Register); } // aparece en Inicio y en Aplicaciones instaladas
        Safe(ClaudeHooks.Cleanup); // quita los hooks de Claude Code que dejaron versiones anteriores
        Safe(RemoveOldData);
        Safe(PanelDock.Recover);
        Application.ApplicationExit += (s, e) => PanelDock.Release();

        Native.GetSystemTimes(out prevIdle, out prevKernel, out prevUser);

        timer.Tick += (s, e) => Prof.Time("ui: Tick cada 1 s", Tick);
        animTimer.Tick += (s, e) => Prof.Time("ui: Frame (animación 16 ms)", Frame);
        hoverTimer.Tick += (s, e) => Prof.Time("ui: TrackMouse cada 40 ms", TrackMouse);
        timer.Start();
        hoverTimer.Start();
        new Thread(Worker) { IsBackground = true }.Start();
        // Al volver de suspensión o recuperar la red, Jira y el calendario se actualizan sin esperar su intervalo.
        Microsoft.Win32.SystemEvents.PowerModeChanged += (s, e) =>
        {
            if (e.Mode == Microsoft.Win32.PowerModes.Suspend) Program.Log("Suspensión");
            if (e.Mode == Microsoft.Win32.PowerModes.Resume) { Program.Log("Volvió de suspensión"); refreshJira = refreshCalendar = true; }
        };
        System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged += (s, e) =>
        {
            Program.Log(e.IsAvailable ? "Red disponible" : "Sin red");
            if (e.IsAvailable) refreshJira = refreshCalendar = true;
        };

        // Pedido de captura de una tarjeta: snapshot.txt con "indicador|archivo.png" y el evento con nombre.
        var snapRequest = new EventWaitHandle(false, EventResetMode.AutoReset, "TaskbarMonitor_Snapshot");
        new Thread(() =>
        {
            while (true)
            {
                snapRequest.WaitOne();
                try
                {
                    var parts = File.ReadAllText(Path.Combine(Paths.Data, "snapshot.txt")).Trim().Split('|');
                    BeginInvoke((Action)(() => Safe(() =>
                    {
                        menu.S = scale; menu.Light = lightTheme;
                        Safe(SampleViewing);
                        bool hov = parts[0].EndsWith("#hover");
                        string sk = hov ? parts[0].Substring(0, parts[0].Length - 6) : parts[0];
                        var target = sk.EndsWith("-menu") || sk.StartsWith("repo-menu:") ? menu : popup;
                        if (sk == "ctx-menu" && jira.Issues.Count > 0) ctxActions = TicketActions(jira.Issues[0], jira.Site);
                        target.snapshotHover = hov;
                        try { target.Snapshot(sk, parts[1]); } finally { target.snapshotHover = false; }
                    })));
                }
                catch { }
            }
        }) { IsBackground = true }.Start();

        var exitRequest = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEvent);
        new Thread(() =>
        {
            exitRequest.WaitOne();
            try { BeginInvoke((Action)Application.Exit); } catch { }
        }) { IsBackground = true }.Start();

        var openRequest = new EventWaitHandle(false, EventResetMode.AutoReset, OpenSettingsEvent);
        new Thread(() =>
        {
            while (true)
            {
                openRequest.WaitOne();
                try { BeginInvoke((Action)OpenSettings); } catch { }
            }
        }) { IsBackground = true }.Start();
    }

    public const string ExitEvent = "TaskbarMonitor_Exit";
    public const string OpenSettingsEvent = "TaskbarMonitor_OpenSettings";

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Tick();
        if (!Config.Exists) BeginInvoke((Action)OpenSettings); // primera vez: que la persona configure lo suyo
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x80 | 0x80000 | 0x08000000; // WS_EX_TOOLWINDOW | WS_EX_LAYERED | WS_EX_NOACTIVATE
            return cp;
        }
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x21) { m.Result = (IntPtr)3; return; } // WM_MOUSEACTIVATE → MA_NOACTIVATE: tocar la barra no le quita el foco a Ajustes
        base.WndProc(ref m);
    }

    // Clic: abre o cierra el panel lateral del indicador, al instante (CPU y RAM abren el Administrador de tareas; el
    // logo de Neo, los ajustes, que solo se abren desde ahí).

    // Arrastrar con el botón izquierdo mueve el widget a lo largo de la barra; la posición se guarda.
    int offset = (int)Config.GetInt("Offset", 0), dragStartX, dragStartOffset;
    bool pressing, dragging;

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        tip.HideTip();
        tipBlocked = true; // no vuelve a aparecer hasta salir del indicador
        if (e.Button != MouseButtons.Left || vertical) return;
        pressing = true;
        dragging = false;
        dragStartX = Cursor.Position.X;
        dragStartOffset = offset;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!pressing) return;
        int dx = Cursor.Position.X - dragStartX;
        if (!dragging && Math.Abs(dx) < SystemInformation.DragSize.Width) return;
        if (!dragging) { dragging = true; if (!Pinned) ClosePanel(); Cursor = Cursors.SizeWE; }
        offset = dragStartOffset + dx;
        Reposition();
        Render();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        pressing = false;
        if (dragging)
        {
            dragging = false;
            Cursor = Cursors.Default;
            Config.Set("Offset", offset.ToString());
            return; // un arrastre no es un clic
        }
        var key = ItemAt(Cursor.Position);
        if (key != null) TogglePanel(key);
    }

    // Como el botón de Widgets: el clic abre el panel del indicador y otro clic en el mismo lo cierra; en otro
    // indicador cambia el contenido sin cerrarlo.
    void TogglePanel(string key)
    {
        tip.HideTip();
        tipBlocked = true;
        if (key == "res") { if (!Pinned) ClosePanel(); Native.Open("taskmgr.exe"); return; } // CPU y RAM no tienen panel: abren el Administrador de tareas
        if (popup.IsOpen && popup.Key == key) { ClosePanel(); return; }
        var anchor = AnchorFor(key);
        if (!anchor.HasValue) return;
        CloseMenu();
        SuspendSearch();
        // Con otro panel abierto, no se cierra ni se vuelve a abrir: solo se desliza el contenido.
        if (popup.IsOpen)
        {
            if (popup.Key == "neo") ParkSettings(true);
            popup.PrepareSwap(Array.IndexOf(Order, key) > Array.IndexOf(Order, popup.Key) ? 1 : -1);
        }
        if (key == "jira") Safe(() => claudeTickets = ClaudeWindow.OpenTickets()); // para que el ícono salga desde el primer cuadro
        if (key == "neo") ShowSettingsImage(); else SetBody(null);
        if (key == "meet" && calendarView != null) calendarView.Opened();
        popup.OpenFor(key, anchor.Value, edge);
        openedAt = Environment.TickCount;
        foregroundAtOpen = Native.GetForegroundWindow();
        Frame();
    }

    void ClosePanel()
    {
        if (!popup.IsOpen && !menu.IsOpen) return;
        CloseMenu();
        SuspendSearch();
        ParkSettings(false);
        popup.CloseNow();
        SetBody(null);
        Frame();
    }

    string ItemName(string key)
    {
        switch (key)
        {
            case "neo": return "Ajustes";
            case "res": return "CPU " + Math.Round(cpu) + " % · RAM " + Math.Round(ram) + " %";
            case "jira": return "Jira";
            case "wt": return "Git";
            case "update": return "Actualización disponible";
            case "meet": return "Calendario";
            default: return "TaskBar Monitor";
        }
    }


    // Carpetas de datos de funciones que ya no existen (sesiones de Claude, historial y reportes de CPU y RAM).
    static void RemoveOldData()
    {
        foreach (var dir in new[] { "claude", "historial", "reportes" })
        {
            string path = Path.Combine(Paths.Data, dir);
            if (Directory.Exists(path)) Directory.Delete(path, true);
        }
    }

    // Se registra en cada arranque para que siempre inicie con Windows, aunque el .exe cambie de carpeta.
    static void RegisterStartup()
    {
        using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            k.DeleteValue("TaskbarMonitor", false); // nombre anterior
            k.SetValue(AppName, "\"" + Application.ExecutablePath + "\"");
        }
    }
}
