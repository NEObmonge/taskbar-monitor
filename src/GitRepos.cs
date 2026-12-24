using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

// Los repositorios que sigue la app, uno por uno. Sus worktrees se detectan solos, estén en la carpeta que estén: cada
// repositorio los anota en .git\worktrees.
static class GitRepos
{
    const string Key = "GitRepos", None = "-"; // "-": la persona los quitó todos

    public static List<string> All()
    {
        string saved = Config.Get(Key, "");
        if (saved == None) return new List<string>();
        if (saved != "") return saved.Split('|').ToList();
        // Antes se guardaban carpetas (de un repositorio, de varios, o de worktrees): se pasan a sus repositorios.
        var list = Config.Get("ReposRoots", Config.Get("ReposRoot", "")).Split('|').Select(p => p.Trim()).Where(p => p != "")
            .SelectMany(Find).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count > 0) Save(list);
        return list;
    }

    public static void Save(IEnumerable<string> repos)
    {
        var list = repos.ToList();
        Config.Set(Key, list.Count == 0 ? None : string.Join("|", list));
    }

    public static bool IsRepo(string dir)
    {
        string git = Path.Combine(dir, ".git");
        return Directory.Exists(git) || File.Exists(git); // en un worktree, .git es un archivo
    }

    // Los repositorios de una carpeta: ella misma, el dueño si es un worktree, el que la contiene, o los que tiene dentro.
    public static List<string> Find(string folder)
    {
        try
        {
            folder = Path.GetFullPath(folder).TrimEnd('\\');
            if (IsRepo(folder)) return new List<string> { MainOf(folder) };
            var inside = Directory.Exists(folder) ? Directory.GetDirectories(folder).Where(IsRepo).Select(MainOf).Distinct(StringComparer.OrdinalIgnoreCase).ToList() : new List<string>();
            if (inside.Count > 0) return inside;
            for (string up = Path.GetDirectoryName(folder); up != null; up = Path.GetDirectoryName(up)) if (IsRepo(up)) return new List<string> { MainOf(up) };
        }
        catch { }
        return new List<string>();
    }

    // El repositorio principal de un worktree (o la misma carpeta si ya lo es).
    public static string MainOf(string dir)
    {
        string file = Path.Combine(dir, ".git");
        if (!File.Exists(file)) return dir;
        string line = File.ReadAllText(file).Trim();
        if (!line.StartsWith("gitdir:")) return dir;
        string own = Path.GetFullPath(Path.Combine(dir, line.Substring(7).Trim())); // <principal>\.git\worktrees\<nombre>
        string worktrees = Path.GetDirectoryName(own);
        return Path.GetFileName(worktrees) == "worktrees" ? Path.GetDirectoryName(Path.GetDirectoryName(worktrees)) : dir;
    }

    // Corre git en una carpeta, sin ventana. Si tarda más de timeout ms se cierra y falla: nunca deja esperando a los demás.
    public static string Run(string dir, string args, int timeout, out string error)
    {
        Prof.Spawned++;
        var psi = new ProcessStartInfo("git", "-C \"" + dir + (dir.EndsWith("\\") ? "\\" : "") + "\" " + args)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8
        };
        psi.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0"; // sin preguntas: si falta iniciar sesión, falla y lo dice
        psi.EnvironmentVariables["GCM_INTERACTIVE"] = "never";
        using (var p = Process.Start(psi))
        {
            // Las dos salidas a la vez: si una se llena sin que nadie la lea, git se queda esperando.
            var output = p.StandardOutput.ReadToEndAsync();
            var text = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeout)) { try { p.Kill(); } catch { } throw new TimeoutException("git tardó demasiado en " + dir); }
            // Un proceso hijo de git puede quedar con las salidas abiertas: tampoco se lo espera para siempre.
            if (!System.Threading.Tasks.Task.WaitAll(new System.Threading.Tasks.Task[] { output, text }, 5000)) throw new TimeoutException("git no cerró su salida en " + dir);
            error = p.ExitCode == 0 ? "" : text.Result.Trim().Replace("fatal: ", "");
            if (p.ExitCode != 0 && error == "") error = "git terminó con el código " + p.ExitCode;
            return output.Result;
        }
    }

    // "" si salió bien; si no, el motivo. Sin ventanas ni preguntas: si falta iniciar sesión, falla y lo dice.
    public static string Fetch(string repo)
    {
        try
        {
            string error;
            Run(repo, "fetch --quiet", 120000, out error);
            return error.Split('\n')[0].Trim();
        }
        catch (TimeoutException) { return "tardó demasiado"; }
        catch (Exception ex) { return ex.Message; }
    }

    // Carpetas de los worktrees de un repositorio que todavía existen.
    public static List<string> WorktreesOf(string repo)
    {
        var list = new List<string>();
        try
        {
            string dir = Path.Combine(repo, ".git", "worktrees");
            if (Directory.Exists(dir))
                foreach (var own in Directory.GetDirectories(dir))
                {
                    string pointer = Path.Combine(own, "gitdir"); // la ruta del archivo .git del worktree
                    if (!File.Exists(pointer)) continue;
                    string git = Path.GetFullPath(Path.Combine(own, File.ReadAllText(pointer).Trim().Replace('/', '\\')));
                    if (File.Exists(git)) list.Add(Path.GetDirectoryName(git));
                }
        }
        catch { }
        return list.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
