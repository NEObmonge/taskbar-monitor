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

// El cambio de un panel a otro: el contenido se desliza y los botones del encabezado se transforman.
partial class InfoPopup
{
    // Guarda el contenido que sale, sin la barra de desplazamiento ni nada iluminado.
    public void PrepareSwap(int dir)
    {
        StopSwap();
        if (!IsOpen) return;
        scrollTick = -100000;
        hoverId = textTip = null;
        Frame();
        swapOld = new Layer();
        using (swapOld.Begin(lastW, lastH)) { }
        layer.CopyTo(swapOld, 0, 0, lastW, lastH, 0, 0);
        lookOld = look;
        swapDir = dir;
    }

    // Lo que hay en el encabezado, para animarlo al cambiar de panel: cada botón con su papel (el de abrir, el de
    // actualizar, y los demás por orden desde la derecha).
    class HeaderButton { public string Role, Icon, Caption; public RectangleF Rect; public bool Enabled, Field; }
    class HeaderLook { public List<HeaderButton> Buttons = new List<HeaderButton>(); public RectangleF Pin; public bool PinOn; }
    HeaderLook look = new HeaderLook(), lookOld;

    float Presence(PanelAction act)
    {
        if (act.Shown == null) return 1;
        bool on = act.Shown();
        int now = Environment.TickCount, length = (int)(SwapMs * 0.62f);
        KeyValuePair<bool, int> was;
        // Al abrir o al llegar desde otro panel ya está en su lugar.
        if (snapshotPath != null || !presence.TryGetValue(act.Id, out was) || presenceFor != Key || now - openTick < 100) { presenceFor = Key; presence[act.Id] = new KeyValuePair<bool, int>(on, now - length); return on ? 1 : 0; }
        if (was.Key != on) presence[act.Id] = was = new KeyValuePair<bool, int>(on, now);
        float t = Anim.Clamp((now - was.Value) / (float)length);
        if (t < 1) busyShown = true;
        return on ? Glide(t) : 1 - Glide(t);
    }
    string presenceFor;

    void NoteButton(PanelAction act, RectangleF rect, string caption)
    {
        string role = act.Id.StartsWith("primary:") ? "abrir" : act.Id.StartsWith("refresh:") ? "actualizar" : "otro" + look.Buttons.Count(b => b.Role.StartsWith("otro"));
        look.Buttons.Add(new HeaderButton { Role = role, Icon = act.Icon, Caption = caption, Rect = rect, Enabled = act.Enabled });
    }

    static float Mid(float a, float b, float t) { return a + (b - a) * t; }

    // Un cuadro del encabezado. Un botón que está en los dos paneles se mueve y cambia de ancho hasta su lugar nuevo, y si
    // cambia su ícono o su texto, cambia por dentro sin que el botón desaparezca. Los que solo están en uno crecen o se
    // achican, de a uno.
    static void DrawHeader(Graphics g, HeaderLook from, HeaderLook to, float x, float S, Theme theme, Font icons, Font body)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        var line = new StringFormat(StringFormat.GenericTypographic) { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        Func<HeaderButton, RectangleF> glyphOf = b => b.Field ? new RectangleF(b.Rect.X, b.Rect.Y, 32 * S, b.Rect.Height) : b.Caption == null ? b.Rect : new RectangleF(b.Rect.X + 9 * S, b.Rect.Y, 18 * S, b.Rect.Height);
        int alone = 0;
        foreach (string role in from.Buttons.Select(b => b.Role).Union(to.Buttons.Select(b => b.Role)).ToList())
        {
            var a = from.Buttons.FirstOrDefault(b => b.Role == role);
            var z = to.Buttons.FirstOrDefault(b => b.Role == role);
            RectangleF r, ga, gz;
            float show = 1, zoom = 1, t = Glide(x);
            if (a != null && z != null)
            {
                // En píxeles enteros: el texto se movería a saltos entre píxel y píxel.
                float left = (float)Math.Round(Mid(a.Rect.X, z.Rect.X, t)), right = (float)Math.Round(Mid(a.Rect.Right, z.Rect.Right, t));
                r = new RectangleF(left, a.Rect.Y, right - left, a.Rect.Height);
                ga = glyphOf(a); gz = glyphOf(z);
                // El ícono va pegado a su botón mientras este se mueve.
                float off = (float)Math.Round(Mid(ga.X - a.Rect.X, gz.X - z.Rect.X, t)), gw = Mid(ga.Width, gz.Width, t);
                ga = gz = new RectangleF(r.X + off, r.Y, gw, r.Height);
            }
            else
            {
                float delay = 0.14f * alone++;
                float own = Glide(Anim.Clamp((x - delay) / 0.62f));
                show = a != null ? 1 - own : own;
                var b = a ?? z;
                zoom = 0.55f + 0.45f * show;
                r = b.Rect;
                ga = gz = glyphOf(b);
                t = a != null ? 0 : 1;
            }
            if (show <= 0.01f) continue;
            var whole = g.Save();
            if (zoom != 1)
            {
                g.TranslateTransform(r.X + r.Width / 2, r.Y + r.Height / 2);
                g.ScaleTransform(zoom, zoom);
                g.TranslateTransform(-r.X - r.Width / 2, -r.Y - r.Height / 2);
            }
            using (var path = Native.RoundRect(new RectangleF(r.X, r.Y, r.Width - 1, r.Height - 1), (r.Height - 1) / 2))
            {
                using (var b = new SolidBrush(Anim.Fade(theme.Card, show))) g.FillPath(b, path);
                using (var p = new Pen(Anim.Fade(theme.Edge, show), 1)) g.DrawPath(p, path);
                var state = g.Save();
                g.SetClip(path, CombineMode.Intersect);
                float leave = Anim.Clamp(1 - 2.2f * t), enter = Anim.Clamp(2.2f * t - 1.2f);
                bool sameIcon = a != null && z != null && a.Icon == z.Icon, sameText = a != null && z != null && a.Caption == z.Caption;
                Action<HeaderButton, RectangleF, float, float> icon = (b, box, alpha, dy) =>
                {
                    if (b == null || alpha <= 0) return;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    using (var ink = new SolidBrush(Anim.Fade(b.Enabled ? theme.Text : Color.FromArgb(70, theme.Text), alpha * show)))
                        g.DrawString(b.Icon, icons, ink, new RectangleF(box.X, box.Y + 1 + dy, box.Width, box.Height), center);
                };
                Action<HeaderButton, float, float> text = (b, alpha, dy) =>
                {
                    if (b == null || b.Caption == null || alpha <= 0) return;
                    g.TextRenderingHint = Theme.Hint;
                    using (var ink = new SolidBrush(Anim.Fade(theme.Text, alpha * show)))
                        g.DrawString(b.Caption, body, ink, new RectangleF(r.X + 32 * S, r.Y + dy, 400 * S, r.Height), line);
                };
                // La × de la búsqueda expandida, pegada al final.
                Action<HeaderButton, float> cross = (b, alpha) =>
                {
                    if (b == null || !b.Field || alpha <= 0) return;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    using (var ink = new SolidBrush(Anim.Fade(theme.Muted, alpha * show))) g.DrawString(Icons.Cancel, icons, ink, new RectangleF(r.Right - 32 * S, r.Y + 1, 32 * S, r.Height), center);
                };
                cross(a, leave); cross(z, enter);
                // El que sale sube y se desvanece; el que entra llega desde abajo.
                if (sameIcon) icon(z, gz, 1, 0); else { icon(a, ga, leave, -7 * S * (1 - leave)); icon(z, gz, enter, 7 * S * (1 - enter)); }
                if (sameText) text(z, 1, 0); else { text(a, leave, -7 * S * (1 - leave)); text(z, enter, 7 * S * (1 - enter)); }
                g.Restore(state);
            }
            g.Restore(whole);
        }
        // La chincheta, por encima del título y sin fondo.
        if (from.Pin.Width > 0 && to.Pin.Width > 0)
            PinIcon.Draw(g, new RectangleF(Mid(from.Pin.X, to.Pin.X, Glide(x)), to.Pin.Y + S, to.Pin.Width, to.Pin.Height), icons, to.PinOn, theme.Muted);
    }

    void StopSwap()
    {
        swapCancel = true;
        if (swapThread != null) swapThread.Join(300);
        swapThread = null;
        swapping = swapCancel = false;
        if (swapOld != null) { swapOld.Dispose(); swapOld = null; }
    }

    // Arranca despacio, acelera y frena largo, como las transiciones de iOS: curva de Bézier (0.5, 0, 0.1, 1).
    public static float Glide(float x)
    {
        if (x <= 0) return 0;
        if (x >= 1) return 1;
        float lo = 0, hi = 1, t = x;
        for (int i = 0; i < 18; i++)
        {
            t = (lo + hi) / 2;
            float bx = 3 * (1 - t) * (1 - t) * t * 0.5f + 3 * (1 - t) * t * t * 0.1f + t * t * t;
            if (bx < x) lo = t; else hi = t;
        }
        return 3 * (1 - t) * t * t + t * t * t;
    }

    void StartSwap(Color back)
    {
        int w = lastW, h = lastH, top = HeaderHeight, dir = swapDir;
        IntPtr hwnd = Handle;
        Layer before = swapOld, after = new Layer(), blank = new Layer(), screen = new Layer();
        swapOld = null;
        using (after.Begin(w, h)) { }
        layer.CopyTo(after, 0, 0, w, h, 0, 0);
        using (var b = blank.Begin(w, h)) using (var g = Graphics.FromImage(b)) g.Clear(back);
        var canvas = screen.Begin(w, h);
        after.CopyTo(screen, 0, 0, w, h, 0, 0);
        HeaderLook from = lookOld ?? new HeaderLook(), to = look;
        var theme = new Theme(Light);
        float scale = S;
        Font icons = (Font)iconFont.Clone(), body = (Font)bodyFont.Clone(); // propias: las del panel las usa el otro hilo
        swapping = true;
        swapThread = new Thread(() =>
        {
            try
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                int bw = w - 1, bh = h - top; // la línea del borde derecho no se mueve
                for (bool last = false; !last && !swapCancel;)
                {
                    float x = Math.Min(1, clock.ElapsedMilliseconds / (float)SwapMs), t = Glide(x);
                    last = x >= 1;
                    blank.CopyTo(screen, 0, top, bw, bh, 0, top);
                    int off = (int)Math.Round(t * bw);
                    // El que sale se desvanece mientras se va; el que entra termina de aparecer antes de frenar.
                    if (dir > 0)
                    {
                        before.BlendTo(screen, -off, top, bw, bh, 0, top, 1 - t);
                        after.BlendTo(screen, bw - off, top, off, bh, 0, top, 0.25f + 1.1f * t);
                    }
                    else
                    {
                        before.BlendTo(screen, off, top, bw - off, bh, 0, top, 1 - t);
                        after.BlendTo(screen, off - bw, top, bw, bh, 0, top, 0.25f + 1.1f * t);
                    }
                    if (last) after.CopyTo(screen, 0, 0, w, top, 0, 0);
                    else
                    {
                        // Encabezado: el título se reemplaza en su lugar, la chincheta acompaña su largo y cada botón va por su cuenta.
                        blank.CopyTo(screen, 0, 0, bw, top, 0, 0);
                        float titleT = Glide(x);
                        before.BlendTo(screen, 0, 0, (int)from.Pin.X, top, 0, 0, 1 - 2.2f * titleT);
                        after.BlendTo(screen, 0, 0, (int)to.Pin.X, top, 0, 0, 2.2f * titleT - 1.2f);
                        using (var hg = Graphics.FromImage(canvas)) DrawHeader(hg, from, to, x, scale, theme, icons, body);
                    }
                    screen.PushContent(hwnd, w, h);
                    if (!last && Native.DwmFlush() != 0) Thread.Sleep(10);
                }
            }
            catch (Exception ex) { Program.LogError(ex); }
            finally
            {
                canvas.Dispose(); icons.Dispose(); body.Dispose();
                before.Dispose(); after.Dispose(); blank.Dispose(); screen.Dispose();
                swapping = false;
                dirty = true;
            }
        }) { IsBackground = true };
        swapThread.Start();
    }
}
