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

static class Fmt
{
    // "9:25 a.m.", igual en toda la app sin importar el formato de Windows.
    public static string Hour(DateTime t) { return t.ToString("h:mm", CultureInfo.InvariantCulture) + (t.Hour < 12 ? "\u00A0a.m." : "\u00A0p.m."); }

    public static string Capital(string s) { return s.Length == 0 ? s : char.ToUpper(s[0]) + s.Substring(1); }

    public static string Cut(string s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = Regex.Replace(s, @"\s+", " ").Trim();
        return s.Length <= max ? s : s.Substring(0, max - 1) + "…";
    }

    public static string Until(TimeSpan t)
    {
        int min = (int)Math.Ceiling(t.TotalMinutes);
        if (min < 60) return min + " min";
        return (min / 60 + " h " + (min % 60 > 0 ? min % 60 + " min" : "")).Trim();
    }
}

static class Anim
{
    public static float Clamp(float t) { return t < 0 ? 0 : t > 1 ? 1 : t; }
    public static float EaseOut(float t) { t = Clamp(t); return 1 - (1 - t) * (1 - t) * (1 - t); }
    public static float EaseInOut(float t) { t = Clamp(t); return t < 0.5f ? 4 * t * t * t : 1 - (float)Math.Pow(-2 * t + 2, 3) / 2; }

    // Acerca un valor a su objetivo con un movimiento suave que no depende de los cuadros por segundo.
    public static float Approach(float current, float target, float dtMs, float tauMs, float snap = 0.002f)
    {
        float next = current + (target - current) * (1 - (float)Math.Exp(-dtMs / tauMs));
        return Math.Abs(target - next) < snap ? target : next;
    }

    public static Color Fade(Color c, float alpha) { return Color.FromArgb((int)(c.A * Clamp(alpha)), c); }

    public static Color Mix(Color a, Color b, float t)
    {
        t = Clamp(t);
        return Color.FromArgb((int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
    }
}
