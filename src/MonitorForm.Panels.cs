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
    List<PanelLine> Panel(string key)
    {
        var lines = new List<PanelLine>();
        switch (key)
        {
            case "neo":
                lines.Add(PanelLine.Title("Ajustes")); // el contenido lo pone SettingsForm
                break;

            case "meet":
                if (calendarView == null) calendarView = new CalendarView { Store = calendar, Day = () => calDay, Pick = d => calDay = d, Trouble = () => calendarError, Answer = AnswerMeeting, AllowAnswers = SignInGoogle };
                lines.Add(PanelLine.Title("Calendario").Buttons(new[]
                {
                    RefreshAction(key),
                    new PanelAction { Id = "quick-meet", Icon = Icons.Join, Tip = "Reunión rápida en Meet", Run = () => Native.Open("https://meet.google.com/new") },
                    calendarView.ExpandAction()
                }));
                lines.AddRange(calendarView.Lines());
                break;

            case "jira":
                var j = jira;
                if (j.Error != "" && !j.Loaded)
                {
                    lines.Add(PanelLine.Title("Jira").With(RefreshAction(key)));
                    lines.Add(PanelLine.Empty(Icons.Problem, j.Error)); // el botón del encabezado abre los ajustes
                    break;
                }
                // Actualizar a la derecha y, a su lado, el menú para agrupar y ordenar.
                lines.Add(PanelLine.Title("Jira").Buttons(RefreshAction(key), new PanelAction
                {
                    Id = "jira-sort", Icon = Icons.Sort, Tip = "Agrupar y ordenar", Pressed = menu.IsOpen && menu.Key == "jira-menu", Run = ToggleJiraMenu
                }));
                if (j.Error != "") lines.Add(PanelLine.Muted(j.Error + " · Estos son los últimos datos"));
                if (searching && searchText != "") { SearchLines(lines); break; }
                string grouping = Config.Get("JiraGroup", "status");
                Func<JiraIssue, string> groupOf = x => x.Status, labelOf = null; // con qué se agrupa y cómo se llama el grupo
                string without = "Sin dato";
                if (grouping == "project") { groupOf = x => x.ProjectKey; labelOf = x => x.Project; without = "Sin proyecto"; }
                else if (grouping == "parent") { groupOf = x => x.ParentKey; labelOf = x => x.Parent; without = "Sin principal"; }
                else if (grouping == "window") { groupOf = x => x.Window.HasValue ? x.Window.Value.ToString("yyyy-MM-dd") : ""; labelOf = x => WindowText(x); without = "Sin fecha de ventana"; }
                else if (grouping == "priority") groupOf = x => x.Priority;
                else if (grouping == "none") groupOf = x => "";
                var shownFields = ShownFields();
                var issues = OrderedIssues(j.Issues);
                var groups = issues.GroupBy(x => groupOf(x) ?? "").ToList();
                if (grouping == "status") groups = groups.OrderBy(gr => gr.First().Category == "new" ? 0 : 1).ToList(); // por hacer primero
                if (grouping == "window") groups = groups.OrderBy(gr => gr.Key == "" ? 1 : 0).ThenBy(gr => gr.Key, StringComparer.Ordinal).ToList(); // la ventana más próxima primero
                if (grouping == "parent" || grouping == "project") groups = groups.OrderBy(gr => gr.Key == "" ? 1 : 0).ToList();
                // El orden de las secciones que la persona eligió arrastrándolas (por cada forma de agrupar); las que no
                // estaban van al final, en su orden de siempre.
                var sectionOrder = Config.Get("JiraSections." + grouping, "").Split('|').ToList();
                groups = groups.OrderBy(gr => { int k = sectionOrder.IndexOf(gr.Key); return k < 0 ? int.MaxValue : k; }).ToList();
                if (j.Issues.Count == 0) lines.Add(PanelLine.Empty(Icons.AllDone, "No tienes tickets pendientes"));
                var closed = ClosedSections("JiraClosed." + grouping);
                foreach (var group in groups)
                {
                    if (grouping != "none")
                    {
                        // El nombre del grupo a la izquierda y cuántos tickets tiene al final de la derecha.
                        var header = PanelLine.Header(group.Key == "" ? without : labelOf == null ? group.Key : labelOf(group.First()));
                        header.Section = true; // se mueve manteniéndolo pulsado
                        header.DragKey = group.Key;
                        int n = group.Count();
                        header.Right = n.ToString();
                        string name = group.Key;
                        bool shut = closed.Contains(name);
                        header.Toggle = new PanelAction { Id = "toggle:" + name, Icon = shut ? Icons.Collapsed : Icons.Expanded, Run = () => ToggleSection("JiraClosed." + grouping, name) };
                        lines.Add(header);
                        if (shut) continue;
                    }
                    foreach (var issue in group) lines.Add(TicketRow(issue, grouping, shownFields, group.Key));
                }
                break;

            case "update":
                lines.Add(PanelLine.Title("Actualización disponible").With(new PanelAction
                {
                    Id = "update", Icon = Icons.Download, Tip = "Actualizar ahora", Busy = () => Updater.Installing, Run = InstallUpdate
                }));
                lines.Add(PanelLine.Row("Versión nueva", Updater.Latest ?? "", Blue));
                lines.Add(PanelLine.Row("Tienes", Updater.CurrentText));
                lines.Add(PanelLine.Row("Novedades", "").With(new PanelAction
                {
                    Id = "update-notes", Icon = Icons.Open, Tip = "Ver el release en GitHub", Run = () => Native.OpenWeb(Updater.PageUrl)
                }));
                break;

            case "wt":
                lines.Add(PanelLine.Title("Git").Buttons(RefreshAction(key),
                    new PanelAction { Id = "fetch", Icon = Icons.Fetch, Tip = "Fetch de todos los repositorios", Busy = () => fetchingAll, Run = () => Fetch(null) },
                    new PanelAction { Id = "add-repo", Icon = Icons.Add, Tip = "Agregar repositorio", Run = AddRepo }));
                var shutRepos = ClosedSections("GitClosed");
                // Una sección por repositorio: su carpeta principal primero y después sus worktrees.
                foreach (var root in GitRepos.All())
                {
                    string path = root;
                    var own = repos.Where(r => string.Equals(r.Main, path, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (own.Count == 0) continue;
                    var head = PanelLine.Header(Path.GetFileName(path));
                    head.Section = true;
                    head.DragKey = path;
                    head.Right = own.Count.ToString();
                    bool shut = shutRepos.Contains(path);
                    head.Toggle = new PanelAction { Id = "toggle:" + path, Icon = shut ? Icons.Collapsed : Icons.Expanded, Run = () => ToggleSection("GitClosed", path) };
                    lines.Add(head);
                    if (shut) continue;
                    foreach (var r in own)
                    {
                        var repo = r;
                        var repoRow = PanelLine.Row(r.Branch != "" ? r.Branch : "(sin rama)", "")
                            // Sus opciones van en el clic derecho; gira mientras se elimina el worktree.
                            .With(new PanelAction
                            {
                                Id = "more:" + r.Path, Icon = Icons.More, Tip = "Más opciones",
                                Busy = () => { lock (removingWorktrees) return removingWorktrees.Contains(repo.Path) || fetching.Contains(repo.Path); },
                                Run = () => ToggleRepoMenu(repo)
                            })
                            .OnClick(new PanelAction { Id = "repo:" + r.Path, Run = () => GitHubDesktop.OpenRepo(repo.Path) });
                        repoRow.Sub = r.Name;
                        if (!r.IsWorktree) repoRow.After = "Principal";
                        // El repositorio, con un libro como el de GitHub; sus worktrees, con la rama.
                        repoRow.Lead = (g, box, alpha) =>
                        {
                            Color ink = Anim.Fade(new Theme(lightTheme).Muted, alpha);
                            if (repo.IsWorktree) Logos.Draw(g, "git", box, ink, scale); else Logos.DrawRepo(g, box, ink);
                        };
                        List<string> segTips;
                        repoRow.Segments = GitSegments(r, out segTips);
                        repoRow.SegmentTips = segTips;
                        lines.Add(repoRow);
                    }
                }
                if (lines.Count == 1) lines.Add(GitRepos.All().Count > 0 ? PanelLine.Empty(Icons.Folder, "Leyendo los repositorios…") : PanelLine.Empty(Icons.Folder, "Agrega un repositorio con el botón +"));
                break;
        }
        // Lo que antes hacía el clic en el indicador, como el último botón del encabezado (a la izquierda de los demás).
        var main = PrimaryAction(key);
        if (main != null && lines.Count > 0 && lines[0].Kind == PanelLine.K.Title)
            lines[0].Buttons(lines[0].AllButtons.Concat(new[] { main }).ToArray());
        if (key == "jira" && (jira.Error == "" || jira.Loaded)) lines[0].Buttons(lines[0].AllButtons.Concat(new[] { SearchAction() }).ToArray());
        // A la izquierda de Abrir, solo cuando se está viendo otro día.
        if (key == "meet")
            lines[0].Buttons(lines[0].AllButtons.Concat(new[] { new PanelAction { Id = "today", Icon = Icons.Today, Tip = "Volver a hoy", Shown = () => calDay != 0, Run = () => calDay = 0 } }).ToArray());
        if (lines.Count > 0 && lines[0].Kind == PanelLine.K.Title) lines[0].Pin = PinAction();
        if (lines.Count > 0 && noticeKey == key && Environment.TickCount - noticeUntil < 0) lines.Add(PanelLine.Muted(notice));
        return lines;
    }

    // La acción principal de cada indicador; null si no tiene (la actualización ya trae su botón).
    PanelAction PrimaryAction(string key)
    {
        string id = "primary:" + key;
        switch (key)
        {
            case "meet":
                if (Google.Expired && Google.SignedIn)
                    return new PanelAction
                    {
                        Id = id, Icon = Icons.Refresh, Caption = "Iniciar sesión", Tip = "Restablecer la sesión de Google en el navegador", Busy = () => signingIn,
                        Run = SignInGoogle
                    };
                bool inProgress;
                var m = CurrentMeeting(out inProgress);
                if (m != null && m.Link != "")
                    return new PanelAction { Id = id, Icon = Icons.Join, Caption = "Unirse", Tip = "Unirse a " + Fmt.Cut(m.Title, 40), Run = () => BrowserTabs.Open(m.Link, BrowserTabs.HintFor(m.Link)) };
                return new PanelAction { Id = id, Icon = Icons.Open, Caption = "Abrir", Tip = "Abrir Google Calendar", Run = () => Native.Open("https://calendar.google.com/") };
            case "jira":
                var j = jira;
                if (j.Error != "" && !j.Loaded) return new PanelAction { Id = id, Icon = Icons.Settings, Caption = "Ajustes", Run = OpenSettings };
                // La dirección que eligió la persona en Ajustes; si no hay, sus tickets abiertos.
                string url = Config.Get("JiraClickUrl", "");
                return new PanelAction
                {
                    Id = id, Icon = Icons.Open, Caption = "Tablero", // sin tooltip: el texto ya lo dice
                    Run = () => OpenBoard(url != "" ? url : j.Site + "/issues/?jql=" + Uri.EscapeDataString(Jira.Jql(Config.Get("JiraSort", "updated"))))
                };
            case "wt":
                return new PanelAction
                {
                    Id = id, Icon = Icons.Open, Caption = "Abrir", Tip = "Abrir GitHub Desktop",
                    Run = () => { var dirty = repos.FirstOrDefault(r => r.Changes > 0); GitHubDesktop.OpenApp(dirty != null ? dirty.Path : null); }
                };
            default:
                return null;
        }
    }

    void SignInGoogle()
    {
        if (signingIn) return;
        signingIn = true;
        new Thread(() =>
        {
            try { Google.SignIn(); refreshCalendar = true; }
            catch (Exception ex) { Program.Log("Google: " + ex.Message); Notice("meet", ex.Message); }
            finally { signingIn = false; }
        }) { IsBackground = true }.Start();
    }

    static string WindowText(JiraIssue i)
    {
        if (!i.Window.HasValue) return "";
        var d = i.Window.Value;
        return d.ToString(d.Year == DateTime.Now.Year ? "d MMM" : "d MMM yyyy", new CultureInfo("es-ES")).Replace(".", "");
    }

    bool picking; // el selector de carpetas está abierto: el panel no se cierra

    volatile bool signingIn; // iniciando sesión de Google desde el panel del calendario

    // Fijar: el panel queda abierto aunque se use otra aplicación y las demás ventanas le hacen lugar (ver PanelDock). Se recuerda.
    static bool Pinned { get { return Config.Get("PanelPinned", "0") == "1"; } }

    PanelAction PinAction()
    {
        bool on = Pinned;
        return new PanelAction
        {
            Id = "pin", Icon = on ? Icons.Pinned : Icons.Pin, Pressed = on, Tip = on ? "Dejar de fijar" : "Fijar el panel",
            Run = () => { Config.Set("PanelPinned", on ? "0" : "1"); foregroundAtOpen = Native.GetForegroundWindow(); }
        };
    }

    // Secciones cerradas de un panel, guardadas con su clave (en Jira, una por cada forma de agrupar).
    static void ToggleSection(string key, string section)
    {
        var closed = ClosedSections(key);
        if (!closed.Remove(section)) closed.Add(section);
        Config.Set(key, string.Join("|", closed.Select(x => "=" + x))); // el "=" deja guardar la sección sin nombre
    }

    static List<string> ClosedSections(string key)
    {
        return Config.Get(key, "").Split('|').Where(x => x.StartsWith("=")).Select(x => x.Substring(1)).ToList();
    }

    // Cambios sin commit: ~modificados +nuevos −eliminados (los nuevos incluyen los que git todavía no sigue, como en GitHub
    // Desktop), y ↑ commits sin push ↓ por bajar.
    List<KeyValuePair<string, Color>> GitSegments(RepoInfo r, out List<string> tips)
    {
        var list = new List<KeyValuePair<string, Color>>();
        var t = new List<string>();
        Action<int, string, Color, string, string> add = (n, sign, col, one, many) =>
        {
            if (n <= 0) return;
            list.Add(new KeyValuePair<string, Color>(sign + n, col));
            t.Add(n == 1 ? one : n + " " + many);
        };
        // Un color por tipo de cambio, más claros en modo oscuro.
        Func<int, int, int, int, int, int, Color> pick = (lr, lg, lb, dr, dg, db) => lightTheme ? Color.FromArgb(lr, lg, lb) : Color.FromArgb(dr, dg, db);
        add(r.Modified, "~", pick(190, 112, 10, 245, 170, 66), "1 archivo modificado", "archivos modificados");
        add(r.Added + r.Untracked, "+", pick(36, 138, 61, 72, 205, 100), "1 archivo nuevo", "archivos nuevos");
        add(r.Deleted, "−", pick(207, 54, 45, 255, 99, 90), "1 archivo eliminado", "archivos eliminados");
        add(r.Ahead, "↑", pick(10, 100, 210, 90, 165, 255), "1 commit sin push", "commits sin push");
        add(r.Behind, "↓", pick(130, 70, 200, 190, 140, 255), "1 commit por bajar del remoto", "commits por bajar del remoto");
        tips = t;
        return list;
    }

    // Los tickets que aparecen en el nombre de cada rama; se arma una vez por lectura de los repositorios.
    List<RepoInfo> ticketsOf;
    Dictionary<string, RepoInfo> byTicket;

    List<PanelAction> StatusChoices(JiraIssue issue)
    {
        Transitions t;
        lock (transitions) transitions.TryGetValue(issue.Key, out t);
        if (t == null || t.Status != issue.Status || (t.List == null && t.Error == null))
        {
            // Todavía no llegaron (por ejemplo, justo después de que cambió): se piden una vez y el submenú abierto los muestra
            // apenas llegan.
            bool ask;
            lock (transitions) ask = asking.Add(issue.Key);
            if (ask)
                new Thread(() =>
                {
                    Safe(() => PrefetchTransitions(new JiraInfo { Issues = new List<JiraIssue> { issue } }));
                    lock (transitions) asking.Remove(issue.Key);
                }) { IsBackground = true }.Start();
            return new List<PanelAction> { new PanelAction { Id = "loading", Label = "Cargando estados…", Enabled = false } };
        }
        if (t.List == null) return new List<PanelAction> { new PanelAction { Id = "error", Label = t.Error, Enabled = false } };
        if (t.List.Count == 0) return new List<PanelAction> { new PanelAction { Id = "none", Label = "No puede pasar a otro estado", Enabled = false } };
        return t.List.Select(x => new PanelAction { Id = "tr:" + x.Id, Label = x.To, Run = () => ChangeStatus(issue.Key, x) }).ToList();
    }

    string confirmDelete; // worktree que espera el segundo clic para eliminarse

    List<PanelLine> RepoMenu(string path)
    {
        var lines = new List<PanelLine>();
        var r = repos.FirstOrDefault(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase));
        if (r == null) return lines;
        Action<string, string, string, Action> item = (id, icon, text, run) =>
        {
            var row = PanelLine.Row(text, "").OnClick(new PanelAction { Id = "rm:" + id, Run = () => { CloseMenu(); Safe(run); } });
            row.Icon = icon;
            lines.Add(row);
        };
        item("fetch", Icons.Fetch, "Fetch", () => Fetch(r));
        lines.Add(PanelLine.Header(""));
        var jira = OpenJiraAction(r.Branch, "x");
        if (jira != null) item("jira", Icons.Open, "Abrir en Jira", jira.Run);
        item("folder", Icons.Folder, "Abrir carpeta", () => Native.Open(r.Path));
        item("term", Icons.Terminal, "Abrir terminal", () => OpenTerminal(r.Path));
        item("copy-path", Icons.Copy, "Copiar ruta", () => Clipboard.SetText(r.Path));
        if (r.IsWorktree)
        {
            bool confirming = confirmDelete == r.Path;
            // Los cambios sin commit que se perderían van en la etiqueta, para que el texto no se corte.
            var del = PanelLine.Row(confirming ? "Confirmar" : "Eliminar",
                r.Changes == 0 ? "" : r.Changes == 1 ? "1 cambio" : r.Changes + " cambios", r.Changes > 0 ? Warn : (Color?)null)
                .OnClick(new PanelAction
                {
                    Id = "rm:delete",
                    Run = () =>
                    {
                        if (confirmDelete != r.Path) { confirmDelete = r.Path; return; }
                        confirmDelete = null;
                        CloseMenu();
                        RemoveWorktree(r);
                    }
                });
            del.LeftColor = Color.FromArgb(226, 75, 74);
            del.Icon = confirming ? Icons.Confirm : Icons.Delete;
            lines.Add(PanelLine.Header("")); // eliminar va aparte
            lines.Add(del);
        }
        return lines;
    }

    // El menú del panel de Jira: cómo se organiza (cada opción abre las suyas a la derecha) y qué campos se ven.
    List<PanelLine> JiraMenu()
    {
        Func<string, string, string[,], string, string, PanelAction> choice = (id, title, options, key, def) =>
        {
            string current = Config.Get(key, def), name = "";
            for (int i = 0; i < options.GetLength(0); i++) if (options[i, 0] == current) name = options[i, 1];
            return new PanelAction
            {
                Id = id, Label = title, Value = name,
                Children = () => Enumerable.Range(0, options.GetLength(0)).Select(i => new PanelAction
                {
                    Id = "opt:" + key + ":" + options[i, 0], Label = options[i, 1], Checked = options[i, 0] == Config.Get(key, def),
                    Run = () =>
                    {
                        string value = options[i, 0];
                        Config.Set(key, value);
                        // "Orden de atención": del número menor al mayor (negativos primero), y la ventana más próxima primero; se
                        // puede invertir con Dirección.
                        if (key == "JiraSort" && (value == "rank" || value == "window" || value == "parent" || value == "project")) Config.Set("JiraSortDir", "asc");
                        popup.Touch(); // la app ordena sola: no hace falta pedirle nada a Jira
                    }
                }).ToList()
            };
        };
        ctxActions = new List<PanelAction>
        {
            choice("group", "Agrupar por", Jira.Groups, "JiraGroup", "status"),
            choice("sort", "Ordenar por", Jira.Sorts, "JiraSort", "updated")
        };
        if (Config.Get("JiraSort", "updated") != "manual") ctxActions.Add(choice("dir", "Dirección", Jira.Directions, "JiraSortDir", "desc")); // el orden manual no tiene dirección
        var lines = new List<PanelLine> { PanelLine.Header("Organizar") };
        lines.AddRange(MenuLines(ctxActions));
        lines.Add(PanelLine.Header("Mostrar en cada ticket"));
        var fields = ShownFields();
        for (int i = 0; i < Jira.Fields.GetLength(0); i++)
        {
            string id = Jira.Fields[i, 0];
            // El menú queda abierto: se pueden marcar varios y el panel los muestra al momento.
            var row = PanelLine.Row(Jira.Fields[i, 1], "").OnClick(new PanelAction
            {
                Id = "field:" + id,
                Run = () => { if (!fields.Remove(id)) fields.Add(id); Config.Set("JiraFields", string.Join("|", fields)); popup.Touch(); }
            });
            row.Check = fields.Contains(id);
            lines.Add(row);
        }
        return lines;
    }

    void InstallUpdate()
    {
        new Thread(() =>
        {
            try { Updater.Install(); }
            catch { Notice("update", "No se pudo descargar la actualización"); }
        }) { IsBackground = true }.Start();
    }

    volatile HashSet<string> claudeTickets = new HashSet<string>(); // tickets de la sesión abierta en la app de Claude
    volatile HashSet<string> viewingJira = new HashSet<string>(); // claves de Jira de las pestañas que se están viendo

    PanelAction RefreshAction(string key)
    {
        return new PanelAction
        {
            Id = "refresh:" + key, Icon = Icons.Refresh, Tip = "Actualizar ahora",
            // Gira con cualquier actualización, también las automáticas, y mientras gira no se puede volver a presionar.
            Busy = () => key == "jira" ? refreshJira || loadingJira
                : key == "wt" ? refreshRepos || Thread.VolatileRead(ref reposLoading) > 0
                : refreshCalendar || loadingCalendar,
            Run = () => { if (key == "jira") refreshJira = true; else if (key == "wt") refreshRepos = true; else refreshCalendar = true; }
        };
    }

    void Notice(string key, string text)
    {
        notice = text;
        noticeKey = key;
        noticeUntil = Environment.TickCount + 4000;
        popup.Touch();
    }

    // El contenido de Ajustes (SettingsForm) va encima del panel, debajo de su encabezado. Mientras el panel se anima se ve
    // su imagen, y la ventana de verdad aparece en el mismo lugar cuando termina.
    bool settingsLight;

    Size SettingsSize()
    {
        var work = PanelDock.AreaOf(Screen.FromRectangle(taskbar));
        return new Size((int)Math.Ceiling(InfoPopup.SavedWidth(scale)) - (int)(7 * scale), work.Height - (int)Math.Round(60 * scale));
    }

    bool SettingsOpen { get { return popup.Key == "neo" && settings != null && !settings.IsDisposed; } }

    // Hay un diálogo o un inicio de sesión en curso: nada cierra el panel.
    bool SettingsBusy { get { return picking || SettingsOpen && settings.Busy; } }
}
