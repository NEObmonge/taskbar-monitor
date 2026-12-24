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

// Inicio de sesión con Google para apps de escritorio (navegador + puerto local + PKCE) y lectura del calendario.
// El cliente OAuth se crea una vez en Google Cloud; su JSON va incrustado en el .exe o junto a él como google-oauth.json.
static class Google
{
    const string Scope = "openid email https://www.googleapis.com/auth/calendar.readonly";
    const string AnswerScope = "https://www.googleapis.com/auth/calendar.events"; // responder invitaciones
    const string NamesScope = "https://www.googleapis.com/auth/directory.readonly"; // los nombres de la gente de la empresa
    static string cachedToken;
    static DateTime cachedUntil;

    public static string ClientFile
    {
        get { return Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "google-oauth.json"); }
    }

    public static bool HasClient { get { string id, secret; return ReadClient(out id, out secret); } }

    public static volatile bool Expired; // la sesión guardada ya no sirve: hay que iniciarla de nuevo
    public static bool SignedIn { get { return Config.GetSecret("GoogleRefreshToken") != ""; } }

    public static bool CanAnswer { get { return Config.Get("GoogleAnswer", "0") == "1"; } } // dio permiso para responder invitaciones
    public static bool CanNames { get { return Config.Get("GoogleNames", "0") == "1"; } }

    // Lee el JSON tal como lo descarga Google Cloud para un cliente "App de escritorio": el archivo junto al .exe
    // si existe, si no el que build.ps1 incrusta en el .exe.
    static bool ReadClient(out string id, out string secret)
    {
        id = secret = "";
        try
        {
            string json = null;
            if (File.Exists(ClientFile)) json = File.ReadAllText(ClientFile);
            else
                using (var s = typeof(Google).Assembly.GetManifestResourceStream("google-oauth.json"))
                    if (s != null) using (var r = new StreamReader(s)) json = r.ReadToEnd();
            if (json == null) return false;
            var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
            var c = Json.Obj(d, "installed") ?? Json.Obj(d, "web") ?? d;
            id = Json.Str(c, "client_id");
            secret = Json.Str(c, "client_secret");
            return id != "";
        }
        catch { return false; }
    }

    // Abre el navegador, espera la respuesta de Google en un puerto local y guarda la sesión. Devuelve el correo.
    // Pide todos los permisos de una vez; la persona puede desmarcar los que no quiera, y darlos después desde el calendario.
    public static string SignIn()
    {
        string id, secret;
        if (!ReadClient(out id, out secret)) throw new Exception("Falta google-oauth.json junto a la app");
        string verifier = RandomUrl(48), state = RandomUrl(16);
        string challenge;
        using (var sha = SHA256.Create()) challenge = Base64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            string redirect = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/";
            Native.Open("https://accounts.google.com/o/oauth2/v2/auth?client_id=" + E(id) + "&redirect_uri=" + E(redirect) +
                "&response_type=code&scope=" + E(Scope + " " + AnswerScope + " " + NamesScope) + "&code_challenge=" + challenge + "&code_challenge_method=S256" +
                "&state=" + state + "&access_type=offline&prompt=consent" + (SignedIn ? "&login_hint=" + E(Config.Get("GoogleEmail", "")) : ""));

            string code = null;
            var deadline = DateTime.UtcNow.AddMinutes(3);
            while (code == null)
            {
                var accept = listener.AcceptTcpClientAsync();
                var left = deadline - DateTime.UtcNow;
                if (left <= TimeSpan.Zero || !accept.Wait(left)) throw new Exception("No se completó el inicio de sesión a tiempo");
                using (var client = accept.Result)
                using (var stream = client.GetStream())
                {
                    // El navegador puede abrir conexiones vacías por adelantado: se ignoran.
                    stream.ReadTimeout = 5000;
                    string line;
                    try
                    {
                        // Se lee el pedido completo: si quedara algo sin leer, al cerrar Windows corta la conexión y el
                        // navegador muestra un error en vez de la respuesta.
                        var reader = new StreamReader(stream);
                        line = reader.ReadLine();
                        for (string rest = line; !string.IsNullOrEmpty(rest); ) rest = reader.ReadLine();
                    }
                    catch { continue; }
                    if (line == null || !line.Contains("?")) continue;
                    var query = ParseQuery(line);
                    string got, error;
                    query.TryGetValue("code", out got);
                    query.TryGetValue("error", out error);
                    bool ok = !string.IsNullOrEmpty(got) && query.ContainsKey("state") && query["state"] == state;
                    Reply(stream, ok ? "Listo, ya puedes cerrar esta pestaña y volver a la app." : "No se pudo iniciar sesión.");
                    client.Client.Shutdown(SocketShutdown.Send);
                    if (!ok) throw new Exception(error == "access_denied" ? "Cancelaste el inicio de sesión" : "No se pudo iniciar sesión");
                    code = got;
                }
            }

            var token = Post("code=" + E(code) + "&client_id=" + E(id) + "&client_secret=" + E(secret) +
                "&redirect_uri=" + E(redirect) + "&grant_type=authorization_code&code_verifier=" + verifier);
            string refresh = Json.Str(token, "refresh_token");
            if (refresh == "") throw new Exception("Google no devolvió una sesión permanente");
            // En la pantalla de Google se puede desmarcar cada permiso.
            string granted = Json.Str(token, "scope");
            if (!granted.Contains("auth/calendar")) throw new Exception("Falta el permiso para ver el calendario");
            string email = EmailFromIdToken(Json.Str(token, "id_token"));
            Config.SetSecret("GoogleRefreshToken", refresh);
            Program.Log("Google: sesión iniciada");
            Config.Set("GoogleEmail", email);
            Config.Set("GoogleAnswer", granted.Contains(AnswerScope) ? "1" : "0");
            Config.Set("GoogleNames", granted.Contains(NamesScope) ? "1" : "0");
            Contacts.Clear();
            cachedToken = Json.Str(token, "access_token");
            cachedFor = refresh;
            Expired = false;
            cachedUntil = DateTime.UtcNow.AddSeconds(Convert.ToInt32(token["expires_in"]) - 60);
            return email;
        }
        finally { listener.Stop(); }
    }

    // wait: espera a que Google la quite (al desinstalar, la app se cierra enseguida).
    public static void SignOut(bool wait = false)
    {
        string refresh = Config.GetSecret("GoogleRefreshToken");
        Program.Log("Google: sesión cerrada");
        Config.SetSecret("GoogleRefreshToken", "");
        Config.Set("GoogleEmail", "");
        Config.Set("GoogleAnswer", "0");
        Config.Set("GoogleNames", "0");
        Contacts.Clear();
        cachedToken = null;
        Expired = false;
        if (refresh == "" || Installer.Dev) return; // la de desarrollo comparte la sesión con la original: no se la quita
        var revoke = System.Threading.Tasks.Task.Run(() =>
        {
            try { using (var wc = new WebClient()) { wc.Headers[HttpRequestHeader.ContentType] = "application/x-www-form-urlencoded"; wc.UploadString("https://oauth2.googleapis.com/revoke", "token=" + E(refresh)); } } catch { }
        });
        if (wait) revoke.Wait(5000);
    }

    public static List<Meeting> Fetch(DateTime from, DateTime to)
    {
        var list = new List<Meeting>();
        string page = "";
        do
        {
            string url = Events + "?singleEvents=true&orderBy=startTime&maxResults=2500&timeMin=" + E(new DateTimeOffset(from).ToString("yyyy-MM-ddTHH:mm:sszzz")) +
                "&timeMax=" + E(new DateTimeOffset(to).ToString("yyyy-MM-ddTHH:mm:sszzz")) + (page != "" ? "&pageToken=" + E(page) : "");
            string body;
            using (var wc = new WebClient { Encoding = Encoding.UTF8 })
            {
                wc.Headers["Authorization"] = "Bearer " + AccessToken();
                body = wc.DownloadString(url);
            }
            var d = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Dictionary<string, object>>(body);
            var defaults = Popups(d, "defaultReminders");
            list.AddRange(Json.List(d, "items").OfType<Dictionary<string, object>>().Select(x => Read(x, defaults)).Where(m => m != null));
            page = Json.Str(d, "nextPageToken");
        } while (page != "");
        return list;
    }

    const string Events = "https://www.googleapis.com/calendar/v3/calendars/primary/events";

    // Los recordatorios que se muestran, en minutos; los que mandan un correo no cuentan.
    static List<int> Popups(Dictionary<string, object> d, string key)
    {
        return Json.List(d, key).OfType<Dictionary<string, object>>().Where(r => Json.Str(r, "method") == "popup").Select(r => Convert.ToInt32(r["minutes"])).ToList();
    }

    static Meeting Read(Dictionary<string, object> item, List<int> defaults)
    {
        // "Trabajo desde casa" y parecidos vienen como un evento por día: no son reuniones.
        if (Json.Str(item, "status") == "cancelled" || Json.Str(item, "eventType") == "workingLocation") return null;
        bool allDay;
        DateTime? start = When(Json.Obj(item, "start"), out allDay), end = When(Json.Obj(item, "end"), out allDay);
        if (start == null || end == null) return null;
        var people = Json.List(item, "attendees").OfType<Dictionary<string, object>>().ToList();
        foreach (var who in people.Concat(new[] { Json.Obj(item, "organizer"), Json.Obj(item, "creator") })) Contacts.Learn(Json.Str(who, "email"), Json.Str(who, "displayName"));
        var me = people.FirstOrDefault(a => Json.Str(a, "self") == "True");
        string link = Json.Str(item, "hangoutLink"), location = Json.Str(item, "location");
        if (link == "")
            link = Json.List(Json.Obj(item, "conferenceData"), "entryPoints").OfType<Dictionary<string, object>>()
                .Where(p => Json.Str(p, "entryPointType") == "video").Select(p => Json.Str(p, "uri")).FirstOrDefault() ?? "";
        if (link == "") link = Calendar.VideoLink(location + " " + Json.Str(item, "description"));
        // La sala reservada; si no hay, lo que se escribió como lugar.
        string place = string.Join(", ", people.Where(a => Json.Str(a, "resource") == "True" && Json.Str(a, "responseStatus") != "declined").Select(a => Json.Str(a, "displayName")).Where(x => x != ""));
        return new Meeting
        {
            Id = Json.Str(item, "id"), Series = Json.Str(item, "recurringEventId"), EventUrl = Json.Str(item, "htmlLink"),
            Start = start.Value, End = end.Value, AllDay = allDay,
            Title = Json.Str(item, "summary") != "" ? Json.Str(item, "summary") : "(Sin título)",
            Link = link, Place = place != "" ? place : Calendar.PlaceName(location),
            Answer = Json.Str(me, "responseStatus"), Me = Json.Str(me, "email"),
            Reminders = Json.Str(Json.Obj(item, "reminders"), "useDefault") == "True" ? defaults : Popups(Json.Obj(item, "reminders"), "overrides"),
            People = people.Where(a => Json.Str(a, "resource") != "True").Select(a => new Person
            {
                Name = Json.Str(a, "displayName"), Email = Json.Str(a, "email"), Answer = Json.Str(a, "responseStatus"),
                Organizer = Json.Str(a, "organizer") == "True", Me = Json.Str(a, "self") == "True"
            }).ToList()
        };
    }

    // Con hora viene en dateTime; las de todo el día, solo con la fecha.
    static DateTime? When(Dictionary<string, object> d, out bool allDay)
    {
        string at = Json.Str(d, "dateTime"), date = Json.Str(d, "date");
        allDay = at == "";
        if (at != "") return DateTimeOffset.Parse(at, CultureInfo.InvariantCulture).LocalDateTime;
        return date == "" ? (DateTime?)null : DateTime.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    // Responde una invitación (o toda la serie). Solo manda tu respuesta: con attendeesOmitted la lista de invitados no se toca.
    public static void Answer(Meeting m, bool series, string answer)
    {
        Send("PATCH", Events + "/" + E(series ? m.Series : m.Id) + "?sendUpdates=externalOnly", new Dictionary<string, object> // a quien no usa Google Calendar le llega por correo
        {
            { "attendeesOmitted", true },
            { "attendees", new[] { new Dictionary<string, object> { { "email", m.Me }, { "responseStatus", answer } } } }
        }, "No se pudo enviar la respuesta");
    }

    // De estos correos, los que son grupos, con las personas de cada uno. La consulta de disponibilidad es la que los
    // desarma, y le basta el permiso de lectura. Un grupo que no deja ver a sus miembros no sale.
    public static Dictionary<string, List<string>> Groups(List<string> emails)
    {
        var now = DateTimeOffset.UtcNow;
        var d = Send("POST", "https://www.googleapis.com/calendar/v3/freeBusy", new Dictionary<string, object>
        {
            { "timeMin", now.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) }, { "timeMax", now.AddMinutes(1).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) },
            { "groupExpansionMax", 100 }, { "calendarExpansionMax", 50 }, { "items", emails.Select(e => new Dictionary<string, object> { { "id", e } }).ToArray() }
        }, "No se pudieron consultar los grupos");
        var found = new Dictionary<string, List<string>>();
        foreach (var g in Json.Obj(d, "groups") ?? new Dictionary<string, object>())
        {
            var people = Json.List(g.Value as Dictionary<string, object>, "calendars").Select(x => Convert.ToString(x)).Where(x => x != "").ToList();
            if (people.Count > 0) found[g.Key] = people;
        }
        return found;
    }

    // Si el proyecto de Google Cloud no tiene activada People API, la página para activarla.
    public static string NamesFix = "";

    // Correo y nombre de toda la gente de la empresa.
    public static Dictionary<string, string> Directory()
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string page = "";
        do
        {
            var d = Send("GET", "https://people.googleapis.com/v1/people:listDirectoryPeople?readMask=names,emailAddresses&sources=DIRECTORY_SOURCE_TYPE_DOMAIN_PROFILE&pageSize=1000" + (page != "" ? "&pageToken=" + E(page) : ""), null, "No se pudieron leer los nombres");
            foreach (var person in Json.List(d, "people").OfType<Dictionary<string, object>>())
            {
                string name = Json.List(person, "names").OfType<Dictionary<string, object>>().Select(n => Json.Str(n, "displayName")).FirstOrDefault() ?? "";
                if (name != "") foreach (var mail in Json.List(person, "emailAddresses").OfType<Dictionary<string, object>>()) found[Json.Str(mail, "value")] = name;
            }
            page = Json.Str(d, "nextPageToken");
        } while (page != "");
        NamesFix = "";
        return found;
    }

    // Sin conexión sale la WebException tal cual; si Google lo rechaza, el motivo queda en el registro.
    static Dictionary<string, object> Send(string method, string url, object body, string failure)
    {
        try
        {
            using (var wc = new WebClient { Encoding = Encoding.UTF8 })
            {
                wc.Headers["Authorization"] = "Bearer " + AccessToken();
                var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                if (body == null) return json.Deserialize<Dictionary<string, object>>(wc.DownloadString(url));
                wc.Headers[HttpRequestHeader.ContentType] = "application/json; charset=utf-8";
                return json.Deserialize<Dictionary<string, object>>(wc.UploadString(url, method, json.Serialize(body)));
            }
        }
        catch (WebException ex)
        {
            if (ex.Response == null) throw;
            string detail;
            using (var r = new StreamReader(ex.Response.GetResponseStream())) detail = r.ReadToEnd();
            string project = Regex.Match(detail, "people\\.googleapis\\.com/overview\\?project=(\\d+)").Groups[1].Value;
            if (project != "") NamesFix = "https://console.cloud.google.com/apis/library/people.googleapis.com?project=" + project;
            string why = Regex.Match(detail, "\"message\":\\s*\"([^\"]+)").Groups[1].Value;
            Program.Log("Google: " + failure + ": " + ex.Message + (why != "" ? " " + why : ""));
            if (method != "GET" && detail.Contains("insufficient") && CanAnswer) { Config.Set("GoogleAnswer", "0"); throw new Exception("Falta el permiso en Google"); }
            throw new Exception(failure);
        }
    }

    static string AccessToken()
    {
        lock (tokenGate) return FreshToken(); // de a uno: dos hilos no la renuevan a la vez
    }

    static readonly object tokenGate = new object();
    static string cachedFor; // la sesión a la que pertenece: al cambiar de cuenta no se usa la de la anterior

    static string FreshToken()
    {
        string id, secret, refresh = Config.GetSecret("GoogleRefreshToken");
        if (cachedToken != null && cachedFor == refresh && DateTime.UtcNow < cachedUntil) return cachedToken;
        if (!ReadClient(out id, out secret) || refresh == "") throw new Exception("No hay sesión de Google");
        Dictionary<string, object> token;
        try { token = Post("refresh_token=" + E(refresh) + "&client_id=" + E(id) + "&client_secret=" + E(secret) + "&grant_type=refresh_token"); }
        catch (Exception ex)
        {
            if (ex.Message.Contains("invalid_grant")) Expired = true;
            if (Expired) throw new Exception("La sesión de Google venció. Vuelve a iniciar sesión.");
            throw;
        }
        string access = Json.Str(token, "access_token");
        cachedToken = access;
        cachedFor = refresh;
        Expired = false;
        cachedUntil = DateTime.UtcNow.AddSeconds(Convert.ToInt32(token["expires_in"]) - 60);
        return access;
    }

    static Dictionary<string, object> Post(string form)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        try
        {
            using (var wc = new WebClient { Encoding = Encoding.UTF8 })
            {
                wc.Headers[HttpRequestHeader.ContentType] = "application/x-www-form-urlencoded";
                return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(wc.UploadString("https://oauth2.googleapis.com/token", form));
            }
        }
        catch (WebException ex)
        {
            if (ex.Response == null) throw; // sin conexión
            string detail;
            using (var r = new StreamReader(ex.Response.GetResponseStream())) detail = r.ReadToEnd();
            throw new Exception("Google rechazó la solicitud " + detail);
        }
    }

    static void Reply(Stream stream, string message)
    {
        string html = "<!doctype html><html><head><meta charset='utf-8'><title>TaskBar Monitor</title></head>" +
            "<body style='font-family:Segoe UI,sans-serif;text-align:center;padding-top:80px;color:#1b1b1b'><h2 style='font-weight:600'>" +
            message + "</h2></body></html>";
        var body = Encoding.UTF8.GetBytes(html);
        var head = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n");
        stream.Write(head, 0, head.Length);
        stream.Write(body, 0, body.Length);
    }

    static Dictionary<string, string> ParseQuery(string requestLine)
    {
        var result = new Dictionary<string, string>();
        var parts = requestLine.Split(' ');
        string target = parts.Length > 1 ? parts[1] : "";
        int q = target.IndexOf('?');
        if (q < 0) return result;
        foreach (var pair in target.Substring(q + 1).Split('&'))
        {
            int eq = pair.IndexOf('=');
            if (eq > 0) result[pair.Substring(0, eq)] = Uri.UnescapeDataString(pair.Substring(eq + 1).Replace('+', ' '));
        }
        return result;
    }

    static string EmailFromIdToken(string idToken)
    {
        try
        {
            string payload = idToken.Split('.')[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
            var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(Convert.FromBase64String(payload)));
            return Json.Str(d, "email");
        }
        catch { return ""; }
    }

    static string RandomUrl(int bytes)
    {
        var data = new byte[bytes];
        using (var rng = new RNGCryptoServiceProvider()) rng.GetBytes(data);
        return Base64Url(data);
    }

    static string Base64Url(byte[] data) { return Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_'); }

    static string E(string s) { return Uri.EscapeDataString(s); }
}
