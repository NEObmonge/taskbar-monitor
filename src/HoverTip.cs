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

// Nombre del indicador al pasar el mouse, como los tooltips de los íconos del taskbar de Windows 11.
// No recibe el mouse: los clics pasan al taskbar que tiene debajo.
class HoverTip : Form
{
    public float S = 1;
    public bool Light;
    public string Showing { get; private set; }
    Font font;

    public HoverTip()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x80 | 0x80000 | 0x08000000 | 0x8 | 0x20; // TOOLWINDOW | LAYERED | NOACTIVATE | TOPMOST | TRANSPARENT
            return cp;
        }
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    public void ShowFor(string text, Rectangle anchor, uint edge)
    {
        if (font == null) font = InfoPopup.PickFont(new[] { "Segoe UI Variable Text", "Segoe UI" }, 12f * S);
        Color bg = Light ? Color.FromArgb(250, 250, 250) : Color.FromArgb(44, 44, 44);
        Color border = Light ? Color.FromArgb(218, 218, 218) : Color.FromArgb(66, 66, 66);
        Color fg = Light ? Color.FromArgb(26, 26, 26) : Color.FromArgb(238, 238, 238);
        var typo = StringFormat.GenericTypographic;
        SizeF size;
        using (var probe = new Bitmap(1, 1))
        using (var g = Graphics.FromImage(probe)) size = g.MeasureString(text, font, PointF.Empty, typo);
        int w = (int)Math.Ceiling(size.Width + 18 * S), h = (int)Math.Ceiling(30 * S);
        // Del lado del escritorio, a 8 px del indicador; siempre dentro de la pantalla.
        var screen = Screen.FromRectangle(anchor).Bounds;
        float gap = 8 * S, x = anchor.Left + (anchor.Width - w) / 2f, y = anchor.Top - h - gap;
        if (edge == Native.ABE_TOP) y = anchor.Bottom + gap;
        else if (edge == Native.ABE_LEFT) { x = anchor.Right + gap; y = anchor.Top + (anchor.Height - h) / 2f; }
        else if (edge == Native.ABE_RIGHT) { x = anchor.Left - w - gap; y = anchor.Top + (anchor.Height - h) / 2f; }
        int left = (int)Math.Round(Math.Max(screen.Left + 4, Math.Min(x, screen.Right - w - 4)));
        int top = (int)Math.Round(Math.Max(screen.Top + 4, Math.Min(y, screen.Bottom - h - 4)));
        using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = Theme.Hint;
                g.Clear(Color.Transparent);
                using (var path = Native.RoundRect(new RectangleF(0.5f, 0.5f, w - 1, h - 1), 4 * S))
                {
                    using (var b = new SolidBrush(bg)) g.FillPath(b, path);
                    using (var p = new Pen(border, 1)) g.DrawPath(p, path);
                }
                var fmt = new StringFormat(typo) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
                using (var b = new SolidBrush(fg)) g.DrawString(text, font, b, new RectangleF(0, 0, w, h), fmt);
            }
            Bounds = new Rectangle(left, top, w, h);
            Native.ApplyBitmap(Handle, bmp, left, top, 255);
        }
        Showing = text;
        if (!Visible) Show();
        Native.KeepOnTop(Handle);
    }

    public void HideTip()
    {
        Showing = null;
        if (Visible) Hide();
    }
}
