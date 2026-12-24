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

partial class MonitorForm
{
    #region Fuentes de datos (hilo de fondo)
    void SampleUtility()
    {
        if (utilityFailed) return;
        if (utilityCounter == null)
        {
            try { utilityCounter = new PerformanceCounter("Processor Information", "% Processor Utility", "_Total", true); utilityCounter.NextValue(); }
            catch (Exception ex) { utilityFailed = true; Program.Log("CPU: sin contador de utilidad (" + ex.Message + "), se usa tiempo de CPU"); }
            return;
        }
        utility = utilityCounter.NextValue();
    }

    static string Git(string dir, string args)
    {
        string error;
        return GitRepos.Run(dir, args, 20000, out error);
    }

    // De cada repositorio elegido en Ajustes, su carpeta principal y todos sus worktrees (ver GitRepos).
    static int reposLoading; // > 0 mientras se leen los repos (el botón de actualizar gira)
    static readonly object reposGate = new object();

    // quiet: lectura de rutina, sin hacer girar el botón de actualizar.
    static List<RepoInfo> LoadRepos(bool force = false, bool quiet = false)
    {
        if (quiet) lock (reposGate) return LoadReposNow(force);
        Interlocked.Increment(ref reposLoading);
        try { lock (reposGate) return LoadReposNow(force); }
        finally { Interlocked.Decrement(ref reposLoading); }
    }

    static List<RepoInfo> LoadReposNow(bool force)
    {
        var list = new List<RepoInfo>();
        foreach (var repo in GitRepos.All().Where(Directory.Exists))
            foreach (var dir in new[] { repo }.Concat(GitRepos.WorktreesOf(repo)))
            {
                string full = Path.GetFullPath(dir).TrimEnd('\\');
                if (!Directory.Exists(full) || list.Any(r => string.Equals(r.Path, full, StringComparison.OrdinalIgnoreCase))) continue;
                // Si su índice y su HEAD no cambiaron se reusa lo anterior (menos de dos minutos: un archivo
                // editado sin agregar no cambia ninguno de los dos). Con el panel abierto se lee siempre.
                string sig = RepoSignature(full);
                RepoCache hit;
                if (!force && repoCache.TryGetValue(full, out hit) && hit.Sig == sig && (DateTime.UtcNow - hit.At).TotalSeconds < 115)
                { list.Add(hit.Info); continue; }
                var info = new RepoInfo
                {
                    Name = Path.GetFileName(full),
                    Path = full,
                    IsWorktree = File.Exists(Path.Combine(full, ".git")), // en un worktree, .git es un archivo
                    Main = repo
                };
                // Todos los archivos nuevos uno por uno (si no, git cuenta una carpeta nueva como uno solo), y sin bloquear el
                // repositorio por si se está usando git a la vez.
                info.ParseStatus(Git(full, "--no-optional-locks status --porcelain -b --untracked-files=all"));
                repoCache[full] = new RepoCache { Sig = sig, At = DateTime.UtcNow, Info = info };
                list.Add(info);
            }
        return list;
    }

    class RepoCache { public string Sig; public DateTime At; public RepoInfo Info; }
    static readonly Dictionary<string, RepoCache> repoCache = new Dictionary<string, RepoCache>(StringComparer.OrdinalIgnoreCase);

    // La carpeta de git de un repositorio o worktree (en un worktree, .git es un archivo "gitdir: ...").
    static string GitDir(string dir)
    {
        string git = Path.Combine(dir, ".git");
        if (Directory.Exists(git)) return git;
        try
        {
            string line = File.ReadAllText(git).Trim();
            if (line.StartsWith("gitdir:")) return Path.GetFullPath(Path.Combine(dir, line.Substring(7).Trim()));
        }
        catch { }
        return git;
    }

    static string Stamp(string path)
    {
        try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks.ToString() : Directory.Exists(path) ? Directory.GetLastWriteTimeUtc(path).Ticks.ToString() : "-"; }
        catch { return "?"; }
    }

    static string RepoSignature(string dir)
    {
        string gd = GitDir(dir);
        // FETCH_HEAD (en la carpeta común) cambia al bajar del remoto: así se actualizan ↑ y ↓.
        string common = Path.GetFileName(Path.GetDirectoryName(gd)) == "worktrees" ? Path.GetDirectoryName(Path.GetDirectoryName(gd)) : gd;
        return Stamp(Path.Combine(gd, "index")) + "|" + Stamp(Path.Combine(gd, "HEAD")) + "|" + Stamp(Path.Combine(common, "FETCH_HEAD"));
    }

    static JiraInfo LoadJira()
    {
        string site = Config.Get("JiraSite", ""), email = Config.Get("JiraEmail", ""), token = Config.GetSecret("JiraToken");
        if (site == "" || email == "" || token == "") return new JiraInfo();
        return Jira.Load(Jira.Normalize(site), email, token);
    }

    void RefreshJira()
    {
        lock (jiraGate) jira = Jira.Keep(LoadJira(), jira); // también la pide el hilo que cambia un estado
        popup.Touch();
    }
    readonly object jiraGate = new object();

    // Con sesión de Google se usa la API del calendario; si no, la dirección iCal (si hay).
    void LoadCalendar()
    {
        bool google = Google.SignedIn && Google.HasClient;
        string url = google ? "" : Config.GetSecret("CalendarIcsUrl");
        calendarConfigured = google || url != "";
        if (!calendarConfigured) { calendar.Clear(); calendarSource = null; calendarError = ""; return; }
        try
        {
            string source = google ? "google:" + Config.Get("GoogleEmail", "") : url;
            if (source != calendarSource) { calendar.Clear(); Contacts.Clear(); calendarSource = source; }
            calendar.Source = (from, to, fresh) => google ? Google.Fetch(from, to) : Calendar.Fetch(url, from, to, fresh);
            calendar.Refresh();
            calendarError = "";
            lastCalendarDetail = null;
        }
        catch (Exception ex)
        {
            // Se conservan las reuniones que ya se tenían; el panel avisa que no se pudo actualizar.
            var web = ex as WebException;
            calendarError = ex.Message.Contains("venció") ? GoogleExpired : web != null && web.Response == null ? "Sin conexión" : "No se pudo actualizar el calendario";
            string detail = "Calendario, detalle: " + ex.GetType().Name + ": " + ex.Message;
            if (detail != lastCalendarDetail) { lastCalendarDetail = detail; Program.Log(detail); }
        }
    }

    // Responde una invitación. Se ve al instante; si Google no la acepta, vuelve a como estaba y el botón lo avisa.
    void AnswerMeeting(Meeting m, bool series, string answer)
    {
        calendar.SetProblem(m.Id, "");
        var undo = calendar.SetAnswer(m, series, answer);
        new Thread(() =>
        {
            try { Google.Answer(m, series, answer); refreshCalendar = true; }
            catch (Exception ex) { undo(); calendar.SetProblem(m.Id, ex is WebException ? "Sin conexión" : ex.Message); }
        }) { IsBackground = true }.Start();
    }

    // Una reunión que empieza en 10 minutos o menos tiene prioridad sobre la que está en curso.
    Meeting CurrentMeeting(out bool inProgress)
    {
        var now = DateTime.Now;
        var list = calendar.All.Where(x => !x.Whole && !x.Declined).ToList();
        var next = list.FirstOrDefault(x => x.Start > now && (x.Start - now).TotalMinutes <= 60);
        var current = list.FirstOrDefault(x => x.Start <= now && x.End > now);
        inProgress = false;
        if (next != null && (current == null || (next.Start - now).TotalMinutes <= 10)) return next;
        if (current != null) { inProgress = true; return current; }
        return null;
    }
    #endregion
}
