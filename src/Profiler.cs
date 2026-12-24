using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;

// Medición interna para optimizar: con "Profile=1" en config.ini, cada tramo medido acumula cuántas veces corrió,
// cuánto tardó (total y máximo) y cuántos procesos lanzó, y cada minuto se agrega un renglón por tramo a
// %LOCALAPPDATA%\TaskbarMonitor\perfil.csv. Apagado no cuesta nada.
static class Prof
{
    public static readonly bool On = Config.Get("Profile", "0") == "1";

    class Stat { public long Count, Ticks, MaxTicks; }
    static readonly Dictionary<string, Stat> stats = new Dictionary<string, Stat>();
    static readonly object gate = new object();
    static DateTime minute = DateTime.Now;
    public static int Spawned; // procesos lanzados (git, wmic…) desde el último volcado

    public static void Time(string name, Action action)
    {
        if (!On) { action(); return; }
        long start = Stopwatch.GetTimestamp();
        try { action(); }
        finally { Add(name, Stopwatch.GetTimestamp() - start); }
    }

    public static T Time<T>(string name, Func<T> func)
    {
        if (!On) return func();
        long start = Stopwatch.GetTimestamp();
        try { return func(); }
        finally { Add(name, Stopwatch.GetTimestamp() - start); }
    }

    static void Add(string name, long ticks)
    {
        lock (gate)
        {
            Stat s;
            if (!stats.TryGetValue(name, out s)) stats[name] = s = new Stat();
            s.Count++; s.Ticks += ticks; s.MaxTicks = Math.Max(s.MaxTicks, ticks);
        }
        Flush(false);
    }

    public static void Flush(bool force)
    {
        if (!On) return;
        List<KeyValuePair<string, Stat>> rows;
        int spawned;
        DateTime at;
        lock (gate)
        {
            if (!force && (DateTime.Now - minute).TotalSeconds < 60) return;
            rows = stats.ToList();
            stats.Clear();
            spawned = Spawned; Spawned = 0;
            at = minute; minute = DateTime.Now;
        }
        try
        {
            string file = Path.Combine(Paths.Data, "perfil.csv");
            bool header = !File.Exists(file);
            var inv = CultureInfo.InvariantCulture;
            double toMs = 1000.0 / Stopwatch.Frequency;
            var lines = rows.Select(r => string.Join(";", at.ToString("yyyy-MM-ddTHH:mm:ss", inv), r.Key, r.Value.Count,
                (r.Value.Ticks * toMs).ToString("0.###", inv), (r.Value.MaxTicks * toMs).ToString("0.###", inv))).ToList();
            lines.Add(string.Join(";", at.ToString("yyyy-MM-ddTHH:mm:ss", inv), "procesos lanzados", spawned, "0", "0"));
            if (header) lines.Insert(0, "minuto;tramo;veces;ms_total;ms_max");
            File.AppendAllLines(file, lines);
        }
        catch { }
    }
}
