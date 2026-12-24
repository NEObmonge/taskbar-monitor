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

// El panel de Jira: filas, orden, agrupación, estados y su menú.
partial class MonitorForm
{
    // Una fila de ticket. section: la sección dentro de la que se puede mover; null si no se mueve (en la búsqueda).
    PanelLine TicketRow(JiraIssue i, string grouping, List<string> shownFields, string section)
    {
        string site = jira.Site;
        // Arriba la clave y, al final, el estado (en texto tenue y sin el prefijo del área: "DEV: Programación"
        // → "Programación"; azul si está por hacer), salvo al agrupar por estado, que ya lo dice el grupo;
        // abajo el título completo. A la izquierda, el ícono del tipo de tarea con su color, como en Jira.
        string state = grouping == "status" ? "" : Regex.Replace(i.Status, @"^[A-ZÁÉÍÓÚÑ]{2,6}\s*:\s*", "");
        var ticketRow = PanelLine.Row(i.Key, state, i.Category == "new" ? Blue : (Color?)null)
            .OnClick(new PanelAction { Id = "jira:" + i.Key, Run = () => OpenTicket(i.Key) });
        ticketRow.Sub = i.Summary;
        // Al lado de la clave: prioridad · orden de atención.
        var beside = new List<string>();
        if (shownFields.Contains("priority") && grouping != "priority" && !string.IsNullOrEmpty(i.Priority)) beside.Add(i.Priority);
        if (shownFields.Contains("rank") && i.Attention.HasValue) { beside.Add(i.Attention.Value.ToString("0.###")); ticketRow.AfterTip = "Orden de atención: " + beside[beside.Count - 1]; }
        if (beside.Count > 0) ticketRow.After = string.Join(" · ", beside);
        if (shownFields.Contains("parent") && grouping != "parent" && i.Parent != "") ticketRow.RightMeta = i.Parent;
        ticketRow.Meta = MetaText(i, shownFields, grouping);
        ticketRow.Buttons(TicketActions(i, site).ToArray()); // clic derecho (las filas no muestran botones)
        // Clic en la clave: la copia (subrayada al pasar el mouse); en el resto de la fila, abre el ticket.
        if (section != null) { ticketRow.DragKey = i.Key; ticketRow.DragScope = section; } // se mueve dentro de su sección manteniéndolo pulsado
        ticketRow.LeftAct = new PanelAction { Id = "key:" + i.Key, Tip = "Copiar clave", Done = "Copiada", Run = () => Clipboard.SetText(i.Key) };
        ticketRow.Lead = (g, box, alpha) => JiraIcons.Draw(g, i.TypeIcon, box, alpha);
        if (claudeTickets.Contains(i.Key))
        {
            ticketRow.Lead2 = (g, box, alpha) => Logos.DrawClaude(g, box, alpha);
            ticketRow.Lead2Tip = "Jira abierto en Claude";
        }
        ticketRow.PlainRight = ticketRow.BoldRight = true;
        ticketRow.Bold = viewingJira.Contains(i.Key); // la pestaña que estás viendo en el navegador
        return ticketRow;
    }

    // Abre el tablero de Jira o, si ya está en una pestaña, la enfoca. La pestaña se reconoce por el nombre del tablero, que
    // se le pide a Jira una vez por dirección y queda guardado.
    static void OpenBoard(string url)
    {
        new Thread(() =>
        {
            string name = "";
            try { name = BoardName(url); } catch (Exception ex) { Program.Log("Jira: no se pudo leer el nombre del tablero: " + ex.Message); }
            BrowserTabs.Open(url, name == "" ? null : name + " - ");
        }) { IsBackground = true }.Start();
    }

    static string BoardName(string url)
    {
        if (Config.Get("JiraBoardUrl", "") == url && Config.Get("JiraBoardName", "") != "") return Config.Get("JiraBoardName", "");
        string name = Jira.PageName(Config.Get("JiraSite", ""), Config.Get("JiraEmail", ""), Config.GetSecret("JiraToken"), url);
        if (name != "") { Config.Set("JiraBoardName", name); Config.Set("JiraBoardUrl", url); }
        return name;
    }

    static List<string> ShownFields() { return Config.Get("JiraFields", "").Split('|').Where(x => x != "").ToList(); }

    // Los campos elegidos en el menú que ese ticket tiene (la prioridad, el orden y el principal van arriba, en la línea de la clave); el campo por el que se agrupa no se repite.
    static string MetaText(JiraIssue i, List<string> fields, string grouping)
    {
        var parts = new List<string>();
        Action<string, string, string> add = (id, name, value) => { if (fields.Contains(id) && id != grouping && !string.IsNullOrEmpty(value)) parts.Add(name + ": " + value); };
        add("project", "Proyecto", i.Project);
        add("window", "Ventana", WindowText(i));
        return string.Join("  ·  ", parts);
    }

    // Botón que abre el ticket de Jira cuya clave (NEO-123) aparece en el texto; null si no hay clave o Jira.
    static PanelAction OpenJiraAction(string text, string id)
    {
        var key = Regex.Match(text ?? "", @"\b[A-Z][A-Z0-9]+-\d+\b", RegexOptions.IgnoreCase);
        string site = Jira.Normalize(Config.Get("JiraSite", ""));
        if (!key.Success || site == "") return null;
        string ticket = key.Value.ToUpperInvariant();
        return new PanelAction
        {
            Id = id, Icon = Icons.Open, Tip = "Abrir " + ticket + " en Jira", Label = "Abrir en Jira",
            Run = () => BrowserTabs.Open(site + "/browse/" + ticket, "[" + ticket + "]")
        };
    }

    // Menú desplegable de la tarjeta de Jira, debajo de su botón y con el mismo estilo que las tarjetas.
    void ToggleJiraMenu()
    {
        if (menu.IsOpen) { CloseMenu(); return; }
        var button = popup.ButtonRect("jira-sort");
        if (!button.HasValue) return;
        menuOwner = "jira";
        menu.S = scale;
        menu.Light = lightTheme;
        // Alineado al borde derecho del botón, justo debajo.
        menuButton = button.Value;
        menu.OpenFor("jira-menu", new Rectangle(button.Value.Right - (int)(InfoPopup.JiraMenuWidth * scale), button.Value.Top, (int)(InfoPopup.JiraMenuWidth * scale), button.Value.Height), Native.ABE_TOP);
    }

    static List<JiraIssue> OrderedIssues(List<JiraIssue> issues)
    {
        string sort = Config.Get("JiraSort", "updated");
        return sort == "manual" ? ManualOrder(issues, Config.Get("JiraManual", "").Split('|').ToList()) : Jira.Sorted(issues, sort, Config.Get("JiraSortDir", "desc") == "asc");
    }

    // Orden manual de los tickets (arrastrándolos): los que no están en la lista guardada, que son los nuevos, van
    // primero y en el orden de Jira; el resto, en el orden guardado.
    public static List<JiraIssue> ManualOrder(List<JiraIssue> issues, List<string> saved)
    {
        return issues.Where(x => !saved.Contains(x.Key))
            .Concat(issues.Where(x => saved.Contains(x.Key)).OrderBy(x => saved.IndexOf(x.Key))).ToList();
    }

    // Se soltó un ticket en otro lugar de su sección: las claves de esa sección ocupan sus mismos lugares en la lista
    // completa, en el orden nuevo, y el orden pasa a ser manual.
    void TicketsReordered(string section, List<string> keys)
    {
        var current = OrderedIssues(jira.Issues).Select(x => x.Key).ToList();
        var moved = new HashSet<string>(keys);
        var before = current.Where(moved.Contains).ToList();
        if (before.SequenceEqual(keys)) return; // se soltó donde estaba
        int n = 0;
        for (int i = 0; i < current.Count; i++) if (moved.Contains(current[i])) current[i] = keys[n++];
        Config.Set("JiraManual", string.Join("|", current));
        if (Config.Get("JiraSort", "updated") != "manual") Config.Set("JiraSort", "manual");
    }

    void SectionsReordered(List<string> sections)
    {
        if (popup.Key == "wt")
        {
            GitRepos.Save(sections.Concat(GitRepos.All().Where(x => !sections.Contains(x))));
            return;
        }
        Config.Set("JiraSections." + Config.Get("JiraGroup", "status"), string.Join("|", sections));
    }

    Dictionary<string, RepoInfo> WorktreesByTicket()
    {
        var now = repos;
        if (ticketsOf == now) return byTicket;
        byTicket = new Dictionary<string, RepoInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in now)
            foreach (Match m in Regex.Matches(r.Branch, @"(?<![A-Za-z0-9])[A-Za-z][A-Za-z0-9_]*-\d+"))
                if (!byTicket.ContainsKey(m.Value)) byTicket[m.Value] = r;
        ticketsOf = now;
        return byTicket;
    }

    // Acciones del clic derecho de un ticket de Jira.
    List<PanelAction> TicketActions(JiraIssue issue, string site)
    {
        string key = issue.Key, link = site + "/browse/" + key;
        var list = new List<PanelAction>
        {
            // Al pasar el mouse se abre a la derecha con los estados a los que puede pasar desde el actual.
            new PanelAction { Id = "status:" + key, Icon = "\uE8AB", Label = "Cambiar estado", Busy = () => { lock (transitions) return changing.Contains(key); }, Children = () => StatusChoices(issue) },
            new PanelAction { Id = "copy-key:" + key, Icon = Icons.Copy, Label = "Copiar clave", SeparatorBefore = true, Run = () => Clipboard.SetText(key) },
            new PanelAction { Id = "copy-link:" + key, Icon = "\uE71B", Label = "Copiar enlace", Run = () => Clipboard.SetText(link) },
            new PanelAction { Id = "copy-title:" + key, Icon = "\uE8D2", Label = "Copiar clave y título", Run = () => Clipboard.SetText(key + " " + issue.Summary) }
        };
        // El worktree cuya rama es este ticket, si hay uno.
        RepoInfo wt;
        WorktreesByTicket().TryGetValue(key, out wt);
        if (wt != null)
            list.Add(new PanelAction { Id = "open-wt:" + key, Icon = Icons.Folder, Label = "Abrir worktree (" + wt.Name + ")", SeparatorBefore = true, Run = () => GitHubDesktop.OpenRepo(wt.Path) });
        return list;
    }

    // Estados a los que puede pasar cada ticket: Jira lo dice por ticket según su estado actual (sus transiciones), no
    // son todos los del flujo. Se piden apenas se carga Jira, así el submenú los tiene listos; se vuelven a pedir si el
    // ticket cambió de estado.
    class Transitions { public string Status; public List<JiraTransition> List; public string Error; }
    readonly Dictionary<string, Transitions> transitions = new Dictionary<string, Transitions>();
    readonly HashSet<string> changing = new HashSet<string>(); // tickets cambiando de estado
    readonly HashSet<string> asking = new HashSet<string>(); // tickets cuyos estados se están pidiendo

    void PrefetchTransitions(JiraInfo info)
    {
        if (info.Error != "" || info.Issues.Count == 0) return;
        string site = Config.Get("JiraSite", ""), email = Config.Get("JiraEmail", ""), token = Config.GetSecret("JiraToken");
        foreach (var issue in info.Issues)
        {
            Transitions t;
            lock (transitions) if (transitions.TryGetValue(issue.Key, out t) && t.Status == issue.Status && t.List != null) continue;
            var entry = new Transitions { Status = issue.Status };
            try { entry.List = Jira.Transitions(site, email, token, issue.Key); }
            catch (Exception ex) { entry.Error = Jira.Describe(ex); }
            lock (transitions) transitions[issue.Key] = entry;
        }
    }

    void ChangeStatus(string key, JiraTransition t)
    {
        lock (transitions) changing.Add(key); // la fila gira hasta que termina
        new Thread(() =>
        {
            string error;
            try { error = Jira.Transition(Config.Get("JiraSite", ""), Config.Get("JiraEmail", ""), Config.GetSecret("JiraToken"), key, t.Id); }
            catch (Exception ex) { error = ex.Message; }
            Program.Log(error == "" ? "Jira: " + key + " pasó a " + t.To : "Jira: no se pudo pasar " + key + " a " + t.To + ": " + error);
            if (error == "") { askedText = ""; Safe(RefreshJira); var loaded = jira; new Thread(() => Safe(() => PrefetchTransitions(loaded))) { IsBackground = true }.Start(); }
            lock (transitions) changing.Remove(key);
            if (error != "") Notice("jira", "No se pudo pasar " + key + " a " + t.To + ": " + Fmt.Cut(error, 140));
        }) { IsBackground = true }.Start();
    }

    // Solo con el panel de Jira abierto: el ticket de la app de Claude y el de la pestaña que se ve en cada navegador.
    void SampleViewing()
    {
        var claude = ClaudeWindow.OpenTickets();
        var tabs = new HashSet<string>(BrowserTabs.WindowTitles().SelectMany(t => Regex.Matches(t, @"\[([A-Z][A-Z0-9]+-\d+)\]").Cast<Match>()).Select(m => m.Groups[1].Value));
        if (claude.SetEquals(claudeTickets) && tabs.SetEquals(viewingJira)) return;
        claudeTickets = claude;
        viewingJira = tabs;
        popup.Touch();
    }
}
