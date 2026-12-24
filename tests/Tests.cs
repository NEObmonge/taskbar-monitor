using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;

// Pruebas de la lógica que no depende de la pantalla ni de la red. Se corren con .\build.ps1 -Test.
// No escriben en config.ini ni se conectan a nada: usan solo funciones que reciben todo por parámetro.
static class Tests
{
    static int run, failed;

    static void Check(string name, object expected, object actual)
    {
        run++;
        string e = Text(expected), a = Text(actual);
        if (e == a) return;
        failed++;
        Console.WriteLine("FALLA  " + name + "\n       se esperaba: " + e + "\n       salió:       " + a);
    }

    static string Text(object o)
    {
        var list = o as System.Collections.IEnumerable;
        return o == null ? "(nada)" : o is string || list == null ? Convert.ToString(o, CultureInfo.InvariantCulture) : string.Join(" ", list.Cast<object>().Select(Text));
    }

    static int Main()
    {
        foreach (var t in new Action[] { Recurrence, Zones, Links, JiraSearch, JiraSites, JiraKeep, Notices, GitStatus, GitRuns, Updates, Texts })
            try { t(); }
            catch (Exception ex) { failed++; Console.WriteLine("FALLA  " + t.Method.Name + ": " + ex); }
        Console.WriteLine(failed == 0 ? run + " pruebas, todas bien" : failed + " de " + run + " fallaron");
        return failed == 0 ? 0 : 1;
    }

    // Un evento sin zona (hora local), para que las pruebas den lo mismo en cualquier equipo.
    static List<Meeting> Series(string start, string rule, string from, string to, string extra = "")
    {
        return Calendar.Parse("BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:1\r\nSUMMARY:Prueba\r\nDTSTART" + start + "\r\nRRULE:" + rule + "\r\n" + extra + "END:VEVENT\r\nEND:VCALENDAR", D(from), D(to));
    }
    static DateTime D(string d) { return DateTime.ParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture); }
    static string Days(List<Meeting> list) { return string.Join(" ", list.Select(m => m.Start.ToString("MM-dd", CultureInfo.InvariantCulture))); }

    static void Recurrence()
    {
        Check("segundo martes", "01-13 02-10 03-10 04-14", Days(Series(":20260113T100000", "FREQ=MONTHLY;BYDAY=2TU", "2026-01-01", "2026-05-01")));
        Check("último viernes", "01-30 02-27 03-27", Days(Series(":20260130T100000", "FREQ=MONTHLY;BYDAY=-1FR", "2026-01-01", "2026-04-01")));
        Check("el 31 salta los meses cortos", "01-31 03-31 05-31", Days(Series(":20260131T100000", "FREQ=MONTHLY", "2026-01-01", "2026-06-30")));
        Check("último día del mes", "01-31 02-28 03-31", Days(Series(":20260131T100000", "FREQ=MONTHLY;BYMONTHDAY=-1", "2026-01-01", "2026-04-01")));
        Check("diario de lunes a viernes", "12-24 12-25 12-28", Days(Series(":20261224T100000", "FREQ=DAILY;BYDAY=MO,TU,WE,TH,FR", "2026-12-24", "2026-12-29")));
        Check("último día hábil", "01-30 02-27 03-31", Days(Series(":20260130T100000", "FREQ=MONTHLY;BYDAY=MO,TU,WE,TH,FR;BYSETPOS=-1", "2026-01-01", "2026-04-01")));
        Check("semanal, cada dos", "01-05 01-07 01-19 01-21", Days(Series(":20260105T100000", "FREQ=WEEKLY;INTERVAL=2;BYDAY=MO,WE", "2026-01-01", "2026-01-31")));
        Check("con cantidad", "01-05 01-12 01-19", Days(Series(":20260105T100000", "FREQ=WEEKLY;COUNT=3", "2026-01-01", "2026-12-31")));
        Check("hasta una fecha", "01-05 01-12", Days(Series(":20260105T100000", "FREQ=WEEKLY;UNTIL=20260112", "2026-01-01", "2026-12-31")));
        Check("anual, 29 de febrero", "02-29", Days(Series(":20240229T100000", "FREQ=YEARLY", "2025-01-01", "2028-12-31")));
        Check("anual, cuarto jueves de noviembre", "11-26", Days(Series(":20251127T100000", "FREQ=YEARLY;BYMONTH=11;BYDAY=4TH", "2026-01-01", "2026-12-31")));
        Check("fecha quitada", "01-05 01-19", Days(Series(":20260105T100000", "FREQ=WEEKLY;COUNT=3", "2026-01-01", "2026-12-31", "EXDATE:20260112T100000\r\n")));
        Check("todo el día", "01-05 01-06", Days(Series(";VALUE=DATE:20260105", "FREQ=DAILY;COUNT=2", "2026-01-01", "2026-12-31")));
        Check("un evento roto no deja sin los demás", 1, Calendar.Parse("BEGIN:VEVENT\nUID:a\nDTSTART:20260105T100000\nRRULE:FREQ=DAILY;INTERVAL=2147483647\nEND:VEVENT\nBEGIN:VEVENT\nUID:b\nDTSTART:20260106T100000\nEND:VEVENT", D("2026-01-06"), D("2026-02-01")).Count);
    }

    // Las 10 de Nueva York siguen siendo las 10 de allá cuando cambia la hora.
    static void Zones()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
        var list = Series(";TZID=America/New_York:20260302T100000", "FREQ=WEEKLY;COUNT=3", "2026-03-01", "2026-04-01", "EXDATE;TZID=America/New_York:20260316T100000\r\n");
        Check("hora de la reunión en su zona", "03-02 10:00 03-09 10:00", list.Select(m => TimeZoneInfo.ConvertTime(m.Start, TimeZoneInfo.Local, zone).ToString("MM-dd HH:mm", CultureInfo.InvariantCulture)));
    }

    static void Links()
    {
        Check("zoom", "https://us02web.zoom.us/j/1", Calendar.VideoLink("Entrar: https://us02web.zoom.us/j/1 gracias"));
        Check("zoom falso", "", Calendar.VideoLink("https://evilzoom.us/j/1"));
        Check("meet", "https://meet.google.com/abc-defg-hij", Calendar.VideoLink("https://meet.google.com/abc-defg-hij"));
        Check("página web", true, Native.IsWeb("https://neotecnologias.com"));
        Check("programa", false, Native.IsWeb(@"C:\Windows\notepad.exe"));
        Check("carpeta de red", false, Native.IsWeb(@"\\servidor\carpeta\a.exe"));
    }

    static JiraIssue Issue(string key, string summary, int priority = 2, double? attention = null)
    {
        return new JiraIssue { Key = key, Summary = summary, Status = "Pendiente", PriorityRank = priority, Attention = attention, Updated = new DateTime(2026, 1, 1) };
    }

    static void JiraSearch()
    {
        var i = Issue("NEO-12345", "Revisión del reporte de un cliente");
        Check("sin tildes", true, Jira.Matches(i, "revision CLIENTE"));
        Check("por número", true, Jira.Matches(i, "12345"));
        Check("falta una palabra", false, Jira.Matches(i, "revision proveedor"));
        var list = new List<JiraIssue> { Issue("NEO-9", "a", 1, 3), Issue("NEO-10", "b", 0), Issue("NEO-2", "c", 2, -1) };
        Check("orden de atención: sin dato al final", "NEO-2 NEO-9 NEO-10", Jira.Sorted(list, "rank", true).Select(x => x.Key));
        Check("prioridad", "NEO-10 NEO-9 NEO-2", Jira.Sorted(list, "priority", false).Select(x => x.Key));
        Check("clave por número", "NEO-2 NEO-9 NEO-10", Jira.Sorted(list, "key", true).Select(x => x.Key));
        Check("manual: los nuevos primero", "NEO-9 NEO-2 NEO-10", MonitorForm.ManualOrder(list, new List<string> { "NEO-2", "NEO-10" }).Select(x => x.Key));
    }

    static void JiraSites()
    {
        Check("solo el nombre", "https://empresa.atlassian.net", Jira.Normalize("empresa"));
        Check("con página", "https://empresa.atlassian.net", Jira.Normalize("http://empresa.atlassian.net/jira/software"));
        Check("Jira Cloud", true, Jira.IsCloud("https://empresa.atlassian.net"));
        Check("sin cifrar", false, Jira.IsCloud("http://empresa.atlassian.net"));
        Check("a medio escribir", false, Jira.IsCloud(Jira.Normalize("empresa.at")));
        Check("disfrazado", false, Jira.IsCloud("https://empresa.atlassian.net.evil.example"));
        Check("con usuario", false, Jira.IsCloud("https://x@empresa.atlassian.net"));
        string error = "";
        try { Jira.Myself("https://evil.example", "a", "b"); } catch (InvalidOperationException ex) { error = ex.Message; }
        Check("no manda el token a otro sitio", true, error.StartsWith("El sitio debe ser de Jira Cloud"));
    }

    static void JiraKeep()
    {
        var before = new JiraInfo { Site = "s", Email = "e", Loaded = true, Issues = new List<JiraIssue> { Issue("NEO-1", "a") } };
        Check("sin conexión: quedan los tickets", 1, Jira.Keep(new JiraInfo { Site = "s", Email = "e", Error = "Sin conexión" }, before).Issues.Count);
        Check("otra cuenta: no", 0, Jira.Keep(new JiraInfo { Site = "s", Email = "otro", Error = "Sin conexión" }, before).Issues.Count);
        Check("token rechazado: no", 0, Jira.Keep(new JiraInfo { Site = "s", Email = "e", Error = "x", Denied = true }, before).Issues.Count);
    }

    static void Notices()
    {
        var at = new DateTime(2026, 1, 5, 10, 0, 0);
        Func<Meeting> meeting = () => new Meeting { Id = "1", Title = "a", Start = at, End = at.AddHours(1), Reminders = new List<int> { 10 } };
        Func<Meeting, double, HashSet<string>, int> due = (m, minutes, done) => Reminders.Due(new[] { m }, at.AddMinutes(minutes), done).Count;
        var seen = new HashSet<string>();
        Check("antes de tiempo", 0, due(meeting(), -11, seen));
        Check("10 minutos antes", 1, due(meeting(), -10, seen));
        Check("una sola vez", 0, due(meeting(), -9, seen));
        Check("al empezar", 1, due(meeting(), 0, seen));
        Check("tarde", 0, due(meeting(), 6, new HashSet<string>()));
        var zero = meeting(); zero.End = zero.Start;
        Check("sin duración", 1, due(zero, 0, new HashSet<string>()));
        var no = meeting(); no.Answer = "declined";
        Check("rechazada", 0, due(no, 0, new HashSet<string>()));
        float tip;
        var screen = new Rectangle(0, 0, 1920, 1080);
        var r = Reminders.Place(new Rectangle(5, 1040, 16, 40), Native.ABE_BOTTOM, new Size(380, 64), screen, 1, out tip);
        Check("la tarjeta no se sale de la pantalla", true, screen.Contains(r));
    }

    static void GitStatus()
    {
        Func<string, RepoInfo> read = text => { var i = new RepoInfo(); i.ParseStatus(text); return i; };
        var r = read("## NEO-123...origin/NEO-123 [ahead 2, behind 1]\n M a.cs\n?? b.cs\n D c.cs\nA  d.cs\n");
        Check("rama y cambios", "NEO-123 4 1 1 1 1 2 1", new object[] { r.Branch, r.Changes, r.Modified, r.Untracked, r.Deleted, r.Added, r.Ahead, r.Behind });
        Check("rama sin remoto", "arreglo/uno.dos", read("## arreglo/uno.dos\n").Branch);
        Check("sin commits", "main", read("## No commits yet on main\n").Branch);
        Check("sin rama", "", read("## HEAD (no branch)\n").Branch);
    }

    static void GitRuns()
    {
        string error, here = Path.GetTempPath();
        Check("git responde", true, GitRepos.Run(here, "--version", 10000, out error).StartsWith("git version"));
        GitRepos.Run(here, "comando-que-no-existe", 10000, out error);
        Check("git explica el error", true, error != "");
        bool late = false;
        try { GitRepos.Run(here, "-c alias.lento=\"!sleep 3\" lento", 500, out error); } catch (TimeoutException) { late = true; }
        Check("git colgado no deja esperando", true, late);
    }

    static void Updates()
    {
        string exe = typeof(Tests).Assembly.Location, version = Updater.CurrentText, problem = "";
        Func<string, long, string, string> verify = (v, size, digest) => { try { Updater.Verify(exe, v, size, digest); return ""; } catch (InvalidDataException ex) { return ex.Message; } };
        long real = new FileInfo(exe).Length;
        Check("versión correcta", problem, verify(version, real, ""));
        Check("otra versión adentro", "La actualización no trae la versión 9.9.9", verify("9.9.9", real, ""));
        Check("incompleta", "La actualización llegó incompleta", verify(version, real + 1, ""));
        Check("otro contenido", "La actualización no coincide con la publicada", verify(version, real, "sha256:00"));
    }

    static void Texts()
    {
        Check("falta poco", "5 min", Fmt.Until(TimeSpan.FromMinutes(4.2)));
        Check("más de una hora", "1 h 5 min", Fmt.Until(TimeSpan.FromMinutes(65)));
        Check("texto largo", "abc…", Fmt.Cut("abcdef", 4));
        Check("pestaña de Jira", "[NEO-1]", BrowserTabs.HintFor("https://x.atlassian.net/browse/NEO-1"));
    }
}
