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

// La app ya no se conecta con Claude Code. Versiones anteriores agregaban hooks en ~/.claude/settings.json que la
// ejecutaban en cada evento: al arrancar se quitan (solo los suyos, sin tocar los demás hooks que haya).
static class ClaudeHooks
{
    public static string SettingsPath
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "settings.json"); }
    }

    public static bool IsInstalled(string file)
    {
        try
        {
            var hooks = Json.Obj(Load(file), "hooks");
            return hooks != null && hooks.Keys.Any(name =>
                Json.List(hooks, name).OfType<Dictionary<string, object>>().Any(e => Json.List(e, "hooks").Any(IsOurs)));
        }
        catch { return false; }
    }

    public static void Cleanup()
    {
        if (IsInstalled(SettingsPath)) Uninstall(SettingsPath);
    }

    public static void Uninstall(string file)
    {
        if (!File.Exists(file)) return;
        var settings = Load(file);
        RemoveOurs(settings);
        Save(file, settings);
        Program.Log("Claude Code: hooks anteriores quitados");
    }

    static bool IsOurs(object hook)
    {
        var h = hook as Dictionary<string, object>;
        return h != null && Json.Str(h, "command").EndsWith("TaskbarMonitor.exe", StringComparison.OrdinalIgnoreCase);
    }

    static void RemoveOurs(Dictionary<string, object> settings)
    {
        var hooks = Json.Obj(settings, "hooks");
        if (hooks == null) return;
        foreach (var name in hooks.Keys.ToList())
        {
            var entries = new List<object>();
            foreach (var e in Json.List(hooks, name))
            {
                var entry = e as Dictionary<string, object>;
                if (entry == null) { entries.Add(e); continue; }
                var kept = Json.List(entry, "hooks").Where(h => !IsOurs(h)).ToList();
                if (kept.Count == 0) continue;
                entry["hooks"] = kept;
                entries.Add(entry);
            }
            if (entries.Count == 0) hooks.Remove(name); else hooks[name] = entries;
        }
        if (hooks.Count == 0) settings.Remove("hooks");
    }

    static Dictionary<string, object> Load(string file)
    {
        if (!File.Exists(file)) return new Dictionary<string, object>();
        return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(file)) ?? new Dictionary<string, object>();
    }

    static void Save(string file, Dictionary<string, object> settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        if (File.Exists(file)) File.Copy(file, file + ".bak", true);
        File.WriteAllText(file, Json.Pretty(new JavaScriptSerializer().Serialize(settings)) + "\n", new UTF8Encoding(false));
    }
}
