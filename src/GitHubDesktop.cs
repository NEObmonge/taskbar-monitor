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

// GitHub Desktop. Si ya está abierto se trae su ventana al frente (abrir otro .exe tarda: arranca un proceso que le
// pasa el pedido al que ya corre). Para cambiar de repositorio o worktree se usa su opción --cli-open=<carpeta>,
// la misma que su comando "github"; si todavía no lo tiene, ofrece agregarlo. (Su enlace openLocalRepo ya no existe.)
static class GitHubDesktop
{
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hWnd);

    // El .exe de la versión instalada, según el registro de su enlace (cambia de carpeta en cada actualización).
    static string Exe
    {
        get
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\x-github-client\shell\open\command"))
                {
                    var m = Regex.Match(k == null ? "" : k.GetValue("") as string ?? "", "^\"([^\"]+)\"");
                    if (m.Success && File.Exists(m.Groups[1].Value)) return m.Groups[1].Value;
                }
            }
            catch { }
            string stub = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GitHubDesktop", "GitHubDesktop.exe");
            return File.Exists(stub) ? stub : null;
        }
    }

    public static bool Installed { get { return Exe != null; } }

    public static readonly string[,] ClickOptions = { { "desktop", "GitHub Desktop" }, { "folder", "Carpeta" } };

    static bool UseDesktop { get { return Config.Get("RepoClick", "desktop") == "desktop" && Installed; } }

    // Trae al frente la ventana de GitHub Desktop si está abierta (aunque esté minimizada).
    static bool Focus()
    {
        foreach (var p in Process.GetProcessesByName("GitHubDesktop"))
            using (p)
            {
                IntPtr h = p.MainWindowHandle;
                if (h == IntPtr.Zero) continue;
                if (IsIconic(h)) ShowWindow(h, 9); // SW_RESTORE
                SetForegroundWindow(h);
                return true;
            }
        return false;
    }

    // Clic en el ícono: solo abre la aplicación (o la carpeta del primer repositorio con cambios).
    public static void OpenApp(string fallbackPath)
    {
        if (!UseDesktop) { if (fallbackPath != null) Native.Open(fallbackPath); return; }
        if (!Focus()) Process.Start(Exe);
    }

    // Clic en un repositorio del panel: GitHub Desktop cambia a ese repositorio o worktree.
    public static void OpenRepo(string path)
    {
        if (!UseDesktop) { Native.Open(path); return; }
        Focus(); // la ventana aparece al instante; el cambio de repositorio llega enseguida
        Process.Start(new ProcessStartInfo(Exe, "\"--cli-open=" + path + "\"") { UseShellExecute = false });
        Program.Log("GitHub Desktop: abrir " + path);
    }
}
