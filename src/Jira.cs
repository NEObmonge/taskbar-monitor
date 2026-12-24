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

class JiraIssue
{
    public string Key, Summary, Status, Category, Project = "", ProjectKey = "", Priority, Type, TypeIcon, Parent = "", ParentKey = "", Assignee = "";
    public double? Attention;   // "Orden de atención"
    public DateTime? Window;    // "Fecha de ventana"
    public DateTime Updated, Created;
    public int PriorityRank;    // 0 es la más alta
}

class JiraTransition { public string Id, Name, To; }

class JiraInfo
{
    public bool Configured;
    public string Site = "", Email = "", Error = "";
    public bool Loaded;     // hay tickets de esta cuenta, aunque la última actualización haya fallado
    public bool Denied;     // Jira rechazó el correo o el token: repetir no sirve
    public int RetryAfter;  // segundos que pidió esperar
    public List<JiraIssue> Issues = new List<JiraIssue>();
}

// Jira Cloud por su API REST, con el correo y un token de API de la persona.
static class Jira
{
    // Orden elegido en Ajustes → campo del ORDER BY de Jira; la dirección se elige aparte.
    public static readonly string[,] Sorts =
    {
        { "updated", "Fecha de actualización", "updated" }, { "priority", "Prioridad", "priority" },
        // El campo "Orden de atención" del sitio si existe; si no, el orden del tablero o backlog (Rank).
        { "rank", "Orden de atención", "rank" },
        { "window", "Fecha de ventana", "updated" }, { "parent", "Principal", "updated" }, { "project", "Proyecto", "updated" },
        { "created", "Fecha de creación", "created" }, { "key", "Clave", "key" },
        // El que la persona arma arrastrando los tickets en el panel (se pide a Jira por fecha y se reordena aquí).
        { "manual", "Manual (arrastrando)", "updated" }
    };

    public static readonly string[,] Directions = { { "desc", "Descendente" }, { "asc", "Ascendente" } };

    public static readonly string[,] Groups =
    {
        { "status", "Estado" }, { "parent", "Principal" }, { "project", "Proyecto" }, { "window", "Fecha de ventana" }, { "priority", "Prioridad" }, { "none", "Sin agrupar" }
    };

    // Campos que se pueden mostrar en cada ticket (ninguno al principio).
    public static readonly string[,] Fields =
    {
        { "parent", "Principal" }, { "project", "Proyecto" }, { "window", "Fecha de ventana" }, { "priority", "Prioridad" }, { "rank", "Orden de atención" }
    };

    // Los campos personalizados de cada sitio tienen su propio id (customfield_N): se buscan por nombre una vez.
    static string fieldsSite, attentionField = "", windowField = "", projectField = "";

    static void FindFields(string site, string email, string token)
    {
        if (fieldsSite == site) return;
        try
        {
            var list = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<List<Dictionary<string, object>>>(
                Call(site, email, token, "GET", "/rest/api/3/field", null));
            Func<string, string> id = name =>
            {
                var f = list.FirstOrDefault(x => Json.Str(x, "id").StartsWith("customfield_") && string.Equals(Json.Str(x, "name").Trim(), name, StringComparison.OrdinalIgnoreCase));
                return f == null ? "" : Json.Str(f, "id");
            };
            attentionField = id("Orden de atención");
            windowField = id("Fecha de ventana");
            projectField = id("Proyecto"); // enlace al ticket del proyecto; no es el proyecto de Jira, que es igual para todos
            fieldsSite = site;
        }
        catch { } // se vuelve a intentar en la próxima carga
    }

    // Títulos de los tickets a los que apunta el campo "Proyecto".
    static readonly Dictionary<string, string> titles = new Dictionary<string, string>();

    static void NameKeys(string site, string email, string token, List<string> keys)
    {
        var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        var d = js.Deserialize<Dictionary<string, object>>(Call(site, email, token, "POST", "/rest/api/3/search/jql", js.Serialize(new Dictionary<string, object>
        {
            { "jql", "key in (" + string.Join(",", keys) + ")" }, { "fields", new[] { "summary" } }, { "maxResults", 100 }
        })));
        lock (titles) foreach (var i in Json.List(d, "issues").OfType<Dictionary<string, object>>()) titles[Json.Str(i, "key")] = Json.Str(Json.Obj(i, "fields"), "summary");
    }

    static void NameProjects(string site, string email, string token, List<JiraIssue> issues)
    {
        List<string> missing;
        lock (titles) missing = issues.Select(x => x.ProjectKey).Where(k => Regex.IsMatch(k, @"^[A-Z][A-Z0-9]+-\d+$") && !titles.ContainsKey(k)).Distinct().ToList();
        if (missing.Count > 0)
            try { NameKeys(site, email, token, missing); }
            catch (WebException ex)
            {
                // Con una sola clave que no se pueda ver, Jira rechaza la consulta entera: se piden una por una y la que falla se
                // queda con su clave, sin volver a pedirla.
                var r = ex.Response as HttpWebResponse;
                if (r != null && (int)r.StatusCode == 400)
                    foreach (var k in missing)
                        try { NameKeys(site, email, token, new List<string> { k }); }
                        catch (WebException one) { var r1 = one.Response as HttpWebResponse; if (r1 == null || (int)r1.StatusCode != 400) break; lock (titles) titles[k] = k; }
            }
            catch { } // sin título se muestra la clave
        lock (titles) foreach (var x in issues) { string t; if (titles.TryGetValue(x.ProjectKey, out t)) x.Project = t; }
    }

    // Orden de las prioridades del sitio, de la más alta a la más baja.
    static string prioritiesSite;
    static List<string> priorities = new List<string>();

    static void FindPriorities(string site, string email, string token)
    {
        if (prioritiesSite == site) return;
        try
        {
            priorities = new JavaScriptSerializer().Deserialize<List<Dictionary<string, object>>>(Call(site, email, token, "GET", "/rest/api/3/priority", null)).Select(x => Json.Str(x, "name")).ToList();
            prioritiesSite = site;
        }
        catch { } // se vuelve a intentar en la próxima carga
    }

    // El orden lo aplica siempre la app, con la misma regla al elegirlo y después de cada actualización: así los tickets
    // no cambian de lugar cuando llegan los datos. Los que no tienen el dato van al final en cualquier dirección, y los
    // empates, por la última actualización.
    public static List<JiraIssue> Sorted(List<JiraIssue> list, string sort, bool asc)
    {
        Func<Func<JiraIssue, bool>, Func<JiraIssue, IComparable>, List<JiraIssue>> by = (has, value) =>
        {
            var with = list.Where(has);
            var first = asc ? with.OrderBy(value) : with.OrderByDescending(value);
            return first.ThenByDescending(x => x.Updated).ThenBy(x => x.Key, StringComparer.Ordinal)
                .Concat(list.Where(x => !has(x)).OrderByDescending(x => x.Updated).ThenBy(x => x.Key, StringComparer.Ordinal)).ToList();
        };
        switch (sort)
        {
            case "priority": return by(x => x.PriorityRank < int.MaxValue, x => -x.PriorityRank); // descendente: la más alta primero
            case "rank": return by(x => x.Attention.HasValue, x => x.Attention.Value);
            case "window": return by(x => x.Window.HasValue, x => x.Window.Value);
            case "parent": return by(x => x.Parent != "", x => x.Parent.ToLowerInvariant());
            case "project": return by(x => x.Project != "", x => x.Project.ToLowerInvariant());
            case "created": return by(x => true, x => x.Created);
            case "key": return by(x => true, x => { var p = x.Key.Split('-'); return p[0] + "-" + p[p.Length - 1].PadLeft(9, '0'); });
            default: return by(x => true, x => x.Updated);
        }
    }

    public static string Jql(string sort)
    {
        string field = "updated";
        for (int i = 0; i < Sorts.GetLength(0); i++) if (Sorts[i, 0] == sort) field = Sorts[i, 2];
        if (sort == "rank" && !string.IsNullOrEmpty(attentionField)) field = "cf[" + attentionField.Replace("customfield_", "") + "]";
        string dir = Config.Get("JiraSortDir", "desc") == "asc" ? "ASC" : "DESC";
        return "assignee = currentUser() AND statusCategory != Done ORDER BY " + field + " " + dir + (field == "updated" ? "" : ", updated DESC");
    }

    public static string Normalize(string site)
    {
        site = site.Trim().TrimEnd('/');
        if (site == "") return "";
        if (!site.Contains(".") && !site.Contains("/")) site += ".atlassian.net"; // "tuempresa" basta
        site = "https://" + Regex.Replace(site, @"^https?://", "", RegexOptions.IgnoreCase); // siempre cifrado
        Uri u;
        return Uri.TryCreate(site, UriKind.Absolute, out u) ? "https://" + u.Authority : site; // sin la página que se haya copiado
    }

    // Nombre de la página de Jira de una dirección (panel, tablero o filtro), que es como empieza el título de su pestaña.
    // "" si no es una de esas.
    public static string PageName(string site, string email, string token, string url)
    {
        site = Normalize(site);
        if (site == "" || !url.StartsWith(site + "/", StringComparison.OrdinalIgnoreCase)) return "";
        string path = null;
        var m = Regex.Match(url, @"/dashboards/(\d+)|[?&]selectPageId=(\d+)", RegexOptions.IgnoreCase);
        if (m.Success) path = "/rest/api/3/dashboard/" + (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
        else if ((m = Regex.Match(url, @"/boards/(\d+)|[?&]rapidView=(\d+)", RegexOptions.IgnoreCase)).Success) path = "/rest/agile/1.0/board/" + (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
        else if ((m = Regex.Match(url, @"[?&]filter=(\d+)", RegexOptions.IgnoreCase)).Success) path = "/rest/api/3/filter/" + m.Groups[1].Value;
        if (path == null) return "";
        return Json.Str(new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(Call(site, email, token, "GET", path, null)), "name");
    }

    public static string Myself(string site, string email, string token)
    {
        var me = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(Call(site, email, token, "GET", "/rest/api/3/myself", null));
        return Json.Str(me, "displayName");
    }

    static int RankOf(string priority) { int i = priorities.IndexOf(priority); return i < 0 ? int.MaxValue : i; }

    static DateTime When(string value)
    {
        DateTimeOffset d;
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d.UtcDateTime : DateTime.MinValue;
    }

    public static JiraInfo Load(string site, string email, string token)
    {
        var info = new JiraInfo { Configured = true, Site = site, Email = email };
        try { info.Issues = Query(site, email, token, Jql("updated"), 1000); info.Loaded = true; }
        catch (Exception ex)
        {
            info.Error = Describe(ex);
            info.Denied = IsDenied(ex);
            var web = ex as WebException;
            var resp = web != null ? web.Response as HttpWebResponse : null;
            if (resp != null) int.TryParse(resp.Headers["Retry-After"], out info.RetryAfter);
        }
        return info;
    }

    static List<JiraIssue> Query(string site, string email, string token, string jql, int max)
    {
        var list = new List<JiraIssue>();
        var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        FindFields(site, email, token);
        FindPriorities(site, email, token);
        string attention = attentionField;
        var fieldNames = new List<string> { "summary", "status", "project", "priority", "issuetype", "parent", "updated", "created", "assignee" };
        fieldNames.AddRange(new[] { attentionField, windowField, projectField }.Where(x => x != ""));
        // Jira entrega hasta 100 por página.
        var issues = new List<Dictionary<string, object>>();
        for (string page = ""; page != null && issues.Count < max;)
        {
            var ask = new Dictionary<string, object> { { "jql", jql }, { "fields", fieldNames }, { "maxResults", Math.Min(100, max - issues.Count) } };
            if (page != "") ask["nextPageToken"] = page;
            var d = js.Deserialize<Dictionary<string, object>>(Call(site, email, token, "POST", "/rest/api/3/search/jql", js.Serialize(ask)));
            issues.AddRange(Json.List(d, "issues").OfType<Dictionary<string, object>>());
            page = Json.Str(d, "nextPageToken");
            if (page == "") page = null;
        }
        foreach (var i in issues)
        {
            var fields = Json.Obj(i, "fields");
            var status = Json.Obj(fields, "status");
            var type = Json.Obj(fields, "issuetype");
            string icon = Json.Str(type, "iconUrl");
            if (icon != "") JiraIcons.Fetch(icon, url => Call(site, email, token, "GET", url.Substring(site.Length), null), site);
            var parent = Json.Obj(fields, "parent");
            string link = projectField == "" ? "" : Json.Str(fields, projectField);
            var linked = Regex.Match(link, @"/browse/([A-Z][A-Z0-9]+-\d+)");
            string project = projectField != "" ? (linked.Success ? linked.Groups[1].Value : link) : Json.Str(Json.Obj(fields, "project"), "name");
            DateTime window;
            bool dated = DateTime.TryParseExact(windowField == "" ? "" : Json.Str(fields, windowField), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out window);
            list.Add(new JiraIssue
            {
                Key = Json.Str(i, "key"),
                Summary = Json.Str(fields, "summary"),
                Status = Json.Str(status, "name"),
                Category = Json.Str(Json.Obj(status, "statusCategory"), "key"),
                Project = project, ProjectKey = project,
                ParentKey = Json.Str(parent, "key"), Parent = Json.Str(Json.Obj(parent, "fields"), "summary"),
                Window = dated ? window : (DateTime?)null,
                Priority = Json.Str(Json.Obj(fields, "priority"), "name"),
                PriorityRank = RankOf(Json.Str(Json.Obj(fields, "priority"), "name")),
                Updated = When(Json.Str(fields, "updated")), Created = When(Json.Str(fields, "created")),
                Assignee = Json.Str(Json.Obj(fields, "assignee"), "displayName"),
                Type = Json.Str(type, "name"),
                TypeIcon = icon,
                Attention = attention != "" && fields.ContainsKey(attention) && fields[attention] != null
                    ? Convert.ToDouble(fields[attention], CultureInfo.InvariantCulture) : (double?)null
            });
        }
        NameProjects(site, email, token, list);
        return list;
    }

    // Minúsculas y sin tildes: "revision" encuentra "Revisión".
    static string Plain(string text)
    {
        return new string((text ?? "").Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray()).ToLowerInvariant();
    }

    // Si el ticket tiene todas las palabras, en cualquier orden, en su clave, título, estado, principal o proyecto.
    public static bool Matches(JiraIssue i, string text)
    {
        string all = Plain(string.Join(" ", i.Key, i.Summary, i.Status, i.Parent, i.Project));
        return Plain(text).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).All(all.Contains);
    }

    public const int SearchMax = 40;

    // Busca en todo Jira: una clave ("NEO-123", o solo "123" con los proyectos de tus tickets) o palabras del título, la
    // descripción o los comentarios. Primero la clave, después los que lo tienen en el título.
    public static List<JiraIssue> Search(string site, string email, string token, string text, List<string> projects)
    {
        var list = new List<JiraIssue>();
        bool exact = Regex.IsMatch(text, @"^[A-Za-z][A-Za-z0-9_]*-\d+$");
        var keys = exact ? new List<string> { text.ToUpperInvariant() } : Regex.IsMatch(text, @"^\d+$") ? projects.Select(p => p + "-" + text).ToList() : new List<string>();
        foreach (var key in keys)
            try { list.AddRange(Query(site, email, token, "key = \"" + key + "\"", 1)); }
            catch (WebException ex) { var r = ex.Response as HttpWebResponse; if (r == null || (int)r.StatusCode != 400) throw; } // Jira responde 400 si esa clave no existe
        if (exact && list.Count > 0) return list; // si no existe, puede ser un texto con esa forma ("covid-19")
        // Solo letras y números, en minúsculas: los demás signos (y AND, OR, NOT) son órdenes del buscador de Jira.
        var words = Regex.Matches(text, @"[\p{L}\p{N}]+").Cast<Match>().Select(m => m.Value.ToLowerInvariant() + (m.Length > 1 ? "*" : "")).ToList();
        if (words.Count == 0) return list;
        var hits = Query(site, email, token, "text ~ \"" + string.Join(" ", words) + "\" ORDER BY updated DESC", SearchMax);
        list.AddRange(hits.Where(x => list.All(y => y.Key != x.Key)).OrderByDescending(x => Matches(x, text)).ToList());
        return list;
    }

    // Los estados a los que el ticket puede pasar desde el actual, según su flujo y los permisos de la persona.
    public static List<JiraTransition> Transitions(string site, string email, string token, string key)
    {
        site = Normalize(site);
        var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(Call(site, email, token, "GET", "/rest/api/3/issue/" + Uri.EscapeDataString(key) + "/transitions", null));
        return Json.List(d, "transitions").OfType<Dictionary<string, object>>()
            .Select(t => new JiraTransition { Id = Json.Str(t, "id"), Name = Json.Str(t, "name"), To = Json.Str(Json.Obj(t, "to"), "name") })
            .Where(t => t.Id != "").ToList();
    }

    // Hace la transición. "" si salió bien; si no, el motivo que da Jira (por ejemplo, un campo obligatorio).
    public static string Transition(string site, string email, string token, string key, string id)
    {
        site = Normalize(site);
        string body = new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "transition", new Dictionary<string, object> { { "id", id } } } });
        try { Call(site, email, token, "POST", "/rest/api/3/issue/" + Uri.EscapeDataString(key) + "/transitions", body); return ""; }
        catch (WebException ex)
        {
            var resp = ex.Response as HttpWebResponse;
            if (resp == null) return Describe(ex);
            try
            {
                using (var r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(r.ReadToEnd());
                    var parts = Json.List(d, "errorMessages").Select(x => x + "").ToList();
                    var errors = Json.Obj(d, "errors");
                    if (errors != null) parts.AddRange(errors.Values.Select(x => x + ""));
                    if (parts.Count > 0) return string.Join(" ", parts);
                }
            }
            catch { }
            return Describe(ex);
        }
    }

    // Sin conexión se siguen viendo los tickets que ya se tenían de esa misma cuenta.
    public static JiraInfo Keep(JiraInfo fresh, JiraInfo before)
    {
        if (fresh.Error != "" && !fresh.Denied && before.Loaded && before.Site == fresh.Site && before.Email == fresh.Email) { fresh.Issues = before.Issues; fresh.Loaded = true; }
        return fresh;
    }

    public static bool IsDenied(Exception ex)
    {
        var web = ex as WebException;
        var resp = web != null ? web.Response as HttpWebResponse : null;
        return resp != null && ((int)resp.StatusCode == 401 || (int)resp.StatusCode == 403);
    }

    public static string Describe(Exception ex)
    {
        var web = ex as WebException;
        var resp = web != null ? web.Response as HttpWebResponse : null;
        if (resp != null)
        {
            int code = (int)resp.StatusCode;
            if (code == 401 || code == 403) return "Correo o token incorrectos";
            if (code == 404) return "No encontré ese sitio de Jira";
            return "Jira respondió con el error " + code;
        }
        if (web != null) return "Sin conexión con Jira";
        return ex.Message;
    }

    // El correo y el token solo se mandan a Jira Cloud y por https.
    public static bool IsCloud(string site)
    {
        Uri u;
        return Uri.TryCreate(site, UriKind.Absolute, out u) && u.Scheme == "https" && u.UserInfo == "" && u.IsDefaultPort && u.Host.EndsWith(".atlassian.net", StringComparison.OrdinalIgnoreCase);
    }

    static string Call(string site, string email, string token, string method, string path, string body)
    {
        if (!IsCloud(site) || !path.StartsWith("/")) throw new InvalidOperationException("El sitio debe ser de Jira Cloud, por ejemplo tuempresa.atlassian.net");
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var req = (HttpWebRequest)WebRequest.Create(site + path);
        req.Method = method;
        req.Accept = "application/json";
        req.Timeout = 15000;
        req.Headers["Authorization"] = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(email + ":" + token));
        if (body != null)
        {
            req.ContentType = "application/json";
            var bytes = Encoding.UTF8.GetBytes(body);
            using (var s = req.GetRequestStream()) s.Write(bytes, 0, bytes.Length);
        }
        using (var resp = (HttpWebResponse)req.GetResponse())
        using (var r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            return r.ReadToEnd();
    }
}

// Los íconos de los tipos de tarea (Soporte técnico, Requerimiento, Error...) tal como los muestra Jira: se piden
// en SVG una vez por ícono y se dibujan como vector, nítidos a cualquier escala. Si no se pueden leer, un cuadro
// gris redondeado ocupa su lugar.
static class JiraIcons
{
    class Shape { public GraphicsPath Path; public Color Fill; }
    static readonly Dictionary<string, List<Shape>> cache = new Dictionary<string, List<Shape>>();
    static readonly object gate = new object();

    // Lo llama el hilo de fondo al cargar Jira.
    public static void Fetch(string url, Func<string, string> get, string site)
    {
        lock (gate) if (cache.ContainsKey(url)) return;
        List<Shape> shapes = null;
        try
        {
            if (url.StartsWith(site + "/", StringComparison.OrdinalIgnoreCase))
                shapes = ParseSvg(get(url + (url.Contains("?") ? "&" : "?") + "format=svg"));
        }
        catch { return; } // sin red: se vuelve a intentar en la próxima carga
        lock (gate) cache[url] = shapes; // null: no se pudo leer, queda el cuadro gris
    }

    // Lector mínimo de los SVG de Jira (16 × 16): path, rect y circle con su color de relleno.
    static List<Shape> ParseSvg(string svg)
    {
        if (string.IsNullOrEmpty(svg) || !svg.Contains("<svg")) return null;
        var shapes = new List<Shape>();
        Func<string, string, string> attr = (tag, name) =>
        {
            var m = Regex.Match(tag, @"\s" + name + @"\s*=\s*""([^""]*)""");
            return m.Success ? m.Groups[1].Value : null;
        };
        Func<string, float> num = v => float.Parse(Regex.Match(v ?? "0", @"-?[\d.]+").Value, CultureInfo.InvariantCulture);
        foreach (Match m in Regex.Matches(svg, @"<(path|rect|circle)\b[^>]*>", RegexOptions.Singleline))
        {
            string tag = m.Value, fill = attr(tag, "fill");
            if (fill == null || fill == "none" || !fill.StartsWith("#")) continue;
            GraphicsPath p;
            if (m.Groups[1].Value == "path") p = Logos.Parse(attr(tag, "d") ?? "");
            else if (m.Groups[1].Value == "rect")
            {
                float x = num(attr(tag, "x")), y = num(attr(tag, "y")), w = num(attr(tag, "width")), h = num(attr(tag, "height")), r = num(attr(tag, "rx"));
                p = r > 0 ? Native.RoundRect(new RectangleF(x, y, w, h), r) : new GraphicsPath();
                if (r <= 0) p.AddRectangle(new RectangleF(x, y, w, h));
            }
            else
            {
                float cx = num(attr(tag, "cx")), cy = num(attr(tag, "cy")), r = num(attr(tag, "r"));
                p = new GraphicsPath();
                p.AddEllipse(cx - r, cy - r, 2 * r, 2 * r);
            }
            if (attr(tag, "fill-rule") == "evenodd") p.FillMode = FillMode.Alternate;
            shapes.Add(new Shape { Path = p, Fill = ColorTranslator.FromHtml(fill.Length == 4 ? "#" + fill[1] + fill[1] + fill[2] + fill[2] + fill[3] + fill[3] : fill) });
        }
        return shapes.Count > 0 ? shapes : null;
    }

    // El ícono en el cuadro (16 px en pantalla). Con PixelOffsetMode.Half las coordenadas del SVG son bordes de píxel,
    // como en un navegador: a escala 1 cada unidad cae en un píxel exacto.
    public static void Draw(Graphics g, string url, RectangleF box, float alpha)
    {
        List<Shape> shapes = null;
        if (url != null) lock (gate) cache.TryGetValue(url, out shapes);
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        float k = box.Width / 16f;
        if (shapes == null)
        {
            using (var p = Native.RoundRect(new RectangleF(box.X + 2 * k, box.Y + 2 * k, 12 * k, 12 * k), 3 * k))
            using (var b = new SolidBrush(Anim.Fade(Color.FromArgb(140, 128, 128, 128), alpha))) g.FillPath(b, p);
        }
        else
        {
            g.TranslateTransform((float)Math.Round(box.X), (float)Math.Round(box.Y));
            g.ScaleTransform(k, k);
            foreach (var s in shapes) using (var b = new SolidBrush(Anim.Fade(s.Fill, alpha))) g.FillPath(b, s.Path);
        }
        g.Restore(state);
    }
}
