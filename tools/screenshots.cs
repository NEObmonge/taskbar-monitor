// Genera las capturas del README (docs\screenshots) con datos inventados, dibujadas por la misma app.
// Uso: .\build.ps1 -Screenshots. No lee ni escribe los ajustes de quien lo corre, ni se conecta a nada.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Reflection;

static class Screenshots
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    static void Set(object target, string field, object value) { target.GetType().GetField(field, Any).SetValue(target, value); }
    static object Get(object target, string field) { return target.GetType().GetField(field, Any).GetValue(target); }

    [STAThread]
    static void Main(string[] args)
    {
        string dir = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(dir);
        // Ajustes de fábrica, solo en memoria.
        typeof(Config).GetField("values", Any).SetValue(null, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { "PanelWidth", "440" }, { "GitRepos", @"C:\codigo\tienda|C:\codigo\sitio-web" } });

        var form = new MonitorForm(true);
        var popup = (InfoPopup)Get(form, "popup");
        Set(form, "jira", new JiraInfo { Configured = true, Loaded = true, Site = "https://ejemplo.atlassian.net", Issues = Tickets() });
        Set(form, "repos", Repos());
        var calendar = (CalendarStore)Get(form, "calendar");
        var meetings = Meetings();
        calendar.Source = (from, to, fresh) => meetings;
        calendar.Refresh();
        Set(form, "shownCpu", 34f);
        Set(form, "shownRam", 68f);

        foreach (bool light in new[] { true, false })
        {
            string end = light ? "" : "-oscuro";
            Set(form, "lightTheme", light);
            popup.Light = light;
            popup.Snapshot("jira", Path.Combine(dir, "panel-jira" + end + ".png"));
            popup.Snapshot("wt", Path.Combine(dir, "panel-repositorios" + end + ".png"));
            popup.Snapshot("meet", Path.Combine(dir, "panel-calendario" + end + ".png"));
            Bar(form, light, Path.Combine(dir, light ? "taskbar-claro.png" : "taskbar-oscuro.png"));
        }
        Console.WriteLine("Capturas en " + dir);
        Environment.Exit(0);
    }

    // Los indicadores sobre un tramo de barra de tareas.
    static void Bar(MonitorForm form, bool light, string file)
    {
        var width = form.GetType().GetMethod("ItemWidth", Any);
        var draw = form.GetType().GetMethod("DrawItem", Any);
        var keys = new[] { "neo", "res", "jira", "wt", "meet" };
        float scale = (float)Get(form, "scale"), h = 48 * scale, x = 8 * scale;
        using (var measure = Graphics.FromHwnd(IntPtr.Zero))
        using (var image = new Bitmap((int)(420 * scale), (int)h, PixelFormat.Format32bppArgb))
        using (var g = Graphics.FromImage(image))
        {
            g.Clear(light ? Color.FromArgb(238, 242, 247) : Color.FromArgb(28, 30, 34));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            foreach (var k in keys)
            {
                float w = (float)width.Invoke(form, new object[] { measure, k });
                draw.Invoke(form, new object[] { g, k, new RectangleF(x, 4 * scale, w, 40 * scale), 1f });
                x += w;
            }
            image.Save(file, ImageFormat.Png);
        }
    }

    static List<JiraIssue> Tickets()
    {
        Func<string, string, string, string, string, int, JiraIssue> t = (key, summary, status, category, priority, rank) => new JiraIssue
        {
            Key = key, Summary = summary, Status = status, Category = category, Priority = priority, PriorityRank = rank,
            Project = "Ejemplo", ProjectKey = "DEMO", Updated = DateTime.Now.AddHours(-rank)
        };
        return new List<JiraIssue>
        {
            t("DEMO-128", "Exportar el reporte de ventas a Excel", "En desarrollo", "indeterminate", "Alta", 1),
            t("DEMO-131", "Validar el correo al crear un cliente", "En desarrollo", "indeterminate", "Media", 2),
            t("DEMO-117", "Mostrar el total con impuestos en la factura", "Revisión de código", "indeterminate", "Media", 2),
            t("DEMO-140", "Ordenar la lista de productos por nombre", "Pendiente", "new", "Baja", 3),
            t("DEMO-142", "Recordar el último filtro usado", "Pendiente", "new", "Baja", 3)
        };
    }

    static List<RepoInfo> Repos()
    {
        const string Shop = @"C:\codigo\tienda", Site = @"C:\codigo\sitio-web";
        return new List<RepoInfo>
        {
            new RepoInfo { Name = "tienda", Path = Shop, Main = Shop, Branch = "main", Behind = 2 },
            new RepoInfo { Name = "reporte-ventas", Path = @"C:\codigo\wt\reporte-ventas", Main = Shop, Branch = "DEMO-128", IsWorktree = true, Changes = 4, Modified = 3, Untracked = 1, Ahead = 1 },
            new RepoInfo { Name = "correo-cliente", Path = @"C:\codigo\wt\correo-cliente", Main = Shop, Branch = "DEMO-131", IsWorktree = true, Changes = 2, Modified = 1, Deleted = 1 },
            new RepoInfo { Name = "sitio-web", Path = Site, Main = Site, Branch = "main" }
        };
    }

    static List<Meeting> Meetings()
    {
        var now = DateTime.Now;
        var soon = now.AddMinutes(25 - now.Minute % 5).AddSeconds(-now.Second).AddMilliseconds(-now.Millisecond);
        Func<string, double, int, bool, Meeting> m = (title, minutes, length, link) => new Meeting
        {
            Id = title, Title = title, Start = soon.AddMinutes(minutes), End = soon.AddMinutes(minutes + length), Link = link ? "https://meet.google.com/abc-defg-hij" : ""
        };
        return new List<Meeting>
        {
            m("Reunión diaria", 0, 15, true), m("Revisión de diseño", 60, 45, true), m("Planificación", 24 * 60, 60, true), m("Demo del sprint", 48 * 60, 30, true)
        };
    }
}
