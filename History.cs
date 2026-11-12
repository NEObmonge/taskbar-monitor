using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

// Historial de CPU y RAM: un renglón por minuto en %LOCALAPPDATA%\TaskbarMonitor\historial\AAAA-MM-DD.csv
// (promedio y máximo, y los procesos que más usaron en ese minuto). Se guardan 8 días. Con eso se arma el reporte
// de las últimas 24 horas.
static class History
{
    static readonly string Folder = Path.Combine(Paths.Data, "historial");
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    static DateTime minute = DateTime.MinValue;
    static int samples;
    static double cpuSum, cpuMax, ramSum, ramGb;
    static readonly Dictionary<string, double> procCpu = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, long> procMem = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

    // Se llama cada segundo con los valores del momento.
    public static void Sample(float cpu, float ram, double usedGb, List<ProcStat> procs)
    {
        var now = DateTime.Now;
        var current = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0);
        if (current != minute)
        {
            if (samples > 0) Write();
            minute = current;
            samples = 0; cpuSum = cpuMax = ramSum = 0;
            procCpu.Clear(); procMem.Clear();
        }
        samples++;
        cpuSum += cpu; cpuMax = Math.Max(cpuMax, cpu); ramSum += ram; ramGb = usedGb;
        if (procs != null)
            foreach (var p in procs)
            {
                if (p.Name == "Idle") continue;
                double c; procCpu.TryGetValue(p.Name, out c); procCpu[p.Name] = c + p.Cpu;
                long m; procMem.TryGetValue(p.Name, out m); procMem[p.Name] = Math.Max(m, p.Mem);
            }
    }

    static void Write()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            string top = string.Join("|", procCpu.OrderByDescending(x => x.Value).Take(3)
                .Select(x => Clean(x.Key) + "=" + (x.Value / samples).ToString("0.0", Inv)));
            string mem = string.Join("|", procMem.OrderByDescending(x => x.Value).Take(3)
                .Select(x => Clean(x.Key) + "=" + (x.Value / 1048576).ToString(Inv)));
            string line = string.Join(";", minute.ToString("yyyy-MM-ddTHH:mm", Inv), (cpuSum / samples).ToString("0.0", Inv),
                cpuMax.ToString("0.0", Inv), (ramSum / samples).ToString("0.0", Inv), ramGb.ToString("0.00", Inv), top, mem);
            File.AppendAllText(Path.Combine(Folder, minute.ToString("yyyy-MM-dd") + ".csv"), line + "\r\n");
            if (minute.Minute == 0) Prune();
        }
        catch (Exception ex) { Program.LogError(ex); }
    }

    static string Clean(string name) { return name.Replace(";", "").Replace("|", "").Replace("=", ""); }

    static void Prune()
    {
        foreach (var f in Directory.GetFiles(Folder, "*.csv"))
            if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-8)) File.Delete(f);
    }

    class Row
    {
        public DateTime Time;
        public double Cpu, CpuMax, Ram, RamGb;
        public List<KeyValuePair<string, double>> TopCpu, TopMem;
    }

    static List<Row> Load(DateTime from)
    {
        var rows = new List<Row>();
        if (!Directory.Exists(Folder)) return rows;
        for (var day = from.Date; day <= DateTime.Now.Date; day = day.AddDays(1))
        {
            string file = Path.Combine(Folder, day.ToString("yyyy-MM-dd") + ".csv");
            if (!File.Exists(file)) continue;
            foreach (var line in File.ReadAllLines(file))
            {
                var c = line.Split(';');
                if (c.Length < 7) continue;
                DateTime t;
                if (!DateTime.TryParseExact(c[0], "yyyy-MM-ddTHH:mm", Inv, DateTimeStyles.None, out t) || t < from) continue;
                rows.Add(new Row
                {
                    Time = t, Cpu = D(c[1]), CpuMax = D(c[2]), Ram = D(c[3]), RamGb = D(c[4]),
                    TopCpu = Pairs(c[5]), TopMem = Pairs(c[6])
                });
            }
        }
        return rows;
    }

    static double D(string s) { double v; return double.TryParse(s, NumberStyles.Float, Inv, out v) ? v : 0; }

    static List<KeyValuePair<string, double>> Pairs(string s)
    {
        return s.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('='))
            .Where(p => p.Length == 2).Select(p => new KeyValuePair<string, double>(p[0], D(p[1]))).ToList();
    }

    // Arma el reporte de las últimas 24 horas como texto (se abre en el Bloc de notas y se puede pegar en un correo
    // o un ticket tal cual) y devuelve su ruta.
    public static string Report(double ramTotalGb)
    {
        var to = DateTime.Now;
        var from = to.AddHours(-24);
        var rows = Load(from);
        var es = new CultureInfo("es-ES");
        var t = new StringBuilder();
        t.AppendLine("CPU Y MEMORIA · ÚLTIMAS 24 HORAS");
        t.AppendLine(Environment.MachineName + " · del " + from.ToString("ddd d MMM HH:mm", es) + " al " + to.ToString("ddd d MMM HH:mm", es));
        t.AppendLine(new string('=', 72));
        if (rows.Count == 0)
        {
            t.AppendLine().AppendLine("Todavía no hay historial. TaskBar Monitor guarda un registro por minuto mientras está abierto;")
             .AppendLine("vuelve a generar el reporte en un rato.");
        }
        else
        {
            double covered = rows.Count / 60.0;
            if (covered < 23.5)
                t.AppendLine().AppendLine("Hay datos de " + Hours(covered) + " de las 24 horas: solo se registra con la app abierta y el equipo encendido.");

            var peakCpu = rows.OrderByDescending(r => r.CpuMax).First();
            var peakRam = rows.OrderByDescending(r => r.Ram).First();
            t.AppendLine().AppendLine("RESUMEN");
            t.AppendLine("  CPU      promedio " + rows.Average(r => r.Cpu).ToString("0") + "% · máximo " + peakCpu.CpuMax.ToString("0") + "% a las " +
                peakCpu.Time.ToString("t", System.Globalization.CultureInfo.CurrentCulture) + " · sobre 90%: " + Hours(rows.Count(r => r.Cpu >= 90) / 60.0));
            t.AppendLine("  Memoria  promedio " + rows.Average(r => r.Ram).ToString("0") + "% · máximo " + peakRam.Ram.ToString("0") + "% a las " +
                peakRam.Time.ToString("t", System.Globalization.CultureInfo.CurrentCulture) + " (" + peakRam.RamGb.ToString("0.0") + " de " + ramTotalGb.ToString("0.0") + " GB)");

            t.AppendLine().AppendLine("POR HORA");
            t.AppendLine("  Hora    CPU prom  CPU máx  Memoria  Proceso con más CPU");
            foreach (var hour in rows.GroupBy(r => new DateTime(r.Time.Year, r.Time.Month, r.Time.Day, r.Time.Hour, 0, 0)).OrderBy(g => g.Key))
            {
                var topProc = hour.SelectMany(r => r.TopCpu).GroupBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(g => g.Sum(p => p.Value)).Select(g => g.Key + " (" + (g.Sum(p => p.Value) / hour.Count()).ToString("0") + "%)").FirstOrDefault() ?? "";
                t.AppendLine("  " + hour.Key.ToString("t", System.Globalization.CultureInfo.CurrentCulture) + "   " + Pad(hour.Average(r => r.Cpu).ToString("0") + "%", 8) + "  " +
                    Pad(hour.Max(r => r.CpuMax).ToString("0") + "%", 7) + "  " + Pad(hour.Average(r => r.Ram).ToString("0") + "%", 7) + "  " + topProc);
            }

            t.AppendLine().AppendLine("PROCESOS QUE MÁS CPU USARON (tiempo entre los 3 primeros · CPU promedio en ese tiempo)");
            Table(t, rows, r => r.TopCpu, v => v.ToString("0.0") + "%", false);
            t.AppendLine().AppendLine("PROCESOS QUE MÁS MEMORIA USARON (tiempo entre los 3 primeros · memoria máxima)");
            Table(t, rows, r => r.TopMem, v => v >= 1024 ? (v / 1024).ToString("0.0") + " GB" : v.ToString("0") + " MB", true);
        }
        t.AppendLine().AppendLine(new string('-', 72)).AppendLine("Generado por TaskBar Monitor el " + to.ToString("d 'de' MMMM 'a las' HH:mm", es) + ".");

        string folder = Path.Combine(Paths.Data, "reportes");
        Directory.CreateDirectory(folder);
        foreach (var old in Directory.GetFiles(folder).Where(f => File.GetCreationTime(f) < DateTime.Now.AddDays(-30)))
            try { File.Delete(old); } catch { }
        string path = Path.Combine(folder, "reporte-" + to.ToString("yyyy-MM-dd-HHmm") + ".txt");
        File.WriteAllText(path, t.ToString(), new UTF8Encoding(true)); // con BOM: el Bloc de notas muestra bien los acentos
        return path;
    }

    static string Pad(string s, int width) { return s.PadLeft(width); }

    static string Hours(double h)
    {
        if (h < 1) return Math.Round(h * 60) + " min";
        int whole = (int)h, min = (int)Math.Round((h - whole) * 60);
        return whole + " h" + (min > 0 ? " " + min + " min" : "");
    }

    static void Table(StringBuilder t, List<Row> rows, Func<Row, List<KeyValuePair<string, double>>> top, Func<double, string> format, bool max)
    {
        var stats = rows.SelectMany(top).GroupBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new { Name = g.Key, Minutes = g.Count(), Value = max ? g.Max(p => p.Value) : g.Average(p => p.Value) })
            .OrderByDescending(s => s.Minutes).ThenByDescending(s => s.Value).Take(8).ToList();
        foreach (var s in stats)
            t.AppendLine("  " + s.Name.PadRight(28) + Hours(s.Minutes / 60.0).PadLeft(14) + "   " + format(s.Value).PadLeft(8));
    }
}
