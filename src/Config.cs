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

static class Paths
{
    public static readonly string Data = Installer.Dev ? DevData(FindData()) : FindData();

    // La versión de desarrollo usa una carpeta aparte; la primera vez arranca con una copia de los ajustes de la original.
    static string DevData(string original)
    {
        string dir = original + "-dev";
        try
        {
            Directory.CreateDirectory(dir);
            string from = Path.Combine(original, "config.ini"), to = Path.Combine(dir, "config.ini");
            if (File.Exists(from) && !File.Exists(to)) File.Copy(from, to);
        }
        catch { }
        return dir;
    }

    // Lo que corre dentro de la app de escritorio de Claude (un paquete MSIX) escribe en %LOCALAPPDATA% pero Windows lo
    // desvía a Packages\Claude_*\LocalCache\Local. Las versiones anteriores, abiertas desde ahí, dejaron sus ajustes en
    // esa carpeta: si tiene un config.ini se sigue usando, para no perderlos.
    static string FindData()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string normal = Path.Combine(local, "TaskbarMonitor");
        try
        {
            string packages = Path.Combine(local, "Packages");
            if (Directory.Exists(packages))
            {
                var best = Directory.GetDirectories(packages, "Claude_*")
                    .Select(p => Path.Combine(p, "LocalCache", "Local", "TaskbarMonitor"))
                    .Where(d => File.Exists(Path.Combine(d, "config.ini")))
                    .OrderByDescending(d => Directory.GetLastWriteTimeUtc(d)).FirstOrDefault();
                if (best != null) return best;
            }
        }
        catch { }
        return normal;
    }
    public static readonly string Config = Path.Combine(Data, "config.ini");
}

// config.ini por usuario. Los secretos (token de Jira, dirección del calendario) se guardan cifrados con DPAPI:
// solo este usuario de Windows en este equipo puede leerlos.
static class Config
{
    static readonly object gate = new object();
    static Dictionary<string, string> values;

    public static bool Exists { get { return File.Exists(Paths.Config); } }

    public static string Get(string key, string def)
    {
        lock (gate)
        {
            Load();
            string v;
            return values.TryGetValue(key, out v) && v != "" ? v : def;
        }
    }

    public static bool Flag(string key) { return Get(key, "1") == "1"; }

    public static int GetInt(string key, int def)
    {
        int v;
        return int.TryParse(Get(key, ""), out v) ? v : def;
    }

    public static string GetSecret(string key)
    {
        string v = Get(key, "");
        if (!v.StartsWith("dpapi:")) return v;
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(v.Substring(6)), null, DataProtectionScope.CurrentUser));
        }
        catch { return ""; }
    }

    public static void SetSecret(string key, string plain)
    {
        Set(key, plain == "" ? "" :
            "dpapi:" + Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser)));
    }

    public static void Set(string key, string value)
    {
        lock (gate)
        {
            Load();
            values[key] = value;
            Directory.CreateDirectory(Paths.Data);
            // Se escribe aparte y se cambia de una vez: si la app se cierra a la mitad, no se pierden los ajustes.
            string fresh = Paths.Config + ".new";
            File.WriteAllLines(fresh, values.Select(p => p.Key + "=" + p.Value));
            try { if (File.Exists(Paths.Config)) File.Replace(fresh, Paths.Config, null); else File.Move(fresh, Paths.Config); }
            catch (IOException) { File.Copy(fresh, Paths.Config, true); File.Delete(fresh); } // otro programa la tiene abierta (por ejemplo, el antivirus)
            catch (UnauthorizedAccessException) { File.Copy(fresh, Paths.Config, true); File.Delete(fresh); }
        }
    }

    // Lo que se comparte al exportar: preferencias, sin nada personal (tokens, sesión de Google, correo, posición).
    static readonly string[] Personal = { "JiraEmail", "GoogleEmail", "GoogleAnswer", "GoogleNames", "Offset" };

    static bool Shareable(KeyValuePair<string, string> p)
    {
        return !p.Value.StartsWith("dpapi:") && !Personal.Contains(p.Key, StringComparer.OrdinalIgnoreCase);
    }

    public static void Export(string file)
    {
        Dictionary<string, string> copy;
        lock (gate) { Load(); copy = values.Where(Shareable).ToDictionary(p => p.Key, p => p.Value); }
        var data = new Dictionary<string, object> { { "app", "TaskBar Monitor" }, { "ajustes", copy } };
        File.WriteAllText(file, new JavaScriptSerializer().Serialize(data), new UTF8Encoding(false));
    }

    // Devuelve cuántos ajustes aplicó. Nunca toma tokens ni sesiones aunque el archivo los traiga. Si cambia el sitio de Jira,
    // borra el token: es de otro sitio y no hay que mandárselo a este.
    public static int Import(string file)
    {
        var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(file));
        var settings = Json.Obj(d, "ajustes");
        if (settings == null) throw new InvalidDataException("El archivo no es un respaldo de ajustes de TaskBar Monitor");
        int n = 0;
        foreach (var p in settings)
        {
            var pair = new KeyValuePair<string, string>(p.Key, Convert.ToString(p.Value, CultureInfo.InvariantCulture) ?? "");
            if (!Shareable(pair)) continue;
            if (pair.Key.Equals("JiraClickUrl", StringComparison.OrdinalIgnoreCase) && pair.Value != "" && !Native.IsWeb(pair.Value)) continue;
            if (pair.Key.Equals("JiraSite", StringComparison.OrdinalIgnoreCase) && Jira.Normalize(pair.Value) != Jira.Normalize(Get("JiraSite", ""))) SetSecret("JiraToken", "");
            Set(pair.Key, pair.Value);
            n++;
        }
        return n;
    }

    static void Load()
    {
        if (values != null) return;
        values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(Paths.Config)) return;
        foreach (var line in File.ReadAllLines(Paths.Config))
        {
            int i = line.IndexOf('=');
            if (i > 0) values[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
        }
    }
}
