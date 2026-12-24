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
// La caja donde se escribe la búsqueda de Jira. Va encima del botón expandido del encabezado, que dibuja el panel: el panel
// no puede recibir el teclado y esta ventana sí.
class SearchBox : Form
{
    public readonly TextBox Box;
    public readonly float S;
    public readonly bool Light;
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string text);

    public SearchBox(float s, bool light)
    {
        S = s;
        Light = light;
        var th = new Theme(light);
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        MinimumSize = new Size(1, 1);
        BackColor = th.Card;
        Box = new TextBox { BorderStyle = BorderStyle.None, BackColor = th.Card, ForeColor = th.Text, MaxLength = 100, Font = InfoPopup.PickFont(new[] { "Segoe UI Variable Text", "Segoe UI" }, 14f * s) };
        Box.HandleCreated += (o, e) => SendMessage(Box.Handle, 0x1501, (IntPtr)1, "Clave o texto"); // EM_SETCUEBANNER, también con el cursor adentro
        Controls.Add(Box);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x80; // TOOLWINDOW: no sale en Alt+Tab
            return cp;
        }
    }

    public Action CloseAsked = () => { };

    // Alt+F4 cierra la búsqueda, no destruye la ventana.
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; CloseAsked(); }
        base.OnFormClosing(e);
    }

    public void Place(Rectangle r)
    {
        if (Bounds == r) return;
        Bounds = r;
        Box.SetBounds(0, (r.Height - Box.PreferredHeight) / 2, r.Width, Box.PreferredHeight);
    }
}

partial class MonitorForm
{
    #region Búsqueda en Jira
    class Found { public string Text = "", Error = ""; public bool Denied; public int At; public List<JiraIssue> Issues = new List<JiraIssue>(); }

    const int StretchMs = 320, TypingMs = 350; // lo que tarda en expandirse, y la pausa al escribir antes de preguntarle a Jira
    SearchBox search;
    bool searching, searchFocus; // searchFocus: hay que mostrar la caja, lista para escribir (al tocar la lupa y al volver al panel)
    int searchTick, typedAt;
    volatile string searchText = "", askedText = "";
    volatile Found found = new Found();

    // 0: solo la lupa; 1: la caja a todo su ancho.
    float SearchStretch()
    {
        float t = Anim.Clamp((Environment.TickCount - searchTick) / (float)StretchMs);
        return searchTick == 0 ? 0 : searching ? InfoPopup.Glide(t) : 1 - InfoPopup.Glide(t);
    }

    PanelAction SearchAction()
    {
        return new PanelAction { Id = "jira-search", Icon = Icons.Search, Tip = "Buscar", Stretch = SearchStretch, Written = () => searchText, Run = OpenSearch, Clear = CloseSearch };
    }

    void OpenSearch()
    {
        if (searching) { if (search.Visible) { search.Activate(); search.Box.Focus(); } else searchFocus = true; return; }
        CloseMenu();
        MakeSearchBox();
        searching = searchFocus = true;
        searchTick = Environment.TickCount;
        found = new Found();
        askedText = "";
        popup.Touch();
    }

    void MakeSearchBox()
    {
        if (search != null) search.Dispose();
        search = new SearchBox(scale, lightTheme) { CloseAsked = CloseSearch };
        search.Box.TextChanged += (o, e) =>
        {
            searchText = Regex.Replace(search.Box.Text, @"\s+", " ").Trim();
            typedAt = Environment.TickCount;
            popup.ScrollToTop();
        };
        search.Box.KeyDown += (o, e) =>
        {
            if (e.KeyCode != Keys.Escape && e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true; // sin el sonido de Windows
            if (e.KeyCode == Keys.Escape) { escWasDown = true; CloseSearch(); return; } // cierra la búsqueda, no el panel
            enterFor = searchText; // si Jira todavía no contesta, se abre apenas lo haga
            OpenFirst();
        };
    }

    string enterFor = ""; // la búsqueda en la que se presionó Enter y falta abrir

    // Abre el primer resultado de lo que está escrito, nunca de una búsqueda anterior.
    void OpenFirst()
    {
        if (enterFor == "") return;
        if (enterFor != searchText) { enterFor = ""; return; } // se siguió escribiendo
        bool answered = found.Text == searchText || searchText.Length < 2;
        var first = SearchLocal().FirstOrDefault() ?? (answered && searchText.Length >= 2 ? SearchRemote().FirstOrDefault() : null);
        if (first == null && !answered) return;
        enterFor = "";
        if (first != null) OpenTicket(first.Key);
    }

    // Se cierra el panel o se va a otro: la búsqueda queda como está para cuando se vuelva (solo la borran la × y Esc).
    void SuspendSearch()
    {
        if (searching && searchText == "") CloseSearch(); // sin nada escrito no hay qué guardar
        if (!searching) { searchTick = 0; return; }
        HideSearchBox();
        searchFocus = true;
        askedText = ""; // al volver se le pregunta otra vez a Jira, con lo anterior a la vista
    }

    void CloseSearch()
    {
        if (!searching) return;
        searching = false;
        searchTick = Environment.TickCount;
        openedAt = Environment.TickCount; // el foco vuelve a la ventana de antes: no es irse a otra
        searchText = askedText = "";
        HideSearchBox();
        popup.ScrollToTop();
    }

    void HideSearchBox()
    {
        if (search == null || search.IsDisposed) return;
        if (popup.Over == search.Handle) popup.Over = IntPtr.Zero;
        search.Hide();
    }

    bool SearchHolds(IntPtr foreground) { return searching && Native.IsOurs(foreground); }

    // Lo llama cada cuadro: la caja sigue al botón mientras se expande (o si cambia el ancho del panel), y con una pausa al
    // escribir se le pregunta a Jira.
    void TickSearch()
    {
        if (!searching || popup.Key != "jira" || !popup.Ready) return;
        var r = popup.FieldRect;
        if (r.HasValue && r.Value.Width > 8 * scale && (search.Visible || searchFocus))
        {
            if (search.S != scale || search.Light != lightTheme)
            {
                string kept = search.Box.Text; // cambió el tema o la escala
                HideSearchBox();
                MakeSearchBox();
                search.Box.Text = kept;
            }
            search.Place(r.Value);
            if (!search.Visible)
            {
                popup.Over = search.Handle;
                search.Show();
                search.Activate();
                search.Box.Focus();
                search.Box.SelectAll(); // al volver, escribir reemplaza la búsqueda anterior
                searchFocus = false;
                Native.KeepOnTop(search.Handle);
            }
        }
        else if (!r.HasValue && search.Visible) { HideSearchBox(); searchFocus = true; } // el encabezado dejó de tener la búsqueda (por ejemplo, un error de Jira)
        OpenFirst();
        string text = searchText;
        // Una búsqueda que falló se repite sola, salvo que Jira rechace el correo o el token.
        if (found.Text == text && found.Error != "" && !found.Denied && Environment.TickCount - found.At > 10000) askedText = "";
        if (text.Length < 2 || text == askedText || Environment.TickCount - typedAt < TypingMs) return;
        askedText = text;
        var prefixes = jira.Issues.Select(x => x.Key.Split('-')[0]).Distinct().Take(5).ToList();
        new Thread(() =>
        {
            var result = new Found { Text = text };
            try { result.Issues = Jira.Search(Jira.Normalize(Config.Get("JiraSite", "")), Config.Get("JiraEmail", ""), Config.GetSecret("JiraToken"), text, prefixes); }
            catch (Exception ex) { result.Error = Jira.Describe(ex); result.Denied = Jira.IsDenied(ex); result.At = Environment.TickCount; Program.Log("Jira, búsqueda: " + result.Error); }
            if (searchText == text) { found = result; popup.Touch(); } // si ya se escribió otra cosa, no sirve
        }) { IsBackground = true }.Start();
    }

    void OpenTicket(string key) { BrowserTabs.Open(jira.Site + "/browse/" + key, "[" + key + "]"); }

    List<JiraIssue> SearchLocal() { return OrderedIssues(jira.Issues).Where(x => Jira.Matches(x, searchText)).ToList(); }

    // Lo que encontró Jira, sin los que ya salen entre los tuyos.
    List<JiraIssue> SearchRemote()
    {
        var mine = new HashSet<string>((found.Text == searchText ? SearchLocal() : jira.Issues).Select(x => x.Key)); // mientras busca se ve lo anterior
        return found.Issues.Where(x => !mine.Contains(x.Key)).ToList();
    }

    void SearchLines(List<PanelLine> lines)
    {
        var result = found;
        bool waiting = searchText.Length >= 2 && result.Text != searchText;
        var fields = ShownFields();
        var mine = SearchLocal();
        var others = searchText.Length < 2 ? new List<JiraIssue>() : SearchRemote();
        if (mine.Count > 0)
        {
            var head = PanelLine.Header("Tus tickets");
            head.Right = mine.Count.ToString();
            lines.Add(head);
            foreach (var i in mine) lines.Add(TicketRow(i, "", fields, null));
        }
        if (others.Count > 0 || waiting || result.Error != "")
        {
            var head = PanelLine.Header("En Jira");
            head.Right = waiting ? "Buscando…" : result.Error != "" ? "" : others.Count >= Jira.SearchMax ? Jira.SearchMax + "+" : others.Count.ToString();
            lines.Add(head);
            if (!waiting && result.Error != "") lines.Add(PanelLine.Muted(result.Error));
            foreach (var i in others)
            {
                var row = TicketRow(i, "", fields, null);
                string who = i.Assignee != "" ? i.Assignee : "Sin asignar"; // no son tuyos: quién lo tiene
                row.Meta = string.IsNullOrEmpty(row.Meta) ? who : who + "  ·  " + row.Meta;
                lines.Add(row);
            }
        }
        if (mine.Count == 0 && others.Count == 0 && !waiting && result.Error == "") lines.Add(PanelLine.Empty(Icons.Search, searchText.Length < 2 ? "Sigue escribiendo para buscar en Jira" : "No hay tickets con “" + Fmt.Cut(searchText, 40) + "”"));
    }
    #endregion
}
