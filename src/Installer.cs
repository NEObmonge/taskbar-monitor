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

// Registra la app en Windows para la persona actual (sin permisos de administrador): acceso directo en Inicio
// (Todas las aplicaciones) y entrada en Configuración → Aplicaciones instaladas, con su desinstalador.
static class Installer
{
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\TaskBarMonitor";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    static string ShortcutPath
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "TaskBar Monitor.lnk"); }
    }

    public static readonly bool Dev = Program.Dev; // en una variable, para que el compilador no avise de código sin usar

    public static readonly string InstallDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "TaskbarMonitor");

    // Abierto desde otra carpeta (por ejemplo Descargas): se copia a su carpeta de instalación, reemplazando la
    // versión que esté corriendo, y abre esa copia. Devuelve true si esta instancia debe terminar.
    public static bool SelfInstall()
    {
        string exe = Application.ExecutablePath, target = Path.Combine(InstallDir, "TaskbarMonitor.exe");
        if (string.Equals(Path.GetFullPath(exe), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) return false;
        string fresh = target + ".new";
        try
        {
            Version have, mine = Updater.Current;
            if (File.Exists(target) && Version.TryParse(FileVersionInfo.GetVersionInfo(target).FileVersion, out have) && have > mine
                && MessageBox.Show("Ya tienes instalada una versión más nueva (" + have.ToString(3) + ").\n\n¿Reemplazarla por la " + mine.ToString(3) + "?", "TaskBar Monitor",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                Process.Start(target);
                return true;
            }
            // Primero se copia entera al lado y recién entonces se cambia: si algo falla, queda la que estaba.
            Directory.CreateDirectory(InstallDir);
            File.Copy(exe, fresh, true);
            foreach (var p in Process.GetProcessesByName("TaskbarMonitor"))
                using (p) if (p.Id != Process.GetCurrentProcess().Id) { try { p.Kill(); p.WaitForExit(5000); } catch { } }
            Swap(fresh, target);
            Program.Log("Instalada desde " + exe);
            Process.Start(target);
            return true;
        }
        catch (Exception ex)
        {
            Program.LogError(ex);
            try { File.Delete(fresh); } catch { }
            if (!File.Exists(target)) return false; // primera vez y no se pudo copiar: corre desde donde está
            try { Process.Start(target); return true; } catch { return false; }
        }
    }

    // El .exe recién cerrado puede seguir tomado un momento.
    static void Swap(string fresh, string target)
    {
        for (int i = 0; ; i++)
            try { if (File.Exists(target)) File.Replace(fresh, target, null); else File.Move(fresh, target); return; }
            catch (Exception ex) { if (i >= 10 || !(ex is IOException || ex is UnauthorizedAccessException)) throw; Thread.Sleep(300); }
    }

    // Corre desde su carpeta. Si no se pudo instalar (y corre, por ejemplo, desde una carpeta temporal), no se registra en Windows.
    public static bool Installed { get { return !Dev && string.Equals(Path.GetDirectoryName(Path.GetFullPath(Application.ExecutablePath)), Path.GetFullPath(InstallDir), StringComparison.OrdinalIgnoreCase); } }

    public static void Register()
    {
        string exe = Application.ExecutablePath;
        CreateShortcut(ShortcutPath, exe);
        using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            k.SetValue("DisplayName", "TaskBar Monitor");
            k.SetValue("DisplayIcon", exe + ",0");
            k.SetValue("DisplayVersion", Updater.CurrentText);
            k.SetValue("Publisher", "TaskBar Monitor");
            k.SetValue("InstallLocation", Path.GetDirectoryName(exe));
            k.SetValue("UninstallString", "\"" + exe + "\" --uninstall");
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            k.SetValue("EstimatedSize", (int)(new FileInfo(exe).Length / 1024), RegistryValueKind.DWord);
        }
    }

    static void CreateShortcut(string lnk, string target)
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        object shell = Activator.CreateInstance(shellType);
        try
        {
            object sc = shellType.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
            var t = sc.GetType();
            Action<string, object> set = (name, value) => t.InvokeMember(name, System.Reflection.BindingFlags.SetProperty, null, sc, new[] { value });
            set("TargetPath", target);
            set("WorkingDirectory", Path.GetDirectoryName(target));
            set("Description", "Uso del sistema y avisos en la barra de tareas");
            set("IconLocation", target + ",0");
            t.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, sc, null);
            Marshal.FinalReleaseComObject(sc);
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    // Lo ejecuta Windows al desinstalar desde Aplicaciones instaladas.
    public static void Uninstall()
    {
        if (MessageBox.Show("¿Desinstalar TaskBar Monitor?\n\nSe quitan el widget del taskbar, el inicio automático y los ajustes " +
                "guardados en este equipo.", "TaskBar Monitor", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        string exe = Application.ExecutablePath, dir = Path.GetDirectoryName(exe);
        Program.Log("Desinstalación");
        try { if (Google.SignedIn) Google.SignOut(true); } catch { } // también en la cuenta de Google
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
            using (p)
                if (p.Id != Process.GetCurrentProcess().Id) try { p.Kill(); p.WaitForExit(3000); } catch { }
        try { ClaudeHooks.Uninstall(ClaudeHooks.SettingsPath); } catch { }
        try
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                if (k != null) { k.DeleteValue("TaskBar Monitor", false); k.DeleteValue("TaskbarMonitor", false); }
        }
        catch { }
        try { File.Delete(ShortcutPath); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
        try { Directory.Delete(Paths.Data, true); } catch { }
        // Borra solo los archivos propios y la carpeta si queda vacía (nunca una carpeta con otras cosas),
        // un momento después de que este proceso termine.
        string files = string.Join(" ", new[] { Path.GetFileName(exe), "google-oauth.json", "TaskbarMonitor.cs" }
            .Select(f => "\"" + Path.Combine(dir, f) + "\""));
        Process.Start(new ProcessStartInfo("cmd.exe", "/c ping 127.0.0.1 -n 3 > nul & del /f /q " + files + " & rmdir \"" + dir + "\"")
        {
            CreateNoWindow = true, UseShellExecute = false
        });
    }
}
