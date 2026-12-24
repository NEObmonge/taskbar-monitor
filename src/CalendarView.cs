using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

// El contenido del panel de Calendario: la semana para elegir el día, la reunión de ahora (o la próxima) en una tarjeta
// grande, y la agenda del día con los ratos libres.
class CalendarView
{
    static readonly CultureInfo Es = new CultureInfo("es-ES");
    // Windows abrevia los días en español con dos letras.
    static readonly string[] Short = { "dom", "lun", "mar", "mié", "jue", "vie", "sáb" };

    public CalendarStore Store;
    public Func<int> Day;            // días desde hoy del día elegido
    public Action<int> Pick;
    public Func<string> Trouble;     // por qué no se pudo actualizar; vacío si todo va bien
    public Action<Meeting, bool, string> Answer; // la reunión, si es toda la serie y la respuesta
    public Action AllowAnswers;      // pide en Google el permiso para responder

    // Hasta dónde se puede ir: cuatro años para cada lado, completos.
    static int First { get { return (int)(new DateTime(DateTime.Today.Year - 4, 1, 1) - DateTime.Today).TotalDays; } }
    static int Last { get { return (int)(new DateTime(DateTime.Today.Year + 4, 12, 31) - DateTime.Today).TotalDays; } }

    static string Hour(DateTime t) { return Fmt.Hour(t); }

    static string Length(TimeSpan t)
    {
        int min = (int)Math.Round(t.TotalMinutes);
        return min < 60 ? min + " min" : min / 60 + " h" + (min % 60 > 0 ? " " + min % 60 + " min" : "");
    }

    static string DayName(int offset)
    {
        return offset == 0 ? "Hoy" : offset == 1 ? "Mañana" : offset == -1 ? "Ayer" : Fmt.Capital(DateTime.Today.AddDays(offset).ToString("dddd d 'de' MMMM", Es));
    }

    const int SoonMinutes = 10;

    public List<PanelLine> Lines()
    {
        var now = DateTime.Now;
        var all = Store.All;
        int day = Day();
        moving = Advance(day);
        var lines = new List<PanelLine> { PanelLine.Paint(DaysHeight, p => PaintDays(p, all, day)) };
        Load(day);
        if (Google.SignedIn) Contacts.Need(On(all, day).Concat(On(all, day + 1)).SelectMany(m => m.People).Select(x => x.Email).Distinct());
        string trouble = Trouble();
        int month = MonthOf(On(day));
        if (!Store.Has(month))
        {
            bool failed = trouble != "" || Store.Failed(month);
            lines.Add(PanelLine.Empty(failed ? Icons.Problem : Icons.Calendar, !failed ? "Cargando…" : trouble != "" ? trouble : "No se pudo cargar este mes"));
            return lines;
        }
        if (trouble != "") lines.Add(PanelLine.Muted(trouble + ". Se muestra lo último que se cargó."));
        var today = On(all, day);
        // Solo hoy: las que están en curso o empiezan en 10 minutos o menos y, si no hay, la próxima (o las próximas, si empiezan a la misma hora).
        var pending = day != 0 ? new List<Meeting>() : today.Where(m => !m.Whole && !m.Declined && m.End > now).ToList();
        var main = pending.Where(m => m.Start <= now.AddMinutes(SoonMinutes)).ToList();
        bool live = main.Count > 0;
        if (!live && pending.Count > 0) main = pending.Where(m => m.Start == pending[0].Start).ToList();
        if (main.Count > 0)
        {
            var head = PanelLine.Header(live ? "Ahora" : "Próxima");
            head.Right = live ? (main.Count > 1 ? main.Count.ToString() : "") : "en " + Fmt.Until(main[0].Start - now);
            lines.Add(head);
            lines.Add(PanelLine.Paint(p => main.Count * p.Double, p => PaintHero(p, main, now, live)));
        }
        var whole = today.Where(m => m.Whole).ToList();
        if (whole.Count > 0)
        {
            lines.Add(PanelLine.Header("Todo el día"));
            lines.Add(PanelLine.Paint(p => whole.Count * WholeHeight(p, whole), p => PaintWhole(p, whole, DateTime.Today.AddDays(day))));
        }
        var timed = today.Where(m => !m.Whole).ToList();
        if (timed.Count > main.Count) AddAgenda(lines, day == 0 ? "Hoy" : DayName(day), timed, main, day, now); // lo de arriba no se repite
        else if (timed.Count == 0 && whole.Count == 0) { lines.Add(PanelLine.Empty(Icons.Calendar, day == 0 ? "No tienes reuniones hoy" : "Sin reuniones")); return lines; }
        if (day == 0 && timed.Count > 0 && pending.Count == 0) lines.Add(PanelLine.Muted("No tienes más reuniones hoy"));
        if (day == 0)
        {
            var next = On(all, 1).Where(m => !m.Whole).ToList();
            if (next.Count > 0) AddAgenda(lines, "Mañana", next, new List<Meeting>(), 1, now);
        }
        return lines;
    }

    // Los meses que se ven: el del día (con los vecinos de la tira y mañana) y, expandido, el de la hoja con lo que asoma de
    // los de al lado. Mientras pasa de un mes a otro no se pide nada.
    void Load(int day)
    {
        int lo = MonthOf(On(Math.Max(First, day - 4))), hi = MonthOf(On(Math.Min(Last, day + 4)));
        Store.Need(lo, hi);
        if (expanded && scene.Mode == Mode.Days && Turn >= 1) Store.Need(Math.Max(LowMonth, scene.Month - 1), Math.Min(HighMonth, scene.Month + 1));
    }

    // Las rechazadas no se muestran, salvo las que se acaban de rechazar aquí: así se puede cambiar de idea.
    List<Meeting> On(List<Meeting> all, int offset)
    {
        var date = DateTime.Today.AddDays(offset);
        return all.Where(m => m.On(date) && (!m.Declined || refused.Contains(m.Id))).OrderBy(m => m.Start).ThenBy(m => m.End).ToList();
    }

    readonly HashSet<string> refused = new HashSet<string>();

    bool hidePast = true; // lo que ya pasó hoy

    // Cada vez que se abre el panel, lo que ya pasó sale oculto, sin animación.
    public void Opened() { refused.Clear(); hidePast = true; lastDay = int.MinValue; }

    int hideTick; float hideFrom; bool hideTo;
    const int HideMs = 170;
    float hidden; // cuánto se ocultó de lo que ya pasó, de 0 a 1

    void AddAgenda(List<PanelLine> lines, string title, List<Meeting> list, List<Meeting> above, int day, DateTime now)
    {
        var head = PanelLine.Header(title);
        head.Right = (list.Count - above.Count).ToString();
        var blocks = Blocks(list, above, now);
        var past = day == 0 ? Past(blocks, now) : new List<Block>();
        if (past.Count > 0)
        {
            bool hide = hidePast;
            head.Toggle = new PanelAction
            {
                Id = "hide-past", Icon = hide ? Icons.Collapsed : Icons.Expanded, Tip = hide ? "Mostrar las que ya pasaron" : "Ocultar las que ya pasaron",
                Run = () => hidePast = !hide
            };
        }
        lines.Add(head);
        lines.Add(PanelLine.Paint(p => blocks.Sum(b => HeightOf(p, b)) - past.Sum(b => HeightOf(p, b)) * hidden, p => PaintAgenda(p, blocks, day, now)));
    }

    // ---- Días: una tira con el elegido siempre al centro o, expandido, el mes completo. Al expandir, cada día de la tira
    // viaja hasta su lugar en el mes. Tocar el mes o el año del título cambia los días por la lista de meses o de años.
    enum Mode { Days, Months, Years }

    // Lo que ocupa el calendario expandido; al cambiar, uno se desvanece mientras entra el otro con un movimiento corto.
    struct Scene { public Mode Mode; public int Month; }

    bool expanded, moving;
    float open, shown;                       // 0 a 1 de expandido, y el día que está al centro de la tira
    Scene scene, before;
    int turnTick, turnX, turnY;              // cuándo empezó el último cambio y hacia dónde
    int lastDay = int.MinValue, tick;
    const int TurnMs = 280;

    static int MonthOf(DateTime d) { return CalendarStore.MonthOf(d); }
    static DateTime FirstOf(int month) { return CalendarStore.FirstOf(month); }
    static DateTime On(int offset) { return DateTime.Today.AddDays(offset); }
    int LowMonth { get { return MonthOf(On(First)); } }
    int HighMonth { get { return MonthOf(On(Last)); } }

    const float StripH = 92, Side = 44, LabelTop = 56, MonthTop = 84, MonthRow = 60, MonthH = MonthTop + 6 * MonthRow + 10;

    float Turn { get { return Anim.Clamp((Environment.TickCount - turnTick) / (float)TurnMs); } }

    void Go(Scene to, int x, int y)
    {
        before = scene; scene = to;
        turnTick = Environment.TickCount; turnX = x; turnY = y;
    }

    void GoMonth(int month)
    {
        month = Math.Max(LowMonth, Math.Min(HighMonth, month));
        if (month == scene.Month && scene.Mode == Mode.Days) return;
        Go(new Scene { Mode = scene.Mode, Month = month }, Math.Sign(month - scene.Month), 0);
    }

    void GoMode(Mode mode)
    {
        if (scene.Mode == mode) mode = Mode.Days; // tocarlo otra vez vuelve a los días
        Go(new Scene { Mode = mode, Month = scene.Month }, 0, mode == Mode.Days ? 1 : -1);
    }

    public PanelAction ExpandAction()
    {
        return new PanelAction
        {
            Id = "cal-expand", Icon = expanded ? "\uE70E" : Icons.Expanded, Tip = expanded ? "Ver menos" : "Ver el mes",
            Run = () =>
            {
                expanded = !expanded;
                // Arranca y termina siempre en el mes del día elegido: de ahí salen y ahí vuelven los días.
                scene = new Scene { Month = MonthOf(On(Day())) };
                turnTick = Environment.TickCount - TurnMs;
            }
        };
    }

    // Un paso de las animaciones. Si el panel no se estaba viendo, arranca ya en su lugar.
    bool Advance(int day)
    {
        int now = Environment.TickCount, dt = now - tick;
        bool fresh = lastDay == int.MinValue || dt > 1000 || dt < 0;
        tick = now;
        int month = MonthOf(On(day));
        if (fresh)
        {
            open = expanded ? 1 : 0; hidden = hideFrom = hidePast ? 1 : 0; hideTo = hidePast; shown = day; lastDay = day;
            scene = before = new Scene { Month = month };
            turnTick = now - TurnMs;
            return false;
        }
        if (day != lastDay) { lastDay = day; if (month != scene.Month || scene.Mode != Mode.Days) Go(new Scene { Month = month }, Math.Sign(month - scene.Month), 0); }
        float step = Math.Min(dt, 34);
        open = Anim.Approach(open, expanded ? 1 : 0, step, 85, 0.003f);
        shown = expanded || Math.Abs(day - shown) > 7 ? day : Anim.Approach(shown, day, step, 70, 0.004f);
        if (hideTo != hidePast) { hideTo = !hideTo; hideFrom = hidden; hideTick = now; }
        hidden = Lerp(hideFrom, hideTo ? 1 : 0, Anim.EaseOut((now - hideTick) / (float)HideMs)); // por reloj: dura lo mismo aunque un cuadro tarde
        return hidden != (hidePast ? 1 : 0) || open != (expanded ? 1 : 0) || shown != day || Turn < 1;
    }

    float DaysHeight(PaintContext p) { return (StripH + (MonthH - StripH) * open) * p.S; }

    bool There(int offset) { return offset >= First && offset <= Last; }
    static Color Alpha(Color c, float a) { return Color.FromArgb((int)(c.A * Anim.Clamp(a)), c); }
    static float Lerp(float a, float b, float t) { return a + (b - a) * t; }

    void PaintDays(PaintContext p, List<Meeting> all, int day)
    {
        if (moving) p.Again();
        Count(all);
        float s = p.S;
        p.Card(p.Box);
        // Las flechas: los dos extremos, de arriba abajo. Un día en la tira; en el mes, lo que se esté viendo.
        if (!expanded || scene.Mode != Mode.Years) for (int dir = -1; dir <= 1; dir += 2)
        {
            int to = dir;
            var r = new RectangleF(dir < 0 ? p.Box.X : p.Box.Right - Side * s, p.Box.Y, Side * s, p.Box.Height);
            string id = dir < 0 ? "cal-prev" : "cal-next";
            bool can = CanStep(day, dir);
            if (can && p.Hover(id)) p.Highlight(r);
            p.Glyph(dir < 0 ? Icons.Previous : Icons.Next, r, can ? p.Theme.Muted : Alpha(p.Theme.Muted, 0.35f));
            if (can) p.Hit(r, new PanelAction { Id = id, Run = () => Step(day, to) });
        }
        var inner = new RectangleF(p.Box.X + Side * s, p.Box.Y + 1, p.Box.Width - 2 * Side * s, p.Box.Height - 2);
        var state = p.G.Save();
        p.G.IntersectClip(inner);
        float turn = Turn;
        if (turn < 1 && expanded)
        {
            // El que sale se apaga en la primera mitad; el que entra llega desde el otro lado y frena.
            float t = Anim.EaseOut(turn), dist = 22 * s;
            PaintScene(p, before, inner, day, 1 - Anim.Clamp(turn * 3), -turnX * dist * t, turnY * 10 * s * t, false);
            PaintScene(p, scene, inner, day, Anim.Clamp(turn * 1.5f - 0.4f), turnX * dist * (1 - t), -turnY * 10 * s * (1 - t), false);
        }
        else PaintScene(p, scene, inner, day, 1, 0, 0, true);
        if (open > 0) PaintTitle(p, inner);
        p.G.Restore(state);
    }

    bool CanStep(int day, int dir)
    {
        if (!expanded) return There(day + dir);
        if (scene.Mode == Mode.Months) return dir < 0 ? scene.Month / 12 > LowMonth / 12 : scene.Month / 12 < HighMonth / 12;
        return dir < 0 ? scene.Month > LowMonth : scene.Month < HighMonth;
    }

    void Step(int day, int dir)
    {
        if (!expanded) Pick(day + dir);
        // Los meses son iguales todos los años: solo cambia el año del título.
        else if (scene.Mode == Mode.Months) scene.Month = Math.Max(LowMonth, Math.Min(HighMonth, scene.Month + 12 * dir));
        else GoMonth(scene.Month + dir);
    }

    // "Diciembre 2026": cada palabra se toca por separado.
    void PaintTitle(PaintContext p, RectangleF inner)
    {
        float s = p.S, alpha = Anim.Clamp(open * 2 - 1), h = 30 * s, y = p.Box.Y + 13 * s - (1 - open) * 10 * s;
        if (alpha <= 0) return;
        var first = FirstOf(scene.Month);
        string[] words = { Fmt.Capital(first.ToString("MMMM", Es)), first.Year.ToString() };
        var modes = new[] { Mode.Months, Mode.Years };
        float gap = 7 * s;
        float[] widths = { p.Width(words[0], p.Large), p.Width(words[1], p.Large) };
        float x = inner.X + (inner.Width - widths[0] - gap - widths[1]) / 2;
        for (int i = 0; i < 2; i++)
        {
            var mode = modes[i];
            p.Text(words[i], p.Large, Alpha(p.Theme.Text, alpha), new RectangleF((float)Math.Round(x) - 4 * s, y, widths[i] + 8 * s, h), StringAlignment.Center);
            if (scene.Mode == mode || p.Hover("cal-title" + i)) p.Pill(new RectangleF((float)Math.Round(x), (float)Math.Round(y + h - 3 * s), (float)Math.Round(widths[i]), 2 * s), Alpha(p.Theme.Text, alpha), 1 * s);
            if (expanded) p.Hit(new RectangleF(i == 0 ? x - 10 * s : x - gap / 2, y, widths[i] + 10 * s + gap / 2, h), new PanelAction { Id = "cal-title" + i, Run = () => GoMode(mode) });
            x += widths[i] + gap;
        }
    }

    void PaintScene(PaintContext p, Scene what, RectangleF inner, int day, float alpha, float dx, float dy, bool still)
    {
        if (alpha <= 0) return;
        if (what.Mode == Mode.Days) { PaintGrid(p, what.Month, inner, day, alpha, dx, dy, still); return; }
        // Los doce meses, o nueve años (el actual al centro y cuatro para cada lado, elijas el que elijas), en el lugar de los días.
        float s = p.S, w = inner.Width / 3, h = (MonthH - LabelTop - 14) * s / (what.Mode == Mode.Months ? 4 : 3);
        bool months = what.Mode == Mode.Months;
        for (int i = 0; i < (months ? 12 : 9); i++)
        {
            int year = months ? what.Month / 12 : DateTime.Today.Year - 4 + i, month = months ? year * 12 + i : year * 12 + what.Month % 12;
            bool can = months ? month >= LowMonth && month <= HighMonth : year >= LowMonth / 12 && year <= HighMonth / 12;
            bool chosen = months ? month == MonthOf(On(day)) : year == On(day).Year; // el del día elegido, aunque se esté viendo otro
            var cell = new RectangleF(inner.X + i % 3 * w + dx, p.Box.Y + LabelTop * s + i / 3 * h + dy, w, h);
            var pill = new RectangleF((float)Math.Round(cell.X + (w - 118 * s) / 2), (float)Math.Round(cell.Y + (h - 40 * s) / 2), 118 * s, 40 * s);
            string id = (months ? "month:" : "year:") + (months ? month : year);
            if (chosen) p.Pill(pill, Alpha(p.Theme.Active, alpha), 20 * s);
            else if (can && p.Hover(id)) p.Pill(pill, Alpha(p.Theme.Rule, alpha), 20 * s);
            p.Text(months ? Fmt.Capital(FirstOf(month).ToString("MMMM", Es)) : year.ToString(), chosen ? p.Bold : p.Body, Alpha(chosen ? p.Theme.Page : p.Theme.Text, alpha * (can ? 1 : 0.3f)), pill, StringAlignment.Center);
            if (can && still) p.Hit(cell, new PanelAction { Id = id, Run = () => Go(new Scene { Month = Math.Max(LowMonth, Math.Min(HighMonth, month)) }, 0, 1) });
        }
    }

    void PaintGrid(PaintContext p, int month, RectangleF inner, int day, float alpha, float dx, float dy, bool still)
    {
        float s = p.S, cell = inner.Width / 7, side = 34 * s, middle = inner.X + inner.Width / 2, stripY = p.Box.Y + 32 * s;
        var first = FirstOf(month);
        int start = (int)Math.Round((first.AddDays(-(((int)first.DayOfWeek + 6) % 7)) - DateTime.Today).TotalDays);
        bool ready = still && (expanded ? open > 0.9f : open < 0.1f);
        // Los que no estaban en la tira aparecen cuando los otros ya van llegando.
        float rest = Anim.Clamp(open * 1.7f - 0.7f);
        int lo = (int)Math.Floor(shown) - 4, hi = (int)Math.Ceiling(shown) + 4;
        bool strip = open < 1;

        Func<int, PointF> gridAt = o => { int i = o - start, row = (int)Math.Floor(i / 7f); return new PointF(inner.X + (i - row * 7 + 0.5f) * cell + dx, p.Box.Y + (MonthTop + row * MonthRow) * s + dy); };
        // La hoja entera se mueve junta: parte con el elegido al centro de la tira y termina en su lugar. Los días de la tira
        // que en el mes caen en otra semana se apagan ahí mismo y aparecen en la suya.
        int week = day - (((day - start) % 7 + 7) % 7);
        var own = gridAt(day);
        float moveX = strip ? (1 - open) * (middle - own.X) : 0, moveY = strip ? (1 - open) * (stripY - own.Y) : 0, leave = Anim.Clamp(1 - open * 3);
        Func<int, bool> sameWeek = o => o >= week && o < week + 7;
        Func<int, PointF> at = o => { var g = gridAt(o); return new PointF(g.X + moveX, g.Y + moveY); };
        Func<int, PointF> onRow = o => new PointF(own.X + moveX + (o - shown) * cell, own.Y + moveY);

        // Nombres de los días: siempre más apagados que los números. En la tira cada uno acompaña a su día.
        Color faint = Alpha(p.Theme.Muted, 0.7f);
        float labelY = p.Box.Y + Lerp(9, LabelTop, open) * s;
        if (open > 0) for (int i = 0; i < 7; i++) p.Text(Short[(i + 1) % 7], p.Meta, Alpha(faint, Math.Abs(week + i - day) <= 3 ? 1 : rest), new RectangleF(inner.X + i * cell + moveX, labelY, cell, 18 * s), StringAlignment.Center);
        for (int o = lo; o <= hi && leave > 0; o++)
            if (open == 0 || !sameWeek(o)) p.Text(Short[(int)On(o).DayOfWeek], p.Meta, Alpha(faint, leave), new RectangleF(onRow(o).X - cell / 2, labelY, cell, 18 * s), StringAlignment.Center);

        // El círculo del elegido: fijo al centro de la tira (los días pasan por debajo) y de ahí a su lugar en el mes.
        bool inGrid = day >= start && day < start + 42;
        if (strip || inGrid)
        {
            var c = at(day);
            using (var b = new SolidBrush(Alpha(p.Theme.Active, alpha))) p.G.FillEllipse(b, (float)Math.Round(c.X - side / 2), (float)Math.Round(c.Y), side, side);
        }

        int from = open > 0 ? Math.Min(start, lo) : lo, last = open > 0 ? Math.Max(start + 41, hi) : hi;
        for (int o = from; o <= last; o++) for (int pass = 0; pass < 2; pass++)
        {
            // Primero en su lugar del mes; después, si estaba en la tira y no le toca esa semana, el que se apaga.
            bool ghost = pass == 1, near3 = open == 0 || Math.Abs(o - shown) <= 3.5f;
            if (ghost ? !strip || leave <= 0 || o < lo || o > hi || !near3 || (open > 0 && sameWeek(o)) : open == 0 || o < start || o >= start + 42) continue;
            var d = On(o);
            float place = MonthOf(d) == month ? 1 : 0.35f;
            float dim = alpha * (There(o) ? 1 : 0.3f) * (ghost ? leave : sameWeek(o) && near3 ? Lerp(1, place, open) : place * (strip ? rest : 1));
            float near = open > 0 ? (o == day ? 1 : 0) : Anim.Clamp(1 - Math.Abs(o - shown));
            var c = ghost ? onRow(o) : at(o);
            if (strip && !ghost && !sameWeek(o)) dim *= Anim.Clamp((c.Y - labelY - 12 * s) / (16 * s)); // sin pisar los nombres de los días
            if (dim <= 0.01f) continue;
            var circle = new RectangleF((float)Math.Round(c.X - side / 2), (float)Math.Round(c.Y), side, side);
            string id = "day:" + o;
            if (near == 0 && There(o) && ready && p.Hover(id)) using (var b = new SolidBrush(Alpha(p.Theme.Rule, dim))) p.G.FillEllipse(b, circle);
            if (o == 0 && near < 1) using (var pen = new Pen(Alpha(p.Theme.Muted, dim * (1 - near)), 1.2f * s)) p.G.DrawEllipse(pen, RectangleF.Inflate(circle, -1 * s, -1 * s));
            p.Text(d.Day.ToString(), near > 0.5f || o == 0 ? p.Bold : p.Body, Alpha(Anim.Mix(p.Theme.Text, p.Theme.Page, near), near > 0 ? Math.Max(dim, alpha * near) : dim), circle, StringAlignment.Center);
            Dots(p, Timed(o), c.X, c.Y + 38 * s, Alpha(p.Theme.Muted, dim));
            if (There(o) && ready)
            {
                int to = o;
                var hit = expanded ? new RectangleF(c.X - cell / 2, c.Y - 5 * s, cell, MonthRow * s) : RectangleF.Intersect(inner, new RectangleF(c.X - cell / 2, p.Box.Y, cell, p.Box.Height));
                if (hit.Width > 1) p.Hit(hit, new PanelAction { Id = id, Run = () => Pick(to) });
            }
        }
    }

    static void Dots(PaintContext p, int n, float cx, float y, Color color)
    {
        n = Math.Min(3, n); // hasta tres: cuántas reuniones tiene
        float dot = 4 * p.S, step = 7 * p.S, x = cx - (n - 1) * step / 2 - dot / 2;
        for (int k = 0; k < n; k++) using (var b = new SolidBrush(color)) p.G.FillEllipse(b, x + k * step, y, dot, dot);
    }

    // Cuántas reuniones tiene cada día, contado una sola vez por lista.
    List<Meeting> counted;
    Dictionary<DateTime, int> counts;

    void Count(List<Meeting> all)
    {
        if (counted == all) return;
        counts = all.Where(m => !m.Whole && !m.Declined).GroupBy(m => m.Start.Date).ToDictionary(g => g.Key, g => g.Count());
        counted = all;
    }

    int Timed(int offset) { int n; return counts.TryGetValue(On(offset), out n) ? n : 0; }

    // ---- Reunión de ahora o próxima. Con varias a la vez, una debajo de la otra en la misma tarjeta.
    static readonly Color Soon = Color.FromArgb(239, 159, 39), Amber = Color.FromArgb(190, 135, 60);

    const float Join1 = 34;

    // El botón de una reunión, terminando en right (Unirse si está en "Ahora"; tu respuesta en las demás listas), y a su izquierda
    // los tres puntos, que salen solo con el mouse en la fila (o con su menú abierto). La fila en sí no hace nada al tocarla.
    // Devuelve dónde empiezan.
    float Buttons(PaintContext p, Meeting m, RectangleF row, float right, float middle, string kind)
    {
        float s = p.S, side = Join1 * s, y = (float)Math.Round(middle - side / 2);
        string zone = kind + "row:" + Key(m), main = kind + "main:" + Key(m), opts = kind + "opts:" + Key(m);
        bool over = p.Hover(zone) || p.Hover(main) || p.Hover(opts), join = kind == "now" && m.Link != "", answer = kind != "now" && CanReply(m);
        p.Hit(row, new PanelAction { Id = zone, Enabled = false });
        p.Menu(row, Actions(m));
        var at = new RectangleF((float)Math.Round(right - side), y, side, side);
        if (join) p.Capsule(at, Icons.Join, true, new PanelAction { Id = main, Tip = "Unirse", Run = Join(m).Run });
        if (answer) PaintReply(p, m, at, main);
        right += join || answer ? -side - 8 * s : 8 * s; // sin botón, el ícono de los puntos (no su zona de clic) termina alineado con el margen
        var acts = Actions(m).Where(a => a.Id != "join" || !join).ToList();
        if (acts.Count == 0) return right;
        var r = new RectangleF((float)Math.Round(right - side), y, side, side);
        if (over)
        {
            if (p.Hover(opts)) p.Pill(new RectangleF(r.X, r.Y, r.Width - 1, r.Height - 1), p.Tone.HasValue ? Color.FromArgb(56, p.Tone.Value) : p.Theme.Rule, (r.Height - 1) / 2);
            p.Glyph(Icons.More, r, p.Theme.Text);
        }
        p.Hit(r, new PanelAction { Id = opts, Run = () => p.OpenMenu(r, acts) });
        return r.X;
    }

    // Se responde solo lo que no ha empezado (o dura todo el día) y es una invitación leída de la cuenta de Google.
    static bool CanReply(Meeting m) { return m.Me != "" && (m.Whole ? m.End : m.Start) > DateTime.Now; }

    static readonly Color Yes = Color.FromArgb(46, 158, 91), No = Color.FromArgb(217, 66, 62), Maybe = Color.FromArgb(242, 184, 48);

    // Tu respuesta: el color y el ícono dicen cuál es, y al tocarlo se cambia. Sin respuesta, un botón neutro; si no se pudo enviar, el borde y el signo en rojo.
    void PaintReply(PaintContext p, Meeting m, RectangleF r, string id)
    {
        string error = Store.Problem(m.Id);
        var act = new PanelAction { Id = id, Run = () => p.OpenMenu(r, Replies(m)) };
        if (error != "") { act.Tip = error + ". Toca para intentarlo otra vez"; p.Round(r, "!", p.Theme.Card, No, No, act); }
        else if (m.Answer == "accepted") { act.Tip = "Aceptada"; p.Round(r, "\uE73E", Yes, null, Color.White, act); }
        else if (m.Declined) { act.Tip = "Rechazada"; p.Round(r, "\uE711", No, null, Color.White, act); }
        else if (m.Answer == "tentative") { act.Tip = "Quizás"; p.Round(r, "\uE897", Maybe, null, Color.FromArgb(40, 30, 0), act); }
        else { act.Tip = "Responder"; p.Capsule(r, "\uE97A", false, act); }
    }

    void PaintHero(PaintContext p, List<Meeting> list, DateTime now, bool live)
    {
        float s = p.S;
        p.Card(p.Box);
        for (int i = 0; i < list.Count; i++)
        {
            var row = new RectangleF(p.Box.X, p.Box.Y + i * p.Double, p.Box.Width, p.Double);
            PaintMeeting(p, list[i], now, row, live ? "now" : "next");
            if (i > 0) p.Rule(p.Box.X + 14 * s, p.Box.Right - 14 * s, row.Y - 1);
        }
    }

    // ---- Todo el día
    // Con botones de respuesta las filas son más altas, para que tengan el mismo aire arriba y abajo.
    static float WholeHeight(PaintContext p, List<Meeting> list) { return list.Any(CanReply) ? (float)Math.Round(Join1 * p.S + 2 * p.Pad) : p.Single; }

    void PaintWhole(PaintContext p, List<Meeting> list, DateTime date)
    {
        float s = p.S, x = p.Box.X + 14 * s, right = p.Box.Right - 14 * s, h = WholeHeight(p, list);
        p.Card(p.Box);
        for (int i = 0; i < list.Count; i++)
        {
            var m = list[i];
            var row = new RectangleF(p.Box.X, p.Box.Y + i * h, p.Box.Width, h);
            float end = Buttons(p, m, row, right, row.Y + row.Height / 2, "whole") - 8 * s;
            string note = Notes(m, Span(m, date));
            float w = Math.Min(p.Width(m.Title, p.Body) + 4 * s, end - x), after = p.Width(note, p.Meta) + 4 * s;
            if (note != "") w = Math.Max(Math.Min(w, end - x - after - 12 * s), 60 * s);
            p.Text(m.Title, p.Body, Color.FromArgb(m.Declined ? 120 : 255, p.Theme.Text), new RectangleF(x, row.Y, w, row.Height), StringAlignment.Near);
            p.Text(note, p.Meta, p.Theme.Muted, new RectangleF(x + w + 8 * s, row.Y + 1 * s, end - x - w - 8 * s, row.Height), StringAlignment.Near);
            if (i > 0) p.Rule(x, right, row.Y);
        }
    }

    // En una de varios días, cuál es este; si tiene hora, desde o hasta cuándo.
    static string Span(Meeting m, DateTime date)
    {
        int days = (int)Math.Ceiling((m.End - m.Start.Date).TotalDays), day = (date - m.Start.Date).Days + 1;
        if (days < 2) return "";
        if (!m.AllDay && day == 1) return "desde las " + Hour(m.Start);
        if (!m.AllDay && day == days) return "hasta las " + Hour(m.End);
        return "día " + day + " de " + days;
    }

    // Lo que va en tenue: algo propio de la lista y la sala.
    static string Notes(Meeting m, string first)
    {
        var notes = new[] { first, m.Link == "" ? m.Place : "" };
        return string.Join("  ·  ", notes.Where(n => n != ""));
    }

    static string Key(Meeting m) { return m.Id; }

    // ---- Agenda: las reuniones del día que no están ya arriba, y entre las que vienen, los ratos libres de media hora o más.
    class Block { public Meeting Meeting; public string Free; public bool Clash; } // Clash: se cruza con otra (o, un rato libre, queda entre dos así)

    static float HeightOf(PaintContext p, Block b) { return b.Meeting != null ? p.Double : 18 * p.S; }

    static List<Block> Blocks(List<Meeting> list, List<Meeting> above, DateTime now)
    {
        var blocks = new List<Block>();
        DateTime until = DateTime.MinValue;
        foreach (var m in list)
        {
            if (!above.Contains(m))
            {
                var last = blocks.LastOrDefault();
                // Cruzarse también cuenta con las que se ven arriba; lo que ya pasó, no.
                var block = new Block { Meeting = m, Clash = !m.Declined && m.End > now && list.Any(o => o != m && !o.Declined && o.End > now && o.Start < m.End && o.End > m.Start) };
                if (last != null && last.Meeting.End > now && (m.Start - until).TotalMinutes >= 30) blocks.Add(new Block { Free = Length(m.Start - until), Clash = last.Clash && block.Clash });
                blocks.Add(block);
            }
            if (!m.Declined && m.End > until) until = m.End;
        }
        return blocks;
    }

    // Lo que ya pasó hoy, desde el principio de la lista: es lo que se oculta.
    static List<Block> Past(List<Block> blocks, DateTime now) { return blocks.TakeWhile(b => b.Meeting != null && b.Meeting.End <= now).ToList(); }

    void PaintAgenda(PaintContext p, List<Block> blocks, int day, DateTime now)
    {
        if (p.Box.Height < 2) return; // todo oculto
        float s = p.S, x = p.Box.X + 14 * s, right = p.Box.Right - 14 * s;
        float text = x + TimesWidth(p);
        // Al ocultar lo que ya pasó, la lista sube por detrás del borde de la tarjeta.
        float y = p.Box.Y - (day == 0 ? Past(blocks, now).Sum(b => HeightOf(p, b)) * hidden : 0), top = y, from = float.NaN;
        p.Card(p.Box);
        var state = p.G.Save();
        p.G.IntersectClip(p.Box);
        // Las que se cruzan van sobre un mismo fondo, de borde a borde y sin texto.
        for (int i = 0; i < blocks.Count; i++)
        {
            if (blocks[i].Clash && float.IsNaN(from)) from = top;
            top += HeightOf(p, blocks[i]);
            if (float.IsNaN(from) || (i + 1 < blocks.Count && blocks[i + 1].Clash)) continue;
            p.Band(new RectangleF(p.Box.X, from, p.Box.Width, top - from), Color.FromArgb(38, Soon));
            from = float.NaN;
        }
        for (int i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            float h = HeightOf(p, block), at = y;
            y += h;
            if (y <= p.Box.Y + 1) continue; // oculto
            p.Tone = block.Clash ? Amber : (Color?)null;
            if (block.Free != null)
            {
                // Un rato libre: una línea punteada con cuánto dura.
                float ly = (float)Math.Round(at + h / 2) + 0.5f, w = p.Width(block.Free, p.Meta);
                using (var pen = new Pen(block.Clash ? Color.FromArgb(130, Amber) : Color.FromArgb(110, p.Theme.Muted), 1) { DashStyle = DashStyle.Custom, DashPattern = new[] { 3f, 4f } })
                {
                    p.G.DrawLine(pen, x, ly, text - 10 * s, ly);
                    p.G.DrawLine(pen, text + w + 10 * s, ly, right, ly);
                }
                p.Text(block.Free, p.Meta, Color.FromArgb(190, p.Theme.Muted), new RectangleF(text, at, w + 4 * s, h), StringAlignment.Near);
            }
            else PaintMeeting(p, block.Meeting, now, new RectangleF(p.Box.X, at, p.Box.Width, h), "day");
            // Separador solo entre dos reuniones seguidas; un rato libre ya separa.
            if (block.Meeting != null && i + 1 < blocks.Count && blocks[i + 1].Meeting != null) p.Rule(x, right, y - 1, block.Clash && blocks[i + 1].Clash ? Color.FromArgb(48, Amber) : p.Theme.Rule);
        }
        p.Tone = null;
        p.G.Restore(state);
    }

    // La columna de las horas, igual en todas las listas para que los títulos queden alineados.
    static float TimesWidth(PaintContext p) { return p.Width("12:00\u00A0p.m.", p.Bold) + 20 * p.S; }

    // El título en el renglón de la hora de inicio. Debajo, cuánto dura y la sala;
    // arriba en "Ahora" (kind "now"), cuánto va o cuánto falta para que empiece.
    void PaintMeeting(PaintContext p, Meeting m, DateTime now, RectangleF row, string kind)
    {
        float s = p.S, x = row.X + 14 * s, times = TimesWidth(p) - 10 * s, text = x + TimesWidth(p);
        bool past = m.End <= now || m.Declined, top = kind == "now";
        Color strong = Color.FromArgb(past ? 120 : 255, p.Theme.Text), soft = Color.FromArgb(past ? 120 : 255, p.Theme.Muted); // lo que ya pasó queda apagado
        float first = row.Y + p.Pad, under = first + p.Line + p.Gap;
        float end = Buttons(p, m, row, row.Right - 14 * s, row.Y + row.Height / 2, kind) - 8 * s;
        p.Text(Hour(m.Start), p.Bold, strong, new RectangleF(x, first, times, p.Line), StringAlignment.Near);
        p.Text(Hour(m.End), p.Meta, soft, new RectangleF(x, under, times, p.Line), StringAlignment.Near);
        p.Text(m.Title, p.Bold, strong, new RectangleF(text, first, end - text, p.Line), StringAlignment.Near);
        if (top && m.Start <= now)
        {
            float thick = 5 * s, done = (float)Math.Max(0, Math.Min(1, (now - m.Start).TotalSeconds / (m.End - m.Start).TotalSeconds));
            var track = new RectangleF(text, (float)Math.Round(under + (p.Line - thick) / 2), end - text, thick);
            p.Pill(track, p.Theme.Rule, thick / 2);
            p.Pill(new RectangleF(track.X, track.Y, Math.Max(thick, track.Width * done), thick), p.Theme.Active, thick / 2);
            return;
        }
        p.Text(Notes(m, top ? "Empieza en " + Fmt.Until(m.Start - now) : Length(m.End - m.Start)), p.Meta, soft, new RectangleF(text, under, end - text, p.Line), StringAlignment.Near);
    }

    // ---- Acciones
    static PanelAction Join(Meeting m) { return new PanelAction { Id = "hero-join", Run = () => BrowserTabs.Open(m.Link, BrowserTabs.HintFor(m.Link)) }; }

    List<PanelAction> Replies(Meeting m)
    {
        if (!Google.CanAnswer) return new List<PanelAction> { new PanelAction { Id = "allow", Section = "Responder", Icon = Icons.Open, Label = "Dar permiso en Google", Run = AllowAnswers } };
        var list = Choices(m, false);
        if (m.Series != "") list.Add(new PanelAction { Id = "answer-all", Icon = "\uE8EE", Label = "Toda la serie", SeparatorBefore = true, Children = () => Choices(m, true) });
        return list;
    }

    List<PanelAction> Choices(Meeting m, bool series)
    {
        return new[] { "accepted", "tentative", "declined" }.Select(to => new PanelAction
        {
            Id = "answer:" + to, Section = to != "accepted" ? null : series ? "Responder la serie" : "Responder", Label = to == "accepted" ? "Sí" : to == "tentative" ? "Quizás" : "No", Checked = !series && m.Answer == to,
            Run = () => { if (to == "declined") refused.Add(m.Id); Answer(m, series, to); }
        }).ToList();
    }

    // Los invitados, separados por lo que respondieron; dentro de cada grupo, primero quien organiza.
    List<PanelAction> Guests(Meeting m)
    {
        var list = new List<PanelAction>();
        var people = Everyone(m);
        string[,] groups = { { "accepted", "Sí" }, { "declined", "No" }, { "tentative", "Quizás" }, { "", "Sin responder" } };
        for (int i = 0; i < groups.GetLength(0); i++)
        {
            string answer = groups[i, 0];
            // Tu respuesta se toma de la reunión: así cambia al instante cuando respondes.
            Func<Person, string> said = x => x.Me && m.Answer != "" ? m.Answer : x.Answer;
            var some = people.Where(x => answer != "" ? said(x) == answer : said(x) != "accepted" && said(x) != "declined" && said(x) != "tentative")
                .OrderByDescending(x => x.Organizer).ThenBy(x => NameOf(m, x), StringComparer.CurrentCultureIgnoreCase).ToList();
            for (int k = 0; k < some.Count; k++)
                list.Add(new PanelAction { Id = "guest:" + some[k].Email, Section = k == 0 ? groups[i, 1] : null, SectionCount = some.Count.ToString(), Label = NameOf(m, some[k]), Value = some[k].Organizer ? "Organiza" : null });
        }
        if (Google.SignedIn && !Google.CanNames) list.Add(new PanelAction { Id = "names", Icon = Icons.Open, Label = "Ver los nombres (permiso en Google)", SeparatorBefore = true, Run = AllowAnswers });
        else if (Google.SignedIn && Google.NamesFix != "") list.Add(new PanelAction { Id = "names", Icon = Icons.Open, Label = "Activar los nombres (People API)", SeparatorBefore = true, Run = () => Native.OpenWeb(Google.NamesFix) });
        return list;
    }

    // Un grupo se cambia por sus personas. Quien ya respondió por su cuenta viene aparte en la invitación, y ahí se queda.
    static List<Person> Everyone(Meeting m)
    {
        var list = m.People.Where(x => Contacts.Members(x.Email) == null).ToList();
        var seen = new HashSet<string>(list.Select(x => x.Email), StringComparer.OrdinalIgnoreCase);
        foreach (var group in m.People)
            foreach (var email in Contacts.Members(group.Email) ?? new List<string>())
                if (seen.Add(email)) list.Add(new Person { Name = "", Email = email, Answer = "needsAction", Me = email.Equals(m.Me, StringComparison.OrdinalIgnoreCase) });
        return list;
    }

    // El nombre de su cuenta; si no se conoce, el correo, sin el dominio si es de tu misma empresa.
    static string NameOf(Meeting m, Person who)
    {
        if (who.Me) return "Tú";
        string known = Contacts.Name(who.Email);
        if (known != "" || who.Name != "") return known != "" ? known : who.Name;
        int at = who.Email.IndexOf('@');
        return at > 0 && m.Me.EndsWith(who.Email.Substring(at), StringComparison.OrdinalIgnoreCase) ? who.Email.Substring(0, at) : who.Email;
    }

    List<PanelAction> Actions(Meeting m)
    {
        var list = new List<PanelAction>();
        if (m.Link != "")
        {
            list.Add(new PanelAction { Id = "join", Icon = Icons.Join, Label = "Unirse", Run = Join(m).Run });
            list.Add(new PanelAction { Id = "copy-link", Icon = "\uE71B", Label = "Copiar enlace", SeparatorBefore = true, Run = () => Clipboard.SetText(m.Link) });
        }
        if (m.EventUrl != "") list.Add(new PanelAction { Id = "open", Icon = Icons.Open, Label = "Abrir en Google Calendar", SeparatorBefore = m.Link == "", Run = () => Native.OpenWeb(m.EventUrl) });
        if (m.People.Count > 1) list.Add(new PanelAction { Id = "people", Icon = "\uE716", Label = "Participantes", Value = Everyone(m).Count.ToString(), SeparatorBefore = true, Children = () => Guests(m) });
        return list;
    }
}

// Lo que recibe una línea que se dibuja sola: dónde, con qué colores y letras, y cómo registrar sus zonas de clic.
class PaintContext
{
    public Graphics G;
    public RectangleF Box;
    public float S;
    public Color? Tone; // sobre un fondo de color, los botones toman ese color
    public float Pad, Line, Gap, Single; // los espacios de las demás listas (Jira, Git): arriba y abajo, un renglón, entre renglones y una fila de un renglón
    public float Double { get { return (float)Math.Round(2 * Pad + 2 * Line + Gap); } } // una fila de dos renglones
    public Theme Theme;
    public Font Body, Bold, Meta, Large, Icon;
    public Func<string, bool> Hover;
    public Action<RectangleF, PanelAction> Hit;
    public Action<RectangleF, string> Tip;
    public Action<RectangleF, List<PanelAction>> Menu;
    public Func<string, Font, float> Width;
    public Action<string, RectangleF, Color> Glyph;
    public Action<RectangleF, List<PanelAction>> OpenMenu; // el menú de clic derecho, debajo de un botón
    public Action Again; // hay una animación en curso: otro cuadro enseguida

    public void Card(RectangleF r) { Shape(r, Theme.Card, true); }

    void Shape(RectangleF r, Color fill, bool edge)
    {
        using (var path = Outline(r))
        {
            using (var b = new SolidBrush(fill)) G.FillPath(b, path);
            if (edge) using (var p = new Pen(Theme.Edge, 1)) G.DrawPath(p, path);
        }
    }

    GraphicsPath Outline(RectangleF r) { return Native.RoundRect(new RectangleF((float)Math.Round(r.X), (float)Math.Round(r.Y), (float)Math.Round(r.Width) - 1, (float)Math.Round(r.Height) - 1), 8 * S); }

    // Fondo de una franja, de borde a borde: la forma de la tarjeta recortada a esa franja.
    public void Highlight(RectangleF row) { Band(row, Theme.Hover); }

    public void Band(RectangleF row, Color fill)
    {
        var state = G.Save();
        G.IntersectClip(new RectangleF(row.X, (float)Math.Round(row.Y), row.Width, (float)Math.Round(row.Height)));
        Shape(Box, fill, true);
        G.Restore(state);
    }

    public void Rule(float x0, float x1, float y) { Rule(x0, x1, y, Theme.Rule); }

    public void Rule(float x0, float x1, float y, Color color)
    {
        var mode = G.SmoothingMode;
        G.SmoothingMode = SmoothingMode.None;
        using (var p = new Pen(color, 1)) G.DrawLine(p, (float)Math.Round(x0), (float)Math.Round(y), (float)Math.Round(x1), (float)Math.Round(y));
        G.SmoothingMode = mode;
    }

    // Una línea de texto centrada en alto; si no entra, termina en "…" y el tooltip la muestra entera.
    public void Text(string text, Font font, Color color, RectangleF r, StringAlignment align)
    {
        if (string.IsNullOrEmpty(text) || r.Width <= 0) return;
        var fmt = new StringFormat(StringFormat.GenericTypographic) { Alignment = align, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
        using (var b = new SolidBrush(color)) G.DrawString(text, font, b, r, fmt);
        if (Width(text, font) > r.Width) Tip(r, text);
    }

    public void Pill(RectangleF r, Color fill, float radius)
    {
        using (var path = Native.RoundRect(r, radius)) using (var b = new SolidBrush(fill)) G.FillPath(b, path);
    }

    // Botón redondo de un color, para un estado.
    public void Round(RectangleF r, string icon, Color fill, Color? line, Color ink, PanelAction act)
    {
        if (Hover(act.Id)) fill = Anim.Mix(fill, line ?? Theme.Card, line.HasValue ? 0.12f : 0.15f);
        using (var path = Native.RoundRect(new RectangleF(r.X, r.Y, r.Width - 1, r.Height - 1), (r.Height - 1) / 2))
        {
            using (var b = new SolidBrush(fill)) G.FillPath(b, path);
            if (line.HasValue) using (var p = new Pen(line.Value, 1.5f * S)) G.DrawPath(p, path);
        }
        if (icon == "!")
        {
            // El de la fuente de íconos es solo el contorno: este va relleno.
            float x = r.X + (r.Width - 1) / 2, y = r.Y + (r.Height - 1) / 2, w = 3 * S;
            Pill(new RectangleF(x - w / 2, y - 7.5f * S, w, 9.5f * S), ink, w / 2);
            using (var b = new SolidBrush(ink)) G.FillEllipse(b, x - 1.8f * S, y + 4 * S, 3.6f * S, 3.6f * S);
        }
        else Glyph(icon, r, ink);
        Hit(r, act);
    }

    // Botón redondo, como los del encabezado; strong: relleno, para la acción principal.
    public void Capsule(RectangleF r, string icon, bool strong, PanelAction act)
    {
        r = new RectangleF((float)Math.Round(r.X), (float)Math.Round(r.Y), (float)Math.Round(r.Width), (float)Math.Round(r.Height));
        bool over = Hover(act.Id);
        Color fill = strong ? (over ? Anim.Mix(Theme.Active, Theme.Card, 0.15f) : Theme.Active) : Tone.HasValue ? Color.FromArgb(over ? 56 : 22, Tone.Value) : over ? Theme.Rule : Theme.Card, ink = strong ? Theme.Page : Theme.Text;
        using (var path = Native.RoundRect(new RectangleF(r.X, r.Y, r.Width - 1, r.Height - 1), (r.Height - 1) / 2))
        {
            using (var b = new SolidBrush(fill)) G.FillPath(b, path);
            if (!strong) using (var p = new Pen(Tone.HasValue ? Color.FromArgb(80, Tone.Value) : Theme.FieldLine, 1)) G.DrawPath(p, path);
        }
        Glyph(icon, r, ink);
        Hit(r, act);
    }
}
