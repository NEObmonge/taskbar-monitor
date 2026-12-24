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
// Quién es cada invitado: el nombre de su cuenta y, si es un grupo (como neoteam@…), las personas que lo forman.
static class Contacts
{
    static readonly object gate = new object();
    static readonly Dictionary<string, string> names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, List<string>> groups = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> asked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    static DateTime retryAt, namesAt; // namesAt: cuándo se vuelve a pedir el directorio
    static bool busy;
    static int version;

    public static string Name(string email) { string n; lock (gate) return names.TryGetValue(email, out n) ? n : ""; }
    public static List<string> Members(string email) { List<string> m; lock (gate) return groups.TryGetValue(email, out m) ? m : null; }

    // Google a veces manda el nombre de alguien en un evento y en otro no.
    public static void Learn(string email, string name)
    {
        if (email == "" || name == "" || name.Contains("@")) return;
        lock (gate) names[email] = name;
    }

    public static void Clear() { lock (gate) { version++; names.Clear(); groups.Clear(); asked.Clear(); namesAt = retryAt = DateTime.MinValue; } }

    // Averigua, sin esperar, lo que falte de estos correos. Cada uno se pregunta una sola vez.
    public static void Need(IEnumerable<string> emails)
    {
        List<string> fresh;
        bool directory;
        int mine;
        lock (gate)
        {
            var now = DateTime.UtcNow;
            if (busy || now < retryAt) return;
            fresh = emails.Where(e => e != "" && !asked.Contains(e)).Distinct(StringComparer.OrdinalIgnoreCase).Take(50).ToList();
            directory = Google.CanNames && now >= namesAt;
            if (fresh.Count == 0 && !directory) return;
            busy = true;
            mine = version;
        }
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                if (fresh.Count > 0)
                {
                    var found = Google.Groups(fresh);
                    lock (gate) if (mine == version) { foreach (var g in found) groups[g.Key] = g.Value; foreach (var e in fresh) asked.Add(e); }
                }
                if (directory)
                {
                    lock (gate) namesAt = DateTime.UtcNow.AddMinutes(1); // si falla, se vuelve a probar en un minuto
                    var people = Google.Directory();
                    lock (gate) if (mine == version) { foreach (var p in people) names[p.Key] = p.Value; namesAt = DateTime.UtcNow.AddDays(1); }
                }
            }
            catch (Exception ex) { Program.Log("Google, participantes: " + ex.Message); lock (gate) retryAt = DateTime.UtcNow.AddMinutes(1); }
            finally { lock (gate) busy = false; }
        });
    }
}
