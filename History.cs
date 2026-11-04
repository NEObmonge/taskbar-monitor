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

    // Arma el reporte de las últimas 24 horas como una página HTML y devuelve su ruta.
    public static string Report(double ramTotalGb)
    {
        var to = DateTime.Now;
        var from = to.AddHours(-24);
        var rows = Load(from);
        var es = new CultureInfo("es-ES");
        var html = new StringBuilder();
        html.Append("<!doctype html><html lang=\"es\"><head><meta charset=\"utf-8\"><title>Reporte de CPU y memoria</title><style>")
            .Append(":root{color-scheme:light dark;--bg:#f3f3f3;--card:#fbfbfb;--fg:#1a1a1a;--muted:#6b6b6b;--line:#e5e5e5;--cpu:#378add;--ram:#ef9f27}")
            .Append("@media(prefers-color-scheme:dark){:root{--bg:#202020;--card:#2b2b2b;--fg:#f3f3f3;--muted:#a0a0a0;--line:#3a3a3a}}")
            .Append("body{margin:0;background:var(--bg);color:var(--fg);font:14px 'Segoe UI Variable Text','Segoe UI',sans-serif}")
            .Append("main{max-width:980px;margin:0 auto;padding:32px 16px}h1{font:600 28px 'Segoe UI Variable Display','Segoe UI',sans-serif;margin:0 0 4px}")
            .Append(".sub{color:var(--muted);margin-bottom:24px}.card{background:var(--card);border:1px solid var(--line);border-radius:8px;padding:20px;margin-bottom:16px}")
            .Append("h2{font-size:16px;margin:0 0 12px}.stats{display:flex;gap:32px;flex-wrap:wrap;margin-bottom:12px}.stat b{display:block;font-size:22px}")
            .Append(".stat span{color:var(--muted);font-size:12px}svg{width:100%;height:auto;display:block}table{width:100%;border-collapse:collapse}")
            .Append("td,th{text-align:left;padding:6px 8px;border-bottom:1px solid var(--line)}th{color:var(--muted);font-weight:600;font-size:12px}td.n,th.n{text-align:right;font-variant-numeric:tabular-nums}")
            .Append("</style></head><body><main>");
        html.Append("<h1>CPU y memoria · últimas 24 horas</h1><div class=\"sub\">")
            .Append(Esc(Environment.MachineName)).Append(" · del ").Append(from.ToString("ddd d MMM HH:mm", es)).Append(" al ").Append(to.ToString("ddd d MMM HH:mm", es)).Append("</div>");

        if (rows.Count == 0)
        {
            html.Append("<div class=\"card\">Todavía no hay historial. TaskBar Monitor guarda un registro por minuto mientras está abierto; vuelve a generar el reporte en un rato.</div>");
        }
        else
        {
            double covered = rows.Count / 60.0;
            if (covered < 23.5)
                html.Append("<div class=\"card\">Hay datos de ").Append(Hours(covered)).Append(" de las últimas 24 horas: solo se registra mientras la app está abierta y el equipo encendido.</div>");

            var peakCpu = rows.OrderByDescending(r => r.CpuMax).First();
            var peakRam = rows.OrderByDescending(r => r.Ram).First();
            int hot = rows.Count(r => r.Cpu >= 90);
            html.Append("<div class=\"card\"><h2>CPU</h2><div class=\"stats\">")
                .Append(Stat(rows.Average(r => r.Cpu).ToString("0") + "%", "promedio"))
                .Append(Stat(peakCpu.CpuMax.ToString("0") + "%", "máximo, a las " + peakCpu.Time.ToString("HH:mm")))
                .Append(Stat(Hours(hot / 60.0), "sobre 90%"))
                .Append("</div>").Append(Chart(rows, from, to, r => r.Cpu, "var(--cpu)")).Append("</div>");
            html.Append("<div class=\"card\"><h2>Memoria</h2><div class=\"stats\">")
                .Append(Stat(rows.Average(r => r.Ram).ToString("0") + "%", "promedio"))
                .Append(Stat(peakRam.Ram.ToString("0") + "%", "máximo, a las " + peakRam.Time.ToString("HH:mm") + " (" + peakRam.RamGb.ToString("0.0") + " de " + ramTotalGb.ToString("0.0") + " GB)"))
                .Append("</div>").Append(Chart(rows, from, to, r => r.Ram, "var(--ram)")).Append("</div>");

            html.Append("<div class=\"card\"><h2>Procesos que más CPU usaron</h2>")
                .Append(Table(rows, r => r.TopCpu, "CPU promedio cuando estuvo arriba", v => v.ToString("0.0") + "%")).Append("</div>");
            html.Append("<div class=\"card\"><h2>Procesos que más memoria usaron</h2>")
                .Append(Table(rows, r => r.TopMem, "Memoria máxima", v => v >= 1024 ? (v / 1024).ToString("0.0") + " GB" : v.ToString("0") + " MB", true)).Append("</div>");
        }
        html.Append("<div class=\"sub\">Generado por TaskBar Monitor el ").Append(to.ToString("d 'de' MMMM 'a las' HH:mm", es)).Append(".</div></main></body></html>");

        string folder = Path.Combine(Paths.Data, "reportes");
        Directory.CreateDirectory(folder);
        foreach (var old in Directory.GetFiles(folder, "*.html").Where(f => File.GetCreationTime(f) < DateTime.Now.AddDays(-30)))
            try { File.Delete(old); } catch { }
        string path = Path.Combine(folder, "reporte-" + to.ToString("yyyy-MM-dd-HHmm") + ".html");
        File.WriteAllText(path, html.ToString(), Encoding.UTF8);
        return path;
    }

    static string Hours(double h)
    {
        if (h < 1) return Math.Round(h * 60) + " min";
        int whole = (int)h, min = (int)Math.Round((h - whole) * 60);
        return whole + " h" + (min > 0 ? " " + min + " min" : "");
    }

    static string Stat(string value, string label) { return "<div class=\"stat\"><b>" + Esc(value) + "</b><span>" + Esc(label) + "</span></div>"; }

    // Gráfico de línea de 0 a 100% con marcas cada 3 horas; los huecos sin datos quedan vacíos.
    static string Chart(List<Row> rows, DateTime from, DateTime to, Func<Row, double> value, string color)
    {
        const double W = 940, H = 180, left = 36, bottom = 22;
        double span = (to - from).TotalMinutes;
        Func<DateTime, double> x = t => left + (t - from).TotalMinutes / span * (W - left - 4);
        Func<double, double> y = v => 6 + (100 - Math.Max(0, Math.Min(100, v))) / 100 * (H - bottom - 6);
        var sb = new StringBuilder("<svg viewBox=\"0 0 " + W + " " + H + "\" role=\"img\">");
        foreach (var level in new[] { 0, 50, 100 })
            sb.Append("<line x1=\"" + left + "\" x2=\"" + W + "\" y1=\"" + F(y(level)) + "\" y2=\"" + F(y(level)) + "\" stroke=\"var(--line)\"/>")
              .Append("<text x=\"0\" y=\"" + F(y(level) + 4) + "\" font-size=\"11\" fill=\"var(--muted)\">" + level + "%</text>");
        for (var t = new DateTime(from.Year, from.Month, from.Day, from.Hour - from.Hour % 3, 0, 0).AddHours(3); t < to; t = t.AddHours(3))
            sb.Append("<text x=\"" + F(x(t)) + "\" y=\"" + (H - 4) + "\" font-size=\"11\" fill=\"var(--muted)\" text-anchor=\"middle\">" + t.ToString("HH:mm") + "</text>");
        var segment = new List<string>();
        DateTime last = DateTime.MinValue;
        Action flush = () =>
        {
            if (segment.Count > 1) sb.Append("<polyline fill=\"none\" stroke=\"" + color + "\" stroke-width=\"1.5\" stroke-linejoin=\"round\" points=\"" + string.Join(" ", segment) + "\"/>");
            segment.Clear();
        };
        foreach (var r in rows.OrderBy(r => r.Time))
        {
            if (last != DateTime.MinValue && (r.Time - last).TotalMinutes > 3) flush();
            segment.Add(F(x(r.Time)) + "," + F(y(value(r))));
            last = r.Time;
        }
        flush();
        return sb.Append("</svg>").ToString();
    }

    // Por proceso: cuántos minutos estuvo entre los 3 primeros y su valor (promedio o máximo).
    static string Table(List<Row> rows, Func<Row, List<KeyValuePair<string, double>>> top, string valueTitle, Func<double, string> format, bool max = false)
    {
        var stats = rows.SelectMany(top).GroupBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new { Name = g.Key, Minutes = g.Count(), Value = max ? g.Max(p => p.Value) : g.Average(p => p.Value) })
            .OrderByDescending(s => s.Minutes).ThenByDescending(s => s.Value).Take(8).ToList();
        var sb = new StringBuilder("<table><tr><th>Proceso</th><th class=\"n\">Tiempo entre los 3 primeros</th><th class=\"n\">" + Esc(valueTitle) + "</th></tr>");
        foreach (var s in stats)
            sb.Append("<tr><td>" + Esc(s.Name) + "</td><td class=\"n\">" + Hours(s.Minutes / 60.0) + "</td><td class=\"n\">" + format(s.Value) + "</td></tr>");
        return sb.Append("</table>").ToString();
    }

    static string F(double v) { return v.ToString("0.#", Inv); }
    static string Esc(string s) { return System.Net.WebUtility.HtmlEncode(s); }
}
