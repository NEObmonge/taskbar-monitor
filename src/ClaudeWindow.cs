using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

// Qué tickets se están trabajando en Claude: el título de cada ventana de la app de escritorio es el nombre de la sesión
// abierta ("NEO-123 Título… — Claude"). Solo se leen títulos de ventanas.
static class ClaudeWindow
{
    delegate bool EnumProc(IntPtr hwnd, IntPtr param);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc proc, IntPtr param);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);

    public static HashSet<string> OpenTickets()
    {
        var keys = new HashSet<string>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            var name = new StringBuilder(64);
            Native.GetClassName(hwnd, name, name.Capacity);
            if (name.ToString() != "Chrome_WidgetWin_1") return true; // la clase de las apps hechas con Electron
            var title = new StringBuilder(512);
            GetWindowText(hwnd, title, title.Capacity);
            var found = Regex.Matches(title.ToString(), @"\b[A-Z][A-Z0-9]+-\d+\b");
            if (found.Count == 0) return true;
            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            try { using (var p = Process.GetProcessById((int)pid)) if (!p.ProcessName.Equals("claude", StringComparison.OrdinalIgnoreCase)) return true; }
            catch { return true; }
            foreach (Match m in found) keys.Add(m.Value);
            return true;
        }, IntPtr.Zero);
        return keys;
    }
}
