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
    #region Ciclo principal
    void Tick()
    {
        if (!popup.IsOpen) calDay = 0;
        popupKey = popup.IsOpen ? popup.Key : null;
        if (menu.IsOpen && popup.Key != menuOwner) CloseMenu();
        long idle, kernel, user;
        Native.GetSystemTimes(out idle, out kernel, out user);
        long total = (kernel - prevKernel) + (user - prevUser); // kernel incluye idle
        if (total > 0) timeCpu = Math.Max(0, Math.Min(100, 100f * (total - (idle - prevIdle)) / total));
        // Como el Administrador de tareas: "% de utilidad del procesador", que cuenta la frecuencia real (turbo o
        // ahorro de energía). Si ese contador no está disponible, se usa el tiempo de CPU.
        float u = utility;
        cpu = u >= 0 ? Math.Min(100, u) : timeCpu;
        prevIdle = idle; prevKernel = kernel; prevUser = user;

        var m = new Native.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(Native.MEMORYSTATUSEX)) };
        if (Native.GlobalMemoryStatusEx(ref m))
        {
            ram = (float)(100.0 * (m.ullTotalPhys - m.ullAvailPhys) / m.ullTotalPhys);
        }
        hotSeconds = cpu >= 90 ? hotSeconds + 1 : 0;

        using (var theme = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
            lightTheme = theme != null && Convert.ToInt32(theme.GetValue("SystemUsesLightTheme", 0)) == 1;
        popup.Light = lightTheme;
        if (SettingsOpen && settings.Visible && settingsLight != lightTheme && !SettingsBusy) { ShowSettingsImage(); PlaceSettings(); } // cambió el tema con Ajustes a la vista
        Prof.Time("ui: ubicación de la barra", () => taskbar = Native.TaskbarRect(out edge));
        vertical = edge == Native.ABE_LEFT || edge == Native.ABE_RIGHT;

        bool here, fullscreen = FullscreenApp(out here);
        if (here && Visible) { reopenKey = Pinned && popup.IsOpen ? popup.Key : null; ClosePanel(); tip.HideTip(); Hide(); }
        else if (!here && !Visible)
        {
            Show();
            if (reopenKey != null) { string k = reopenKey; reopenKey = null; TogglePanel(k); searchFocus = false; } // el panel fijado vuelve
        }
        if (Visible) Native.KeepOnTop(Handle);
        Frame();
        Safe(() => reminders.Check(Config.Flag("ShowReminders") ? calendar.All : new List<Meeting>(), DateTime.Now, fullscreen && Config.Flag("QuietFullscreen"), lightTheme, CalendarIcon(), edge));
    }

    // Un cuadro de animación: acerca los valores mostrados a los reales, redibuja y decide si hace falta otro.
    void Frame()
    {
        if (!IsHandleCreated) return;
        int now = Environment.TickCount;
        float dt = Math.Max(1, Math.Min(100, now - lastFrameTick));
        lastFrameTick = now;

        // Las barras de CPU y RAM llegan a su valor cuando falta menos de 0,25 % (no se nota): con el umbral de 0,002 nunca
        // terminaban antes de la siguiente muestra y la barra se redibujaba 40 veces por segundo sin parar.
        shownCpu = Anim.Approach(shownCpu, cpu, dt, 260, 0.25f);
        shownRam = Anim.Approach(shownRam, ram, dt, 260, 0.25f);
        // Las columnas miden 16 px: un cambio que no mueve ni un cuarto de píxel no se anima.
        if (BarLook(shownCpu) == BarLook(cpu)) shownCpu = cpu;
        if (BarLook(shownRam) == BarLook(ram)) shownRam = ram;
        bool rings = shownCpu != cpu || shownRam != ram;
        bool moving = false;
        var visible = new HashSet<string>(VisibleItems());
        foreach (var k in Order)
        {
            float target = visible.Contains(k) ? 1 : 0;
            presence[k] = Anim.Approach(presence[k], target, dt, 110);
            float hl = (hovered == k || popup.Key == k) ? 1 : 0;
            highlight[k] = Anim.Approach(highlight[k], hl, dt, 70);
            moving |= presence[k] != target || highlight[k] != hl;
        }

        if (Visible)
        {
            // Con el panel abierto la barra solo se redibuja si algo se mueve en ella (o 5 veces por segundo): el panel puede
            // quedar fijado mucho tiempo. Arrastrando, todo el tiempo es para el panel.
            if (!popup.Visible || (!popup.Interacting && (moving || rings || hotSeconds >= 30 || Updater.Installing || now - lastBarTick >= 200)))
            {
                lastBarTick = now;
                Reposition();
                Prof.Time("ui: dibujar barra", Render);
            }
            if (popup.Visible)
            {
                var anchor = AnchorFor(popup.Key);
                if (anchor.HasValue) popup.AnchorRect = anchor.Value;
                Prof.Time("ui: dibujar tarjeta", popup.Tick);
                TickSearch();
                if (menu.Visible) menu.Tick(); // después de la tarjeta, para quedar encima
                if (submenu.Visible) submenu.Tick();
            }
        }
        // Transiciones a 60 fps; el pulso de la CPU alta se ve igual a 10 fps y cuesta 6 veces menos.
        bool smooth = moving || popup.Visible || Updater.Installing;
        bool pulsing = hotSeconds >= 30;
        animTimer.Interval = smooth ? 16 : rings ? 33 : 100; // anillos a 30 fps, pulsos a 10 fps
        animTimer.Enabled = Visible && (smooth || rings || pulsing);
    }

    // Al pasar sobre un indicador, tras la pausa de Windows, aparece su nombre. El panel lateral se cierra como el de
    // Widgets: con un clic fuera de él, con Esc o cuando otra ventana pasa al frente (por ejemplo, al abrir un ticket).
    void TrackMouse()
    {
        reminders.Raise(); // si otra ventana se puso encima
        var p = Cursor.Position;
        int now = Environment.TickCount;
        string key = !dragging && Visible && Bounds.Contains(p) ? ItemAt(p) : null;
        if (key != hovered) { hovered = key; hoverSince = now; tipBlocked = false; tip.HideTip(); Frame(); }
        if (key != null && !tipBlocked && tip.Showing == null && now - hoverSince >= SystemInformation.MouseHoverTime
            && !(popup.IsOpen && popup.Key == key))
        {
            var anchor = AnchorFor(key);
            if (anchor.HasValue) { tip.S = scale; tip.Light = lightTheme; tip.ShowFor(ItemName(key), anchor.Value, edge); }
        }

        bool esc = Native.KeyDown(0x1B);
        if (popup.IsOpen)
        {
            popup.Pinned = Pinned;
            if (popup.Pinned) foregroundAtOpen = Native.GetForegroundWindow(); // fijado: ni Esc ni otra ventana lo cierran
            else if (esc && !escWasDown && !menu.IsOpen && !SearchHolds(Native.GetForegroundWindow()) && !SettingsBusy) ClosePanel(); // con un menú abierto o escribiendo una búsqueda, Esc cierra solo eso
            else
            {
                IntPtr front = Native.GetForegroundWindow();
                // Recién abierto, Windows puede estar devolviendo el foco a la ventana de antes; en Ajustes, escribir en sus cajas
                // también cambia la ventana activa.
                if (now - openedAt < 500 || SettingsHolds(front) || SearchHolds(front)) foregroundAtOpen = front;
                // Sin ventana activa: Windows está a mitad de pasar de una a otra; se decide cuando haya una.
                else if (front != IntPtr.Zero && front != foregroundAtOpen) ClosePanel();
            }
        }
        // Fijado, su franja de la pantalla queda reservada; al cambiar el ancho desde el borde, las otras ventanas acompañan.
        if (!popup.IsOpen || !Pinned || !Config.Flag("DockWhenPinned")) { if (docked) PanelDock.Update(Screen.FromRectangle(taskbar), 0); docked = false; }
        else if (popup.Ready || docked) { docked = true; PanelDock.Update(Screen.FromRectangle(taskbar), popup.Width); }
        if (esc && !escWasDown) CloseMenu();
        escWasDown = esc;
        TrackMenu(p, now);
        WatchClicks(menu.IsOpen || (popup.IsOpen && !popup.Interacting && !popup.Pinned)); // arrastrando, el hook solo frenaría el mouse
    }

    // Mientras el panel está abierto, un hook de mouse de bajo nivel avisa de cada clic: uno fuera del panel, su menú
    // y la barra lo cierra. Sondear los botones cada 40 ms se perdía los clics rápidos.
    void WatchClicks(bool on)
    {
        if (on == (mouseHook != IntPtr.Zero)) return;
        if (!on) { Native.UnhookWindowsHookEx(mouseHook); mouseHook = IntPtr.Zero; return; }
        if (mouseHookProc == null)
            mouseHookProc = (code, wParam, lParam) =>
            {
                int msg = (int)wParam;
                if (code >= 0 && (msg == 0x201 || msg == 0x204 || msg == 0x207)) // botón izquierdo, derecho o central
                {
                    var at = new Point(Marshal.ReadInt32(lParam), Marshal.ReadInt32(lParam, 4));
                    BeginInvoke((Action)(() =>
                    {
                        bool inMenus = menu.Contains(at) || submenu.Contains(at);
                        // Un clic fuera del menú lo cierra, y si cae en el panel no hace nada más (como en Windows). El botón que
                        // lo abrió queda aparte: ese clic ya lo cierra.
                        if (menu.IsOpen && !inMenus && !menuButton.Contains(at))
                        {
                            CloseMenu();
                            popup.IgnoreClick = msg == 0x201 && popup.Contains(at) && !(searching && search.Visible && search.Bounds.Contains(at));
                        }
                        if (popup.IsOpen && !Pinned && !SettingsBusy && !popup.Contains(at) && !inMenus && !(SettingsOpen && settings.MenuContains(at)) && !(Visible && Bounds.Contains(at))) ClosePanel();
                    }));
                }
                return Native.CallNextHookEx(mouseHook, code, wParam, lParam);
            };
        mouseHook = Native.SetWindowsHookEx(14, mouseHookProc, Native.GetModuleHandle(null), 0); // WH_MOUSE_LL
    }

    // Lo que se espera para repetir algo que falla: 30 s, 1 min, 2 min y, de ahí en más, 5 min.
    static int RetrySeconds(int fails) { return Math.Min(300, 30 << Math.Min(4, Math.Max(0, fails - 1))); }
    const string GoogleExpired = "La sesión de Google venció";

    void Worker()
    {
        string lastOpened = null;
        bool autoUpdate = false;
        DateTime jiraAt = DateTime.MinValue, calendarAt = DateTime.MinValue, jiraNext = DateTime.MinValue, calendarNext = DateTime.MinValue, updateAt = DateTime.UtcNow.AddMinutes(1);
        int jiraFails = 0, calendarFails = 0;
        for (int t = 0; ; t++)
        {
            // Al abrir una tarjeta se actualiza lo suyo (la tarjeta se muestra al instante con lo que hay): los repos
            // siempre (si no cambiaron casi no cuesta), Jira si tiene más de 90 s y el calendario si tiene más de 5 min.
            string opened = popupKey;
            bool reposOnOpen = false;
            if (opened != lastOpened)
            {
                lastOpened = opened;
                if (opened == "wt") reposOnOpen = true;
                if (opened == "jira" && (DateTime.UtcNow - jiraAt).TotalSeconds > 90) refreshJira = true;
                if (opened == "meet" && (DateTime.UtcNow - calendarAt).TotalMinutes > 5) refreshCalendar = true;
            }
            // Al abrir su panel se leen siempre. Si no, cada 15 s se mira si algo cambió (sin abrir git) y cada 2 minutos se leen
            // todos: un archivo editado sin agregar no se nota de otra forma. Con el panel a la vista, cada 15 s.
            if (reposOnOpen || refreshRepos || t % 15 == 0)
            {
                bool asked = refreshRepos;
                refreshRepos = false;
                Safe(() => Prof.Time("repos: git status de cada repo", () => repos = LoadRepos(asked || opened == "wt", !asked)));
                popup.Touch();
            }
            Safe(() => Prof.Time("cpu: contador de utilidad", SampleUtility));
            string shown = popupKey;
            if (shown == "jira") Safe(() => Prof.Time("negrita: ventanas abiertas", SampleViewing));
            var now = DateTime.UtcNow;
            // Al minuto de abrir y cada 6 horas; si falla (por ejemplo, sin red al encender la PC), a los 10 minutos.
            if (now >= updateAt)
            {
                updateAt = now.AddMinutes(10);
                Safe(() => { Updater.Check(); updateAt = now.AddHours(6); autoUpdate = true; });
            }
            // Actualización automática (Ajustes → General): un intento por revisión, cuando no hay ningún panel abierto.
            if (autoUpdate && Updater.Available && !Updater.Installing && popupKey == null && Config.Get("AutoUpdate", "0") == "1") { autoUpdate = false; Safe(Updater.Install); }
            if (now >= jiraNext || refreshJira)
            {
                refreshJira = false;
                string before = jira.Error;
                loadingJira = true;
                popup.Touch();
                Safe(() => Prof.Time("jira: consulta", RefreshJira));
                var loaded = jira;
                new Thread(() => Safe(() => PrefetchTransitions(loaded))) { IsBackground = true }.Start(); // para el menú "Cambiar estado"
                loadingJira = false;
                jiraAt = DateTime.UtcNow;
                jiraFails = loaded.Error == "" ? 0 : jiraFails + 1;
                // Con el correo o el token rechazados no se insiste: se espera a que cambien en Ajustes.
                jiraNext = jiraAt.AddSeconds(loaded.Error == "" ? 300 : loaded.Denied ? 3600 : Math.Max(loaded.RetryAfter, RetrySeconds(jiraFails)));
                if (loaded.Error != before) Program.Log(loaded.Error != "" ? "Jira: " + loaded.Error : "Jira: conectado (" + loaded.Issues.Count + " tickets)");
            }
            if (now >= calendarNext || refreshCalendar)
            {
                refreshCalendar = false;
                string before = calendarError;
                loadingCalendar = true;
                popup.Touch();
                Safe(() => Prof.Time("calendario: consulta", LoadCalendar));
                loadingCalendar = false;
                calendarAt = DateTime.UtcNow;
                calendarFails = calendarError == "" ? 0 : calendarFails + 1;
                calendarNext = calendarAt.AddSeconds(calendarError == "" ? 600 : calendarError == GoogleExpired ? 3600 : RetrySeconds(calendarFails));
                if (calendarError != before) Program.Log(calendarError != "" ? "Calendario: " + calendarError : "Calendario: conectado (" + calendar.All.Count + " eventos)");
            }
            Thread.Sleep(1000);
        }
    }

    // Un error que se repite en cada vuelta se registra una sola vez, hasta que cambie.
    static string lastSafeError;
    static void Safe(Action a)
    {
        try { a(); }
        catch (Exception ex)
        {
            string text = ex.GetType().Name + ": " + ex.Message;
            if (text != lastSafeError) { lastSafeError = text; Program.LogError(ex); }
        }
    }
    #endregion

}
