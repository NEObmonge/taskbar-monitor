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

// Revisa el último release de GitHub y, si es más nuevo, lo baja y lo abre: el .exe nuevo se instala solo en su
// carpeta y reemplaza a esta versión (ver Installer.SelfInstall).
static class Updater
{
    const string Repo = "NEObmonge/taskbar-monitor";
    public static volatile string Latest, DownloadUrl, PageUrl, Digest;
    static long size;
    public static volatile bool Installing;

    public static Version Current { get { return typeof(Updater).Assembly.GetName().Version; } }

    public static bool Available
    {
        get { Version v; return Latest != null && DownloadUrl != null && Version.TryParse(Latest, out v) && v > Current; }
    }

    public static string CurrentText { get { var v = Current; return v.Major + "." + v.Minor + "." + v.Build + (Installer.Dev ? " (dev)" : ""); } }

    public static void Check()
    {
        if (Installer.Dev) return; // la de desarrollo no se reemplaza por la publicada
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        string body;
        using (var wc = new WebClient { Encoding = Encoding.UTF8 })
        {
            wc.Headers["User-Agent"] = "TaskbarMonitor";
            wc.Headers["Accept"] = "application/vnd.github+json";
            body = wc.DownloadString("https://api.github.com/repos/" + Repo + "/releases/latest");
        }
        var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(body);
        string tag = Json.Str(d, "tag_name").TrimStart('v', 'V');
        var exe = Json.List(d, "assets").OfType<Dictionary<string, object>>()
            .FirstOrDefault(a => Json.Str(a, "name").Equals("TaskbarMonitor.exe", StringComparison.OrdinalIgnoreCase));
        string before = Latest;
        Latest = tag;
        PageUrl = Json.Str(d, "html_url");
        DownloadUrl = exe != null ? Json.Str(exe, "browser_download_url") : null;
        Digest = exe != null ? Json.Str(exe, "digest") : "";
        long bytes;
        size = exe != null && long.TryParse(Json.Str(exe, "size"), out bytes) ? bytes : 0;
        if (Available && before != tag) Program.Log("Actualización disponible: " + tag);
    }

    public static void Install()
    {
        if (!Available || Installing) return;
        Installing = true;
        try
        {
            string dir = Path.Combine(Path.GetTempPath(), "TaskbarMonitor-" + Latest + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "TaskbarMonitor.exe");
            using (var wc = new WebClient())
            {
                wc.Headers["User-Agent"] = "TaskbarMonitor";
                wc.DownloadFile(DownloadUrl, file);
            }
            Verify(file, Latest, size, Digest);
            Program.Log("Actualizando a " + Latest);
            Process.Start(file); // se copia a la carpeta de instalación, cierra esta versión y abre la nueva
        }
        catch (Exception ex) { Program.LogError(ex); Installing = false; throw; }
    }

    // Que haya llegado completo, sea el que publicó GitHub y traiga la versión anunciada: con otra versión adentro, la app se
    // actualizaría una y otra vez.
    public static void Verify(string file, string version, long size, string digest)
    {
        if (size > 0 && new FileInfo(file).Length != size) throw new InvalidDataException("La actualización llegó incompleta");
        if (!string.IsNullOrEmpty(digest) && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(file))
                if (!BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").Equals(digest.Substring(7), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("La actualización no coincide con la publicada");
        Version inside, wanted;
        if (!Version.TryParse(FileVersionInfo.GetVersionInfo(file).FileVersion, out inside) || !Version.TryParse(version, out wanted)
            || inside.Major != wanted.Major || inside.Minor != wanted.Minor || inside.Build != Math.Max(0, wanted.Build))
            throw new InvalidDataException("La actualización no trae la versión " + version);
    }
}
