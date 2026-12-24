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

// La chincheta de fijar: solo el contorno, o rellena de amarillo con el contorno en un ámbar más oscuro cuando está
// fijado, así no pierde la forma. Se dibuja por su trazado, centrada en el cuadro.
static class PinIcon
{
    public static void Draw(Graphics g, RectangleF box, Font iconFont, bool on, Color ink)
    {
        using (var path = new GraphicsPath())
        {
            path.AddString(Icons.Pin, iconFont.FontFamily, (int)iconFont.Style, iconFont.Size * 1.1f, PointF.Empty, StringFormat.GenericTypographic);
            var b = path.GetBounds();
            using (var m = new Matrix()) { m.Translate(box.X + box.Width / 2 - b.X - b.Width / 2, box.Y + box.Height / 2 - b.Y - b.Height / 2); path.Transform(m); }
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (on)
                using (var parts = new GraphicsPathIterator(path))
                using (var part = new GraphicsPath())
                using (var fill = new SolidBrush(Color.FromArgb(255, 205, 60)))
                {
                    bool closed;
                    while (parts.NextSubpath(part, out closed) > 0) g.FillPath(fill, part); // cada contorno relleno: la silueta entera
                }
            using (var line = new SolidBrush(on ? Color.FromArgb(178, 118, 0) : ink)) g.FillPath(line, path);
            g.Restore(state);
        }
    }
}

// Interruptor al estilo de Windows 11.
class ToggleSwitch : Control
{
    bool on;
    float knob;
    readonly WinTimer anim = new WinTimer { Interval = 15 };
    public Color Accent, Track, TrackBorder, Thumb, OnThumb;
    public event EventHandler CheckedChanged;

    public ToggleSwitch(float s)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Size = new Size((int)(40 * s), (int)(20 * s));
        Cursor = Cursors.Hand;
        anim.Tick += (o, e) =>
        {
            knob = Anim.Approach(knob, on ? 1 : 0, 15, 45);
            if (knob == (on ? 1 : 0)) anim.Stop();
            Invalidate();
        };
    }

    // Carga el estado sin animación ni evento.
    public bool Checked
    {
        get { return on; }
        set { on = value; knob = value ? 1 : 0; Invalidate(); }
    }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        on = !on;
        anim.Start();
        if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var path = Native.RoundRect(r, r.Height / 2))
        {
            using (var b = new SolidBrush(Anim.Mix(Track, Accent, knob))) g.FillPath(b, path);
            using (var p = new Pen(Anim.Fade(TrackBorder, 1 - knob), 1)) g.DrawPath(p, path);
        }
        float h = r.Height, d = h * (0.6f + 0.1f * knob), cx = r.X + h / 2 + (r.Width - h) * knob, cy = r.Y + h / 2;
        using (var b = new SolidBrush(Anim.Mix(Thumb, OnThumb, knob))) g.FillEllipse(b, cx - d / 2, cy - d / 2, d, d);
    }
}

// Texto suavizado (sin el hinting duro de GDI que lo hace ver pixelado), como en la configuración de Windows 11.
class SmoothLabel : Label
{
    public SmoothLabel()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        UseMnemonic = false;
    }

    // El suavizado de toda la app; un solo carácter es un ícono y va en grises, sin borde de color.
    TextRenderingHint Hint { get { return Text.Length == 1 ? TextRenderingHint.AntiAliasGridFit : Theme.Hint; } }

    static SizeF Measure(string text, Font font, TextRenderingHint hint)
    {
        using (var bmp = new Bitmap(1, 1))
        using (var g = Graphics.FromImage(bmp))
        {
            g.TextRenderingHint = hint;
            return g.MeasureString(text ?? "", font, PointF.Empty, StringFormat.GenericTypographic);
        }
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        var m = Measure(Text, Font, Hint);
        return new Size((int)Math.Ceiling(m.Width) + Padding.Horizontal + 2, (int)Math.Ceiling(Font.GetHeight()) + Padding.Vertical + 2);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.TextRenderingHint = Hint;
        string align = TextAlign.ToString();
        var fmt = new StringFormat(StringFormat.GenericTypographic)
        {
            FormatFlags = StringFormatFlags.NoWrap,
            Trimming = AutoEllipsis ? StringTrimming.EllipsisCharacter : StringTrimming.None,
            Alignment = align.EndsWith("Center") ? StringAlignment.Center : align.EndsWith("Right") ? StringAlignment.Far : StringAlignment.Near,
            LineAlignment = align.StartsWith("Middle") ? StringAlignment.Center : align.StartsWith("Bottom") ? StringAlignment.Far : StringAlignment.Near
        };
        using (var b = new SolidBrush(ForeColor))
            g.DrawString(Text, Font, b, new RectangleF(Padding.Left, Padding.Top + 1, Width - Padding.Horizontal, Height - Padding.Vertical), fmt);
    }
}

// Botón de acento: una cápsula como las de los paneles, borde sutil y estados de hover, presionado y deshabilitado.
class FluentButton : Control
{
    public Color Accent, Fore;
    readonly float s;
    bool hover, down;

    public FluentButton(float s, string text, Font font)
    {
        this.s = s;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Text = text;
        Font = font;
        Cursor = Cursors.Hand;
        Size = new Size(TextRenderer.MeasureText(text, font).Width + (int)(36 * s), (int)(32 * s));
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; down = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); down = true; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); down = false; Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Color fill = !Enabled ? Anim.Mix(Accent, BackColor, 0.55f)
            : down ? Anim.Mix(Accent, BackColor, 0.2f)
            : hover ? Anim.Mix(Accent, Color.White, 0.1f)
            : Accent;
        var r = new RectangleF(0, 0, Width - 1, Height - 1);
        using (var path = Native.RoundRect(r, r.Height / 2)) // cápsula, como los botones de los paneles
        {
            using (var b = new SolidBrush(fill)) g.FillPath(b, path);
            // Borde como en Windows 11: apenas más claro arriba y más oscuro abajo.
            if (Enabled && !down)
                using (var edge = new LinearGradientBrush(new RectangleF(0, 0, Width, Height), Color.FromArgb(28, 255, 255, 255), Color.FromArgb(70, 0, 0, 0), 90f))
                using (var p = new Pen(edge, 1)) g.DrawPath(p, path);
        }
        Color text = Enabled ? Fore : Anim.Mix(Fore, fill, 0.35f);
        g.TextRenderingHint = Theme.Hint;
        var fmt = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using (var b = new SolidBrush(text)) g.DrawString(Text, Font, b, new RectangleF(0, down ? 1 : 0, Width, Height), fmt);
    }
}

// El "?" que muestra la explicación de un ajuste al pasar el mouse.
class HelpIcon : Control
{
    public Color Ink;

    public HelpIcon(float s)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        Size = new Size((int)(16 * s), (int)(16 * s));
        Font = new Font("Segoe UI Semibold", 7.5f);
        Cursor = Cursors.Help;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(BackColor);
        using (var p = new Pen(Ink, 1)) g.DrawEllipse(p, 0.5f, 0.5f, Width - 2, Height - 2);
        var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using (var b = new SolidBrush(Ink)) g.DrawString("?", Font, b, new RectangleF(0, 0, Width - 1, Height - 0.5f), fmt);
    }
}

// Tarjeta con esquinas redondeadas; las filas se apilan con separadores finos.
class Card : Panel
{
    public readonly Color Fill, Border;
    public Color Rule; // línea entre filas
    readonly float s;
    readonly List<Point> separators = new List<Point>(); // alto y desde dónde empieza cada línea
    public int Y, Indent; // Indent: sangría de la fila que se está armando, para un ajuste que depende del anterior

    public Card(float s, int width, Color page, Color fill, Color border)
    {
        this.s = s;
        Fill = fill;
        Border = border;
        Rule = border;
        Width = width;
        BackColor = page;
        DoubleBuffered = true;
        Margin = new Padding(0, 0, 0, (int)(4 * s));
    }

    public int Pad { get { return (int)(14 * s); } } // el texto, a la misma altura que en los demás paneles
    public int Inner { get { return Width - 2 * Pad; } }
    public bool HasRows { get { return Y > 0; } }

    public void Separator() { separators.Add(new Point((int)(12 * s) + Indent, Y)); }

    public void Reset()
    {
        foreach (Control c in Controls.Cast<Control>().ToList()) c.Dispose();
        separators.Clear();
        Y = 0;
    }

    public void Finish()
    {
        Height = Math.Max(Y, (int)(8 * s));
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = Native.RoundRect(new RectangleF(0, 0, Width - 1, Height - 1), 8 * s))
        {
            using (var b = new SolidBrush(Fill)) g.FillPath(b, path);
            using (var p = new Pen(Border, 1)) g.DrawPath(p, path);
        }
        g.SmoothingMode = SmoothingMode.None;
        using (var p = new Pen(Rule, 1)) foreach (var at in separators) g.DrawLine(p, at.X, at.Y, Width - 12 * s, at.Y);
    }
}

// Caja de texto plana con borde redondeado y línea de acento cuando tiene el foco, como en Windows 11.
class FieldBox : Panel
{
    public readonly TextBox Box;
    readonly Color fill, line, focus;
    readonly float s;

    public FieldBox(float s, int width, Color fill, Color fg, Color line, Color focus, bool secret, Font font)
    {
        this.s = s;
        this.fill = fill;
        this.line = line;
        this.focus = focus;
        DoubleBuffered = true;
        Size = new Size(width, (int)(32 * s));
        Box = new TextBox { BorderStyle = BorderStyle.None, BackColor = fill, ForeColor = fg, UseSystemPasswordChar = secret, Font = font };
        Box.Width = width - (int)(22 * s);
        Box.Location = new Point((int)(11 * s), (Height - Box.PreferredHeight) / 2 + 1);
        Controls.Add(Box);
        Box.GotFocus += (o, e) => Invalidate();
        Box.LostFocus += (o, e) => Invalidate();
        Click += (o, e) => Box.Focus();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        using (var path = Native.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), 4 * s))
        {
            using (var b = new SolidBrush(fill)) g.FillPath(b, path);
            using (var p = new Pen(line, 1)) g.DrawPath(p, path);
        }
        if (Box.Focused)
            using (var b = new SolidBrush(focus)) g.FillRectangle(b, 4 * s, Height - 2 * s, Width - 8 * s, 2 * s);
    }
}
