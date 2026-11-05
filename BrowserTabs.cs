using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Automation;

// Abre un enlace, pero si ya hay una pestaña con esa página en Chrome, Edge, Brave o Firefox, la enfoca en vez de
// abrir otra. Las pestañas se reconocen por su título (UI Automation no da la dirección de cada pestaña), así que
// se pasa un texto que aparece en el título de esa página, por ejemplo "[NEO-23710]" en Jira.
static class BrowserTabs
{
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hWnd);

    static readonly string[] Browsers = { "chrome", "msedge", "brave", "firefox", "opera", "vivaldi" };

    // Busca en segundo plano (recorrer las pestañas tarda un poco) y, si no la encuentra, abre el enlace.
    public static void Open(string url, string titleHint)
    {
        new System.Threading.Thread(() =>
        {
            try { if (!string.IsNullOrEmpty(titleHint) && Focus(titleHint)) return; }
            catch (Exception ex) { Program.LogError(ex); }
            Native.Open(url);
        }) { IsBackground = true }.Start();
    }

    // Texto del título de la pestaña para enlaces conocidos: el ticket en Jira, el código de la reunión en Meet.
    public static string HintFor(string url)
    {
        var m = System.Text.RegularExpressions.Regex.Match(url ?? "", @"/browse/([A-Z][A-Z0-9]+-\d+)");
        if (m.Success) return "[" + m.Groups[1].Value + "]";
        m = System.Text.RegularExpressions.Regex.Match(url ?? "", @"meet\.google\.com/([a-z]{3}-[a-z]{4}-[a-z]{3})");
        if (m.Success) return m.Groups[1].Value;
        return null;
    }

    // Cierra las pestañas cuyo título tenga ese texto, con su propio botón de cerrar (sin traer el navegador al frente).
    public static void Close(string titleHint)
    {
        new System.Threading.Thread(() =>
        {
            try
            {
                foreach (var tab in Tabs(titleHint))
                {
                    var button = tab.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
                    object pattern;
                    if (button != null && button.TryGetCurrentPattern(InvokePattern.Pattern, out pattern))
                    {
                        ((InvokePattern)pattern).Invoke();
                        Program.Log("Pestaña cerrada: " + titleHint);
                    }
                }
            }
            catch (Exception ex) { Program.LogError(ex); }
        }) { IsBackground = true }.Start();
    }

    // Títulos de las pestañas que se están viendo: la seleccionada en cada ventana del navegador.
    public static System.Collections.Generic.List<string> SelectedTitles()
    {
        var titles = new System.Collections.Generic.List<string>();
        foreach (var tab in Tabs(""))
        {
            object pattern;
            if (tab.TryGetCurrentPattern(SelectionItemPattern.Pattern, out pattern) && ((SelectionItemPattern)pattern).Current.IsSelected)
                titles.Add(tab.Current.Name);
        }
        return titles;
    }

    static System.Collections.Generic.List<AutomationElement> Tabs(string hint)
    {
        var found = new System.Collections.Generic.List<AutomationElement>();
        var pids = Browsers.SelectMany(n => Process.GetProcessesByName(n)).Select(p => { int id = p.Id; p.Dispose(); return id; }).ToList();
        if (pids.Count == 0) return found;
        foreach (AutomationElement window in AutomationElement.RootElement.FindAll(TreeScope.Children, Condition.TrueCondition))
        {
            if (!pids.Contains(window.Current.ProcessId)) continue;
            foreach (AutomationElement tab in window.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem)))
                if (tab.Current.Name.IndexOf(hint, StringComparison.OrdinalIgnoreCase) >= 0) found.Add(tab);
        }
        return found;
    }

    static bool Focus(string hint)
    {
        var pids = Browsers.SelectMany(n => Process.GetProcessesByName(n)).Select(p => { int id = p.Id; p.Dispose(); return id; }).ToList();
        if (pids.Count == 0) return false;
        // Todas las ventanas de los navegadores: un mismo proceso puede tener varias.
        foreach (AutomationElement window in AutomationElement.RootElement.FindAll(TreeScope.Children, Condition.TrueCondition))
        {
            if (!pids.Contains(window.Current.ProcessId)) continue;
            IntPtr h = new IntPtr(window.Current.NativeWindowHandle);
            var tabs = window.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem));
            foreach (AutomationElement tab in tabs)
            {
                if (tab.Current.Name.IndexOf(hint, StringComparison.OrdinalIgnoreCase) < 0) continue;
                object pattern;
                if (tab.TryGetCurrentPattern(SelectionItemPattern.Pattern, out pattern)) ((SelectionItemPattern)pattern).Select();
                else if (tab.TryGetCurrentPattern(InvokePattern.Pattern, out pattern)) ((InvokePattern)pattern).Invoke();
                else continue;
                if (IsIconic(h)) ShowWindow(h, 9); // SW_RESTORE
                SetForegroundWindow(h);
                return true;
            }
        }
        return false;
    }
}