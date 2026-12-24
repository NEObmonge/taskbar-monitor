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

class Person
{
    public string Name, Email, Answer; // Answer: como en Meeting
    public bool Organizer, Me;
}

class Meeting
{
    public DateTime Start, End; // hora local; en las de todo el día, End es el día siguiente al último
    public string Title, Link;
    public string Id = "", Series = "";     // Series: la que se repite, si es parte de una
    public string Place = "", EventUrl = ""; // dónde es y su página en Google Calendar
    public string Answer = "", Me = "";     // tu respuesta (needsAction, accepted, tentative o declined) y tu correo en la invitación; vacío si no es una invitación
    public bool AllDay;
    public List<Person> People = new List<Person>(); // los invitados, sin las salas
    public List<int> Reminders = new List<int>();    // minutos antes de empezar

    public bool Declined { get { return Answer == "declined"; } }
    public bool Whole { get { return AllDay || (End - Start).TotalHours >= 24; } } // va en "Todo el día"

    // Si ocupa algo de ese día.
    public bool On(DateTime date) { return Start.Date == date || (Start < date && End > date); }
}

static class Calendar
{
    class Prop
    {
        public string Name, Value;
        public Dictionary<string, string> Params = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public string Param(string key) { string v; return Params.TryGetValue(key, out v) ? v.Trim('"') : ""; }

        public static Prop Parse(string line)
        {
            bool quoted = false;
            for (int i = 0; i < line.Length; i++)
            {
                if (line[i] == '"') quoted = !quoted;
                else if (line[i] == ':' && !quoted)
                {
                    var p = new Prop { Value = line.Substring(i + 1) };
                    var parts = line.Substring(0, i).Split(';');
                    p.Name = parts[0].ToUpperInvariant();
                    foreach (var part in parts.Skip(1))
                    {
                        int eq = part.IndexOf('=');
                        if (eq > 0) p.Params[part.Substring(0, eq)] = part.Substring(eq + 1);
                    }
                    return p;
                }
            }
            return null;
        }
    }

    // Google usa zonas IANA; .NET Framework solo conoce las de Windows.
    static readonly Dictionary<string, string> Zones = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        { "America/Costa_Rica", "Central America Standard Time" }, { "America/Guatemala", "Central America Standard Time" },
        { "America/El_Salvador", "Central America Standard Time" }, { "America/Tegucigalpa", "Central America Standard Time" },
        { "America/Managua", "Central America Standard Time" }, { "America/Mexico_City", "Central Standard Time (Mexico)" },
        { "America/Panama", "SA Pacific Standard Time" }, { "America/Bogota", "SA Pacific Standard Time" },
        { "America/Lima", "SA Pacific Standard Time" }, { "America/New_York", "Eastern Standard Time" },
        { "America/Chicago", "Central Standard Time" }, { "America/Denver", "Mountain Standard Time" },
        { "America/Los_Angeles", "Pacific Standard Time" }, { "America/Santiago", "Pacific SA Standard Time" },
        { "America/Argentina/Buenos_Aires", "Argentina Standard Time" }, { "America/Sao_Paulo", "E. South America Standard Time" },
        { "Europe/Madrid", "Romance Standard Time" }, { "Europe/London", "GMT Standard Time" }, { "UTC", "UTC" }, { "Etc/UTC", "UTC" }
    };

    public static string Normalize(string url)
    {
        url = url.Trim();
        return url.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase) ? "https://" + url.Substring(9) : url;
    }

    static string lastUrl, lastIcs;

    // La dirección iCal siempre devuelve el calendario completo: se guarda para los meses que se pidan después.
    public static List<Meeting> Fetch(string url, DateTime from, DateTime to, bool fresh)
    {
        string ics = lastIcs;
        if (fresh || ics == null || lastUrl != url)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            using (var wc = new WebClient { Encoding = Encoding.UTF8 }) ics = wc.DownloadString(url);
            if (!ics.Contains("BEGIN:VCALENDAR")) throw new InvalidDataException("La dirección no devuelve un calendario iCal");
            lastIcs = ics; lastUrl = url;
        }
        return Parse(ics, from, to);
    }

    public static List<Meeting> Parse(string ics, DateTime from, DateTime to)
    {
        var lines = new List<string>();
        foreach (var raw in ics.Replace("\r\n", "\n").Split('\n'))
        {
            if ((raw.StartsWith(" ") || raw.StartsWith("\t")) && lines.Count > 0) lines[lines.Count - 1] += raw.Substring(1);
            else lines.Add(raw);
        }

        string owner = "";
        var events = new List<Dictionary<string, List<Prop>>>();
        Dictionary<string, List<Prop>> cur = null;
        foreach (var line in lines)
        {
            if (line == "BEGIN:VEVENT") { cur = new Dictionary<string, List<Prop>>(); continue; }
            if (line == "END:VEVENT") { if (cur != null) events.Add(cur); cur = null; continue; }
            var p = Prop.Parse(line);
            if (p == null) continue;
            if (cur == null) { if (p.Name == "X-WR-CALNAME") owner = p.Value.ToLowerInvariant(); continue; }
            if (!cur.ContainsKey(p.Name)) cur[p.Name] = new List<Prop>();
            cur[p.Name].Add(p);
        }

        // Ocurrencias de una serie que se movieron o cambiaron: vienen como eventos aparte con RECURRENCE-ID.
        var overridden = new HashSet<string>();
        foreach (var ev in events.Where(e => e.ContainsKey("RECURRENCE-ID")))
        {
            bool allDay;
            var rid = ParseDate(ev["RECURRENCE-ID"][0], out allDay);
            if (rid != null) overridden.Add(Get(ev, "UID") + "|" + Key(rid.Value));
        }

        var result = new List<Meeting>();
        foreach (var ev in events)
            try { AddEvent(ev, owner, overridden, from, to, result); }
            catch (Exception ex) { Program.Log("Calendario: evento que no se pudo leer (" + ex.GetType().Name + ")"); } // uno mal escrito no deja sin los demás
        return result.OrderBy(m => m.Start).ToList();
    }

    static void AddEvent(Dictionary<string, List<Prop>> ev, string owner, HashSet<string> overridden, DateTime from, DateTime to, List<Meeting> result)
    {
        if (Get(ev, "STATUS").ToUpperInvariant() == "CANCELLED" || !ev.ContainsKey("DTSTART")) return;
        bool allDay, endAllDay;
        var start = ParseDate(ev["DTSTART"][0], out allDay);
        if (start == null) return;
        var endProp = ev.ContainsKey("DTEND") ? ParseDate(ev["DTEND"][0], out endAllDay) : null;
        var length = (endProp ?? start.Value.AddMinutes(allDay ? 1440 : 30)) - start.Value;
        string title = Unescape(Get(ev, "SUMMARY")), link = FindLink(ev), uid = Get(ev, "UID"), place = PlaceName(Unescape(Get(ev, "LOCATION"))), answer = Answer(ev, owner);
        var people = People(ev, owner);
        var reminders = Alarms(ev);
        if (title == "") title = "(Sin título)";
        Func<DateTime, Meeting> make = at => new Meeting { Id = uid + "|" + Key(at), Start = at, End = at + length, Title = title, Link = link, Place = place, Answer = answer, AllDay = allDay, People = people, Reminders = reminders };

        string rrule = Get(ev, "RRULE");
        if (rrule == "" || ev.ContainsKey("RECURRENCE-ID"))
        {
            if (start.Value + length > from && start.Value < to)
                result.Add(make(start.Value));
            return;
        }

        var excluded = new HashSet<string>();
        if (ev.ContainsKey("EXDATE"))
            foreach (var ex in ev["EXDATE"])
                foreach (var v in ex.Value.Split(','))
                {
                    bool exAllDay;
                    var d = ParseDate(new Prop { Name = "EXDATE", Value = v, Params = ex.Params }, out exAllDay);
                    if (d != null) excluded.Add(Key(d.Value));
                }

        // La serie se arma en la zona de la reunión y cada fecha se pasa a la hora local: así sigue sus cambios de horario.
        TimeZoneInfo zone;
        var own = ParseOwn(ev["DTSTART"][0], out allDay, out zone).Value;
        foreach (var at in Expand(own, rrule, from.AddDays(-2), to.AddDays(2), length, zone))
        {
            var occ = ToLocal(at, zone);
            if (occ + length <= from || occ >= to || excluded.Contains(Key(occ)) || overridden.Contains(uid + "|" + Key(occ))) continue;
            result.Add(make(occ));
        }
    }

    static readonly string[] WeekDays = { "SU", "MO", "TU", "WE", "TH", "FR", "SA" };

    // Las fechas de una regla de repetición (RRULE), en la zona de la reunión.
    static IEnumerable<DateTime> Expand(DateTime start, string rrule, DateTime from, DateTime to, TimeSpan length, TimeZoneInfo zone)
    {
        var r = new Dictionary<string, string>();
        foreach (var part in rrule.Split(';').Select(x => x.Split('=')).Where(x => x.Length == 2)) r[part[0].ToUpperInvariant()] = part[1].ToUpperInvariant();
        Func<string, string> rule = name => r.ContainsKey(name) ? r[name] : "";
        Func<string, List<int>> numbers = name => rule(name).Split(',').Where(x => x != "").Select(x => int.Parse(x, CultureInfo.InvariantCulture)).ToList();
        string freq = rule("FREQ");
        int interval, count;
        if (!int.TryParse(rule("INTERVAL"), out interval) || interval < 1) interval = 1;
        interval = Math.Min(interval, 10000); // más que eso no vuelve a caer en ningún calendario y se saldría de las fechas posibles
        if (!int.TryParse(rule("COUNT"), out count)) count = int.MaxValue;
        var until = DateTime.MaxValue;
        if (rule("UNTIL") != "")
        {
            bool day;
            TimeZoneInfo utc;
            var u = ParseOwn(new Prop { Name = "UNTIL", Value = rule("UNTIL") }, out day, out utc);
            if (u != null) until = day ? u.Value.AddDays(1).AddTicks(-1) : utc != null ? TimeZoneInfo.ConvertTime(u.Value, utc, zone ?? TimeZoneInfo.Local) : u.Value;
        }
        // Cada día con su número: "2TU" es el segundo martes, "-1FR" el último viernes, "MO" todos los lunes (0).
        var days = new List<KeyValuePair<int, DayOfWeek>>();
        foreach (Match d in Regex.Matches(rule("BYDAY"), @"([+-]?\d+)?(SU|MO|TU|WE|TH|FR|SA)"))
            days.Add(new KeyValuePair<int, DayOfWeek>(d.Groups[1].Success ? int.Parse(d.Groups[1].Value, CultureInfo.InvariantCulture) : 0, (DayOfWeek)Array.IndexOf(WeekDays, d.Groups[2].Value)));
        List<int> monthDays = numbers("BYMONTHDAY"), months = numbers("BYMONTH"), positions = numbers("BYSETPOS");
        int firstDay = Math.Max(0, Array.IndexOf(WeekDays, rule("WKST") == "" ? "MO" : rule("WKST")));
        var week = start.Date.AddDays(-(((int)start.DayOfWeek - firstDay + 7) % 7));

        int n = 0;
        for (int k = 0; k < 20000; k++)
        {
            DateTime period; // dónde empieza este día, semana, mes o año
            List<DateTime> batch;
            if (freq == "DAILY")
            {
                period = start.Date.AddDays((double)k * interval);
                bool fits = (days.Count == 0 || days.Any(d => d.Value == period.DayOfWeek)) && (monthDays.Count == 0 || OnMonthDay(period, monthDays));
                batch = fits ? new List<DateTime> { period } : new List<DateTime>();
            }
            else if (freq == "WEEKLY")
            {
                period = week.AddDays(7.0 * k * interval);
                batch = (days.Count == 0 ? new List<DayOfWeek> { start.DayOfWeek } : days.Select(d => d.Value)).Select(d => period.AddDays(((int)d - firstDay + 7) % 7)).ToList();
            }
            else if (freq == "MONTHLY")
            {
                period = new DateTime(start.Year, start.Month, 1).AddMonths(k * interval);
                batch = InMonth(period, start.Day, days, monthDays);
            }
            else if (freq == "YEARLY")
            {
                period = new DateTime(start.Year, 1, 1).AddYears(k * interval);
                batch = (months.Count == 0 ? new List<int> { start.Month } : months).SelectMany(m => InMonth(new DateTime(period.Year, m, 1), start.Day, days, monthDays)).ToList();
            }
            else yield break;
            if (period > to || period > until) yield break;

            batch = batch.Where(d => months.Count == 0 || months.Contains(d.Month)).Distinct().OrderBy(d => d).ToList();
            if (positions.Count > 0)
            {
                var all = batch;
                batch = positions.Select(x => x > 0 ? x - 1 : all.Count + x).Where(x => x >= 0 && x < all.Count).Distinct().OrderBy(x => x).Select(x => all[x]).ToList();
            }
            foreach (var occ in batch.Select(d => d + start.TimeOfDay))
            {
                if (occ < start) continue;
                if (occ > until || n >= count || occ >= to) yield break;
                n++;
                if (occ + length > from) yield return occ;
            }
        }
    }

    static bool OnMonthDay(DateTime day, List<int> monthDays)
    {
        int size = DateTime.DaysInMonth(day.Year, day.Month);
        return monthDays.Any(x => (x > 0 ? x : size + 1 + x) == day.Day);
    }

    // Los días de un mes que pide la regla; un día que ese mes no tiene (el 31 de abril) se salta.
    static List<DateTime> InMonth(DateTime month, int startDay, List<KeyValuePair<int, DayOfWeek>> days, List<int> monthDays)
    {
        var all = Enumerable.Range(0, DateTime.DaysInMonth(month.Year, month.Month)).Select(x => month.AddDays(x)).ToList();
        if (days.Count == 0) return all.Where(d => monthDays.Count == 0 ? d.Day == startDay : OnMonthDay(d, monthDays)).ToList();
        return all.Where(d => (monthDays.Count == 0 || OnMonthDay(d, monthDays))
            && days.Any(x => x.Value == d.DayOfWeek && (x.Key == 0 || x.Key == (d.Day + 6) / 7 || x.Key == -((all.Count - d.Day) / 7 + 1)))).ToList();
    }

    // La fecha en la hora local.
    static DateTime? ParseDate(Prop p, out bool allDay)
    {
        TimeZoneInfo zone;
        var own = ParseOwn(p, out allDay, out zone);
        return own == null ? null : (DateTime?)ToLocal(own.Value, zone);
    }

    // La fecha como está escrita y su zona (null: ya es la hora local).
    static DateTime? ParseOwn(Prop p, out bool allDay, out TimeZoneInfo zone)
    {
        string v = p.Value.Trim();
        zone = null;
        allDay = p.Param("VALUE").ToUpperInvariant() == "DATE" || v.Length == 8;
        DateTime dt;
        if (allDay)
            return DateTime.TryParseExact(v.Substring(0, Math.Min(8, v.Length)), "yyyyMMdd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out dt) ? dt : (DateTime?)null;
        if (!DateTime.TryParseExact(v.TrimEnd('Z'), "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out dt)) return null;
        string id = p.Param("TZID").Trim('"'), known;
        if (v.EndsWith("Z")) zone = TimeZoneInfo.Utc;
        else if (id != "")
            try { zone = TimeZoneInfo.FindSystemTimeZoneById(Zones.TryGetValue(id, out known) ? known : id); }
            catch { } // zona desconocida: se toma como hora local
        return dt;
    }

    static DateTime ToLocal(DateTime own, TimeZoneInfo zone)
    {
        if (zone == null) return own;
        if (zone.IsInvalidTime(own)) own = own.AddHours(1); // la hora que se salta al adelantar el reloj
        return TimeZoneInfo.ConvertTime(own, zone, TimeZoneInfo.Local);
    }

    static string Answer(Dictionary<string, List<Prop>> ev, string owner)
    {
        if (!owner.Contains("@") || !ev.ContainsKey("ATTENDEE")) return "";
        var me = ev["ATTENDEE"].FirstOrDefault(a => a.Value.ToLowerInvariant().Contains(owner));
        return me == null ? "" : AnswerOf(me);
    }

    static string AnswerOf(Prop attendee)
    {
        switch (attendee.Param("PARTSTAT").ToUpperInvariant())
        {
            case "DECLINED": return "declined";
            case "TENTATIVE": return "tentative";
            case "ACCEPTED": return "accepted";
            case "NEEDS-ACTION": return "needsAction";
            default: return "";
        }
    }

    // Los recordatorios (VALARM) que se muestran; los que mandan un correo no cuentan.
    static List<int> Alarms(Dictionary<string, List<Prop>> ev)
    {
        var list = new List<int>();
        if (!ev.ContainsKey("TRIGGER") || !ev.ContainsKey("ACTION")) return list;
        foreach (var a in ev["TRIGGER"].Zip(ev["ACTION"], (t, k) => new { Trigger = t, Kind = k.Value }))
        {
            if (a.Kind.ToUpperInvariant() == "EMAIL" || a.Trigger.Param("RELATED").ToUpperInvariant() == "END" || !a.Trigger.Value.StartsWith("-P")) continue;
            try { list.Add((int)-System.Xml.XmlConvert.ToTimeSpan(a.Trigger.Value).TotalMinutes); } catch (FormatException) { } // por ejemplo, una fecha fija
        }
        return list;
    }

    static List<Person> People(Dictionary<string, List<Prop>> ev, string owner)
    {
        if (!ev.ContainsKey("ATTENDEE")) return new List<Person>();
        Func<string, string> mail = v => v.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ? v.Substring(7) : v;
        string organizer = mail(Get(ev, "ORGANIZER"));
        return ev["ATTENDEE"].Where(a => a.Param("CUTYPE").ToUpperInvariant() != "RESOURCE" && a.Param("CUTYPE").ToUpperInvariant() != "ROOM").Select(a => new Person
        {
            Name = a.Param("CN"), Email = mail(a.Value), Answer = AnswerOf(a),
            Organizer = organizer != "" && mail(a.Value).Equals(organizer, StringComparison.OrdinalIgnoreCase), Me = owner.Contains("@") && mail(a.Value).Equals(owner, StringComparison.OrdinalIgnoreCase)
        }).ToList();
    }

    // Muchas veces el lugar es el enlace de la videollamada: eso no es una sala.
    public static string PlaceName(string location) { return location.Contains("://") ? "" : location.Trim(); }

    static string FindLink(Dictionary<string, List<Prop>> ev)
    {
        string conf = Get(ev, "X-GOOGLE-CONFERENCE");
        if (conf.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return conf;
        return VideoLink(Get(ev, "DESCRIPTION") + " " + Get(ev, "LOCATION"));
    }

    public static string VideoLink(string text)
    {
        var m = Regex.Match(text, @"https://(meet\.google\.com/[a-z\-]+|(?:[\w\-]+\.)*zoom\.us/[^\s\\<>""]+|teams\.microsoft\.com/[^\s\\<>""]+)", RegexOptions.IgnoreCase);
        return m.Success ? m.Value : "";
    }

    static string Get(Dictionary<string, List<Prop>> ev, string name)
    {
        return ev.ContainsKey(name) ? ev[name][0].Value : "";
    }

    static string Unescape(string s)
    {
        return s.Replace("\\n", " ").Replace("\\N", " ").Replace("\\,", ",").Replace("\\;", ";").Replace("\\\\", "\\");
    }

    static string Key(DateTime d) { return d.ToString("yyyyMMddHHmm"); }
}
