// TaskBar Monitor: el logo de Neo (abre los Ajustes) y, separados, CPU y RAM más indicadores que aparecen solo cuando hay
// algo que mostrar (próxima reunión, Jira y repositorios con cambios). Un clic en un indicador abre su panel (CPU y RAM
// abren el Administrador de tareas).
//
// Compilar: .\build.ps1 (ver README.md).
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

// Nombre que muestra Windows (Administrador de tareas, aplicaciones de inicio).
#if DEV
[assembly: System.Reflection.AssemblyTitle("TaskBar Monitor (dev)")]
[assembly: System.Reflection.AssemblyProduct("TaskBar Monitor (dev)")]
#else
[assembly: System.Reflection.AssemblyTitle("TaskBar Monitor")]
[assembly: System.Reflection.AssemblyProduct("TaskBar Monitor")]
#endif
[assembly: System.Reflection.AssemblyVersion("2.0.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("2.0.0.0")]

static class Program
{
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);

    // Registro en %LOCALAPPDATA%\TaskbarMonitor\app.log: errores y hechos importantes (arranque, conexiones, cambios
    // de estado). Al pasar de 1 MB se guarda como app.old.log y se empieza uno nuevo. Nunca registra secretos.
    static readonly object logLock = new object();

    public static void Log(string message)
    {
        lock (logLock)
            try
            {
                Directory.CreateDirectory(Paths.Data);
                string file = Path.Combine(Paths.Data, "app.log");
                if (File.Exists(file) && new FileInfo(file).Length > 1024 * 1024)
                    File.Copy(file, Path.Combine(Paths.Data, "app.old.log"), true);
                if (File.Exists(file) && new FileInfo(file).Length > 1024 * 1024) File.Delete(file);
                File.AppendAllText(file, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + message + "\r\n");
            }
            catch { }
    }

    public static void LogError(Exception ex) { Log("ERROR " + ex); }

    // La versión de desarrollo (.\build.ps1 -Dev): tiene sus propios ajustes y no se instala, no se registra ni se actualiza.
#if DEV
    public const bool Dev = true;
#else
    public const bool Dev = false;
#endif

    [STAThread]
    static void Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0] : "";
        if (mode == "--claude-hook") return; // un hook viejo de Claude Code que todavía no se quitó: no hace nada
        if (mode == "--exit") // cierra la que esté corriendo, devolviendo las ventanas a su lugar
        {
            try { using (var ev = EventWaitHandle.OpenExisting(MonitorForm.ExitEvent)) ev.Set(); } catch { }
            return;
        }
        if (mode == "--uninstall" && !Installer.Dev)
        {
            Application.EnableVisualStyles();
            Installer.Uninstall();
            return;
        }
        if (!Installer.Dev && Installer.SelfInstall()) return;
        bool created;
        using (var mutex = new Mutex(true, "TaskbarMonitor_SingleInstance", out created))
        {
            if (!created)
            {
                if (mode == "--auto") return; // lo abrió la tarea de Windows y ya estaba corriendo: nada que hacer
                // Ya está corriendo: abrir el .exe otra vez abre sus ajustes.
                AllowSetForegroundWindow(-1);
                try { using (var ev = EventWaitHandle.OpenExisting(MonitorForm.OpenSettingsEvent)) ev.Set(); } catch { }
                return;
            }
            SetProcessDPIAware();
            if (WebRequest.DefaultWebProxy != null) WebRequest.DefaultWebProxy.Credentials = CredentialCache.DefaultCredentials; // un proxy de empresa que pide la sesión de Windows
            Application.EnableVisualStyles();
            // Un error puntual (un dato raro, una ventana que se cierra a destiempo) queda anotado y la app sigue.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => LogError(e.Exception);
            // Un error en otro hilo cierra el proceso sin aviso: al menos queda anotado por qué.
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log("ERROR FATAL " + e.ExceptionObject);
            Directory.CreateDirectory(Paths.Data);
            Log("Inicio " + Application.ProductVersion + " desde " + Application.ExecutablePath);
            Application.ApplicationExit += (s, e) => Log("Cierre");
            Application.Run(new MonitorForm());
        }
    }
}
