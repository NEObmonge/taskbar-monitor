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

// El panel de Git: fetch, agregar y quitar repositorios y worktrees, y su menú.
partial class MonitorForm
{
    // Fetch: trae del remoto lo que hay de nuevo, sin tocar ninguna rama ni archivo; después se vuelven a contar los ↓. De
    // un worktree trae lo de su repositorio, que comparten todos. null: todos los repositorios.
    readonly HashSet<string> fetching = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // filas con fetch en curso (bajo removingWorktrees)
    volatile bool fetchingAll;

    void Fetch(RepoInfo one)
    {
        if (one == null) { if (fetchingAll) return; fetchingAll = true; }
        else lock (removingWorktrees) if (!fetching.Add(one.Path)) return;
        new Thread(() =>
        {
            var failed = new List<string>();
            try
            {
                foreach (var repo in one != null ? new List<string> { one.Main } : GitRepos.All().Where(Directory.Exists).ToList())
                {
                    string error = GitRepos.Fetch(repo);
                    if (error == "") continue;
                    failed.Add(Path.GetFileName(repo) + ": " + Fmt.Cut(error, 100));
                    Program.Log("Fetch de " + repo + ": " + error);
                }
                Safe(() => repos = LoadRepos(true));
            }
            finally
            {
                if (one == null) fetchingAll = false;
                else lock (removingWorktrees) fetching.Remove(one.Path);
            }
            if (failed.Count > 0) Notice("wt", "No se pudo hacer fetch de " + string.Join(" · ", failed)); // si salió bien, basta con que deje de girar
        }) { IsBackground = true }.Start();
    }

    void AddRepo()
    {
        string folder;
        picking = true;
        try { folder = FolderPicker.PickRepo(popup.Handle); }
        finally { picking = false; openedAt = Environment.TickCount; }
        if (folder == null) return;
        var found = GitRepos.Find(folder);
        var before = GitRepos.All();
        var fresh = found.Where(x => !before.Contains(x, StringComparer.OrdinalIgnoreCase)).ToList();
        if (fresh.Count == 0) { Notice("wt", found.Count == 0 ? "En esa carpeta no hay ningún repositorio de git" : "Ese repositorio ya está en la lista"); return; }
        GitRepos.Save(before.Concat(fresh));
        refreshRepos = true;
    }

    // Menú de tres puntos de un repositorio o worktree, alineado bajo su botón.
    void ToggleRepoMenu(RepoInfo r)
    {
        string key = "repo-menu:" + r.Path;
        bool same = menu.IsOpen && menu.Key == key;
        if (menu.IsOpen) CloseMenu();
        confirmDelete = null;
        if (same) return;
        var button = popup.ButtonRect("more:" + r.Path) ?? (ctxPoint.HasValue ? new Rectangle(ctxPoint.Value.X + (int)(220 * scale), ctxPoint.Value.Y - (int)(10 * scale), 1, 1) : (Rectangle?)null);
        if (!button.HasValue) return;
        menuOwner = "wt";
        menuButton = ctxPoint.HasValue ? Rectangle.Empty : button.Value;
        menu.S = scale;
        menu.Light = lightTheme;
        menu.OpenFor(key, new Rectangle(button.Value.Right - (int)(220 * scale), button.Value.Top, (int)(220 * scale), button.Value.Height), Native.ABE_TOP);
    }

    static void OpenTerminal(string dir)
    {
        try { Process.Start(new ProcessStartInfo("wt.exe", "-d \"" + dir + "\"") { UseShellExecute = true }); }
        catch { Process.Start(new ProcessStartInfo("cmd.exe") { WorkingDirectory = dir, UseShellExecute = true }); }
    }

    // Quita el worktree desde su repositorio principal (git no deja quitarlo desde adentro). Ya se confirmó en el
    // panel, así que también se descartan sus cambios sin commit. La rama no se borra.
    void RemoveWorktree(RepoInfo r)
    {
        lock (removingWorktrees) if (!removingWorktrees.Add(r.Path)) return;
        new Thread(() =>
        {
            string error = "";
            try
            {
                string common = Git(r.Path, "rev-parse --path-format=absolute --git-common-dir").Trim();
                string main = Path.GetDirectoryName(common.Replace('/', '\\').TrimEnd('\\'));
                GitRepos.Run(main, "worktree remove --force \"" + r.Path + "\"", 60000, out error);
            }
            catch (Exception ex) { error = ex.Message; }
            Program.Log(error == "" ? "Worktree eliminado: " + r.Path : "No se pudo eliminar el worktree " + r.Path + ": " + error);
            if (error != "") Notice("wt", "No se pudo eliminar " + r.Name + ": " + Fmt.Cut(error, 120));
            Safe(() => Prof.Time("repos: git status de cada repo", () => repos = LoadRepos(true))); // la línea desaparece en cuanto se elimina
            lock (removingWorktrees) removingWorktrees.Remove(r.Path);
        }) { IsBackground = true }.Start();
    }
}
