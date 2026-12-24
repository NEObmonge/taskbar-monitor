using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

// Panel fijado: reserva su franja de la pantalla como lo hace la barra de tareas (una "appbar"). Windows achica solo las
// ventanas maximizadas, también las que están minimizadas, y las devuelve al soltar la franja. Las que no están
// maximizadas y quedarían tapadas se corren o se achican aquí, y se recuerda dónde estaban.
static class PanelDock
{
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; public Rectangle Box { get { return Rectangle.FromLTRB(L, T, R, B); } } }
    [StructLayout(LayoutKind.Sequential)] struct APPBARDATA { public int cbSize; public IntPtr hWnd; public uint uCallbackMessage, uEdge; public RECT rc; public IntPtr lParam; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
    [StructLayout(LayoutKind.Sequential)] struct WINDOWPLACEMENT { public int length, flags, showCmd; public int MinX, MinY, MaxX, MaxY; public RECT rcNormal; }
    delegate bool EnumProc(IntPtr hwnd, IntPtr param);
    [DllImport("shell32.dll")] static extern IntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromRect(ref RECT rc, uint flags);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc proc, IntPtr param);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT rc);
    [DllImport("user32.dll")] static extern bool GetWindowPlacement(IntPtr hwnd, ref WINDOWPLACEMENT placement);
    [DllImport("user32.dll")] static extern bool SetWindowPlacement(IntPtr hwnd, ref WINDOWPLACEMENT placement);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string name);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT value, int size);

    const uint ABM_NEW = 0, ABM_REMOVE = 1, ABM_QUERYPOS = 2, ABM_SETPOS = 3, ABE_LEFT = 0;

    // La ventana que Windows asocia con la franja.
    class Host : NativeWindow
    {
        readonly uint restarted = RegisterWindowMessage("TaskbarCreated");
        public Host() { CreateHandle(new CreateParams { Style = unchecked((int)0x80000000), ExStyle = 0x80, X = -32000, Y = -32000, Width = 1, Height = 1 }); }
        protected override void WndProc(ref Message m)
        {
            if (restarted != 0 && m.Msg == (int)restarted) { registered = false; doneWidth = 0; wake.Set(); } // el Explorador se reinició: hay que pedir la franja otra vez
            base.WndProc(ref m);
        }
    }

    // Una ventana que se movió: dónde estaba y por dónde se la fue dejando (en coordenadas de pantalla). Las ventanas se
    // mueven a su ritmo: mientras se cambia el ancho pueden ir unos pasos atrás, y eso no es que la persona las movió.
    class Moved
    {
        public IntPtr Hwnd; public Rectangle Before;
        public readonly List<Rectangle> Steps = new List<Rectangle>();
        public Rectangle After { get { return Steps[Steps.Count - 1]; } }
        // Al cambiar el espacio, Windows corre a veces una ventana unos píxeles por su cuenta: mismo tamaño y altura.
        public bool Ours(Rectangle now) { return Near(now, Before) || Steps.Any(s => Near(now, s) || (Math.Abs(now.Left - s.Left) <= 60 && Near(new Rectangle(s.Left, now.Top, now.Width, now.Height), s))); }
        public Moved To(Rectangle r) { if (Steps.Count > 60) Steps.RemoveAt(0); Steps.Add(r); return this; }
    }

    static Host host;
    static Thread worker;
    static readonly AutoResetEvent wake = new AutoResetEvent(false);
    static readonly Dictionary<IntPtr, Moved> moved = new Dictionary<IntPtr, Moved>();
    static readonly object gate = new object();
    static volatile bool registered;
    static volatile int wantWidth, doneWidth;
    static Rectangle area, screenBox;
    static bool hasArea;

    static string SavedFile { get { return Path.Combine(Paths.Data, "ventanas.txt"); } }

    // El área útil de la pantalla sin contar la franja propia: ahí va el panel.
    public static Rectangle AreaOf(Screen screen)
    {
        lock (gate) if (hasArea && screenBox == screen.Bounds) return area;
        return Work(screen.Bounds);
    }

    static Rectangle Work(Rectangle bounds)
    {
        var rc = new RECT { L = bounds.Left, T = bounds.Top, R = bounds.Right, B = bounds.Bottom };
        var info = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
        return GetMonitorInfo(MonitorFromRect(ref rc, 2), ref info) ? info.rcWork.Box : bounds;
    }

    // Se llama seguido desde la interfaz: ancho 0 suelta la franja. El trabajo va en otro hilo, siempre con el último
    // ancho pedido, así cambiar el ancho del panel no espera a las demás ventanas.
    public static void Update(Screen screen, int width)
    {
        lock (gate) if (hasArea && screenBox != screen.Bounds) width = 0; // cambió la pantalla: se suelta y se vuelve a pedir
        if (width == wantWidth && (width == doneWidth || worker != null)) return;
        if (width > 0)
            lock (gate)
                if (!hasArea) { screenBox = screen.Bounds; area = Work(screenBox); hasArea = true; }
        if (host == null) host = new Host();
        wantWidth = width;
        if (worker == null) { worker = new Thread(Work) { IsBackground = true }; worker.Start(); }
        wake.Set();
    }

    static void Work()
    {
        while (true)
        {
            wake.WaitOne();
            while (doneWidth != wantWidth)
            {
                int width = wantWidth;
                try { Apply(width); } catch (Exception ex) { Program.LogError(ex); }
                doneWidth = width;
                Thread.Sleep(40); // mientras se arrastra el borde, unas 15 veces por segundo
            }
        }
    }

    static APPBARDATA Data() { return new APPBARDATA { cbSize = Marshal.SizeOf(typeof(APPBARDATA)), hWnd = host.Handle, uEdge = ABE_LEFT }; }

    static void Apply(int width)
    {
        lock (moved)
        {
            var d = Data();
            // Antes de tocar la franja: las que la persona movió, maximizó o cerró dejan de ser asunto nuestro.
            foreach (var m in moved.Values.ToList())
            {
                bool minimized = IsIconic(m.Hwnd);
                Rectangle now;
                if (!IsWindow(m.Hwnd) || (!minimized && IsZoomed(m.Hwnd)) || !Where(m.Hwnd, minimized, screenBox, out now) || !m.Ours(now)) moved.Remove(m.Hwnd);
            }
            if (width == 0)
            {
                if (registered) SHAppBarMessage(ABM_REMOVE, ref d);
                registered = false;
                Restore();
                lock (gate) hasArea = false;
                return;
            }
            if (!registered) { SHAppBarMessage(ABM_NEW, ref d); registered = true; }
            Rectangle a, s;
            lock (gate) { a = area; s = screenBox; }
            d.rc = new RECT { L = a.Left, T = a.Top, R = a.Left + width, B = a.Bottom };
            SHAppBarMessage(ABM_QUERYPOS, ref d);
            d.rc.L = a.Left; d.rc.R = a.Left + width;
            SHAppBarMessage(ABM_SETPOS, ref d);
            Arrange(a, s, a.Left + width);
        }
    }

    // Corre las ventanas no maximizadas que quedarían debajo del panel.
    static void Arrange(Rectangle a, Rectangle screen, int edge)
    {
        uint own = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        EnumWindows((h, _) =>
        {
            Moved m;
            bool known = moved.TryGetValue(h, out m);
            if (!known && !Movable(h, own)) return true;
            bool minimized = IsIconic(h);
            if (!minimized && IsZoomed(h)) return true; // de las maximizadas se encarga Windows
            Rectangle now;
            if (!Where(h, minimized, screen, out now)) return true;
            var from = known ? m.Before : now;
            if (from.Width <= 0 || !screen.Contains(new Point(Math.Max(screen.Left, Math.Min(screen.Right - 1, from.Left + from.Width / 2)), from.Top + from.Height / 2)) || from.Right < screen.Left || from.Left > screen.Right) return true;
            int border = Border(h, minimized);
            if (from.Left + border >= edge && !known) return true;
            var to = Fit(from, a, edge, border);
            if (to == now && (!known || to == m.After)) return true;
            Place(h, minimized, screen, to);
            moved[h] = (known ? m : new Moved { Hwnd = h, Before = from }).To(to);
            return true;
        }, IntPtr.Zero);
        Save();
    }

    // La que llega bastante más allá del panel se achica por la izquierda; la que quedaría muy angosta se corre entera.
    static Rectangle Fit(Rectangle from, Rectangle a, int edge, int border)
    {
        int left = edge - border;
        if (from.Left >= left) return from;
        if (from.Right - left >= Math.Min(from.Width, 640)) return Rectangle.FromLTRB(left, from.Top, from.Right, from.Bottom);
        int width = Math.Min(from.Width, a.Right + border - left);
        return new Rectangle(left, from.Top, width, from.Height);
    }

    static void Restore()
    {
        foreach (var m in moved.Values)
        {
            if (IsWindow(m.Hwnd)) Place(m.Hwnd, IsIconic(m.Hwnd), screenBox, m.Before);
        }
        moved.Clear();
        Save();
    }

    static bool Near(Rectangle a, Rectangle b) { return Math.Abs(a.Left - b.Left) <= 3 && Math.Abs(a.Top - b.Top) <= 3 && Math.Abs(a.Right - b.Right) <= 3 && Math.Abs(a.Bottom - b.Bottom) <= 3; }

    static bool Movable(IntPtr h, uint own)
    {
        if (!IsWindowVisible(h) || GetWindow(h, 4) != IntPtr.Zero) return false; // GW_OWNER: los diálogos siguen a su ventana
        int style = GetWindowLong(h, -16), ex = GetWindowLong(h, -20);
        if ((ex & (0x80 | 0x08000000)) != 0 || (style & 0x40000) == 0) return false; // herramientas y ventanas de tamaño fijo
        uint pid;
        GetWindowThreadProcessId(h, out pid);
        if (pid == own) return false;
        int cloaked;
        if (DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0) return false; // apps suspendidas u otro escritorio virtual
        return true;
    }

    // Una ventana minimizada guarda su lugar en coordenadas del área útil; las demás, en las de la pantalla.
    static bool Where(IntPtr h, bool minimized, Rectangle screen, out Rectangle box)
    {
        box = Rectangle.Empty;
        if (!minimized) { RECT rc; if (!GetWindowRect(h, out rc)) return false; box = rc.Box; return true; }
        var p = new WINDOWPLACEMENT { length = Marshal.SizeOf(typeof(WINDOWPLACEMENT)) };
        if (!GetWindowPlacement(h, ref p) || (p.flags & 2) != 0) return false; // WPF_RESTORETOMAXIMIZED: vuelve maximizada
        var work = Work(screen);
        box = p.rcNormal.Box;
        box.Offset(work.Left - screen.Left, work.Top - screen.Top);
        return true;
    }

    static void Place(IntPtr h, bool minimized, Rectangle screen, Rectangle to)
    {
        if (!minimized) { SetWindowPos(h, IntPtr.Zero, to.X, to.Y, to.Width, to.Height, 0x4 | 0x10 | 0x4000); return; } // NOZORDER | NOACTIVATE | ASYNC
        var p = new WINDOWPLACEMENT { length = Marshal.SizeOf(typeof(WINDOWPLACEMENT)) };
        if (!GetWindowPlacement(h, ref p)) return;
        var work = Work(screen);
        to.Offset(screen.Left - work.Left, screen.Top - work.Top);
        p.rcNormal = new RECT { L = to.Left, T = to.Top, R = to.Right, B = to.Bottom };
        p.showCmd = 7; // SW_SHOWMINNOACTIVE: sigue minimizada
        SetWindowPlacement(h, ref p);
    }

    // El borde invisible que Windows deja alrededor de las ventanas para agarrarlas.
    static int Border(IntPtr h, bool minimized)
    {
        RECT outer, seen;
        if (!minimized && GetWindowRect(h, out outer) && DwmGetWindowAttribute(h, 9, out seen, Marshal.SizeOf(typeof(RECT))) == 0) return Math.Max(0, Math.Min(20, seen.L - outer.L));
        return 7;
    }

    // Lo movido queda anotado: si la app se cierra de golpe, al volver a abrir devuelve las ventanas a su lugar.
    static void Save()
    {
        try
        {
            if (moved.Count == 0 && !registered) { File.Delete(SavedFile); return; } // el archivo existe mientras la franja está tomada
            File.WriteAllLines(SavedFile, moved.Values.Select(m => string.Join(";", new long[] { m.Hwnd.ToInt64(), m.Before.X, m.Before.Y, m.Before.Width, m.Before.Height, m.After.X, m.After.Y, m.After.Width, m.After.Height })));
        }
        catch { }
    }

    // Al abrir la app: si la vez anterior no llegó a soltar la franja, se limpia.
    public static void Recover()
    {
        if (!File.Exists(SavedFile)) return;
        lock (moved)
        {
            screenBox = Screen.PrimaryScreen.Bounds;
            // Pedir y soltar una franja hace que Windows descarte la que quedó de la app anterior.
            if (host == null) host = new Host();
            var d = Data();
            SHAppBarMessage(ABM_NEW, ref d);
            d.rc = new RECT { L = screenBox.Left, T = screenBox.Top, R = screenBox.Left + 1, B = screenBox.Bottom };
            SHAppBarMessage(ABM_SETPOS, ref d);
            SHAppBarMessage(ABM_REMOVE, ref d);
            foreach (var line in File.ReadAllLines(SavedFile))
            {
                var v = line.Split(';').Select(long.Parse).ToArray();
                if (v.Length == 9) moved[new IntPtr(v[0])] = new Moved { Hwnd = new IntPtr(v[0]), Before = new Rectangle((int)v[1], (int)v[2], (int)v[3], (int)v[4]) }.To(new Rectangle((int)v[5], (int)v[6], (int)v[7], (int)v[8]));
            }
            foreach (var m in moved.Values.ToList())
            {
                Rectangle now;
                if (!IsWindow(m.Hwnd) || !Where(m.Hwnd, IsIconic(m.Hwnd), screenBox, out now) || !m.Ours(now)) moved.Remove(m.Hwnd);
            }
            Restore();
        }
    }

    // Al cerrar la app, de una vez.
    public static void Release()
    {
        wantWidth = doneWidth = 0;
        if (registered || moved.Count > 0) try { Apply(0); } catch { }
    }
}
