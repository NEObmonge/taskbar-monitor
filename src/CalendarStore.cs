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
// Las reuniones, guardadas por mes: las semanas cercanas se traen siempre y el resto, cuando se ven en el calendario.
class CalendarStore
{
    class Month { public List<Meeting> Items; public DateTime At; }

    readonly object gate = new object();
    readonly Dictionary<int, Month> months = new Dictionary<int, Month>();
    readonly HashSet<int> loading = new HashSet<int>();
    readonly Dictionary<int, DateTime> failed = new Dictionary<int, DateTime>();
    int version; // cambia con la cuenta: lo que venía en camino de la anterior se descarta
    volatile List<Meeting> all = new List<Meeting>();

    public Func<DateTime, DateTime, bool, List<Meeting>> Source; // desde, hasta y si hay que volver a pedirlo todo
    public List<Meeting> All { get { return all; } }             // todo lo cargado, en orden; otra lista cada vez que cambia

    public static int MonthOf(DateTime d) { return d.Year * 12 + d.Month - 1; }
    public static DateTime FirstOf(int month) { return new DateTime(month / 12, month % 12 + 1, 1); }

    public bool Has(int month) { lock (gate) return months.ContainsKey(month); }
    public bool Failed(int month) { lock (gate) return failed.ContainsKey(month) && !months.ContainsKey(month); }

    public void Clear()
    {
        lock (gate) { version++; months.Clear(); loading.Clear(); failed.Clear(); problems.Clear(); all = new List<Meeting>(); }
    }

    // Los meses de una semana atrás a dos adelante. Los demás se vuelven a pedir cuando se vean.
    public void Refresh()
    {
        lock (gate) { foreach (var m in months.Values) m.At = DateTime.MinValue; failed.Clear(); }
        Load(MonthOf(DateTime.Today.AddDays(-7)), MonthOf(DateTime.Today.AddDays(15)), true);
    }

    // El calendario está mostrando estos meses: trae, sin esperar, los que falten o tengan más de 10 minutos.
    public void Need(int from, int to)
    {
        int lo = int.MaxValue, hi = 0, mine;
        lock (gate)
        {
            if (months.Count == 0) return; // la primera carga es de Refresh
            var now = DateTime.UtcNow;
            for (int k = from; k <= to; k++)
            {
                Month m; DateTime at;
                if (loading.Contains(k) || (months.TryGetValue(k, out m) && (now - m.At).TotalMinutes < 10)) continue;
                if (failed.TryGetValue(k, out at) && (now - at).TotalSeconds < 30) continue;
                lo = Math.Min(lo, k); hi = Math.Max(hi, k);
            }
            if (hi == 0) return;
            for (int k = lo; k <= hi; k++) loading.Add(k);
            mine = version;
        }
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { Load(lo, hi, false); }
            catch (Exception ex)
            {
                Program.Log("Calendario, mes: " + ex.GetType().Name + ": " + ex.Message);
                lock (gate) if (mine == version) for (int k = lo; k <= hi; k++) failed[k] = DateTime.UtcNow;
            }
            finally { lock (gate) if (mine == version) for (int k = lo; k <= hi; k++) loading.Remove(k); }
        });
    }

    void Load(int lo, int hi, bool fresh)
    {
        int mine;
        lock (gate) mine = version;
        var list = Source(FirstOf(lo), FirstOf(hi + 1), fresh);
        lock (gate)
        {
            if (mine != version) return;
            for (int k = lo; k <= hi; k++)
            {
                DateTime from = FirstOf(k), to = FirstOf(k + 1);
                months[k] = new Month { At = DateTime.UtcNow, Items = list.Where(m => m.Start < to && (m.End > from || m.Start >= from)).ToList() };
                failed.Remove(k);
            }
            Rebuild();
        }
    }

    void Rebuild()
    {
        // Una que cruza de mes está en los dos.
        all = months.Values.SelectMany(m => m.Items).GroupBy(m => m.Id).Select(g => g.First()).OrderBy(m => m.Start).ThenBy(m => m.End).ToList();
    }

    readonly Dictionary<string, string> problems = new Dictionary<string, string>(); // respuestas que no se pudieron enviar, y por qué

    public string Problem(string id) { string why; lock (gate) return problems.TryGetValue(id, out why) ? why : ""; }
    public void SetProblem(string id, string why) { lock (gate) { if (why == "") problems.Remove(id); else problems[id] = why; } }

    // Cambia la respuesta a una reunión o a toda su serie, y devuelve cómo deshacerlo.
    public Action SetAnswer(Meeting m, bool series, string answer)
    {
        lock (gate)
        {
            var old = months.Values.SelectMany(x => x.Items).Where(x => series ? x.Series == m.Series : x.Id == m.Id).Distinct().Select(x => new { Item = x, x.Answer }).ToList();
            foreach (var o in old) o.Item.Answer = answer;
            Rebuild();
            return () => { lock (gate) { foreach (var o in old) o.Item.Answer = o.Answer; Rebuild(); } };
        }
    }
}
