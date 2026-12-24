using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// Memoria de dibujo que se reutiliza entre cuadros: se dibuja directo sobre lo que después se le entrega a Windows, sin
// crear ni copiar una imagen por cuadro.
class Layer : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFO
    {
        public int biSize, biWidth, biHeight; public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant, colors;
    }
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFO info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);

    [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int op);
    [StructLayout(LayoutKind.Sequential)] struct BLEND { public byte Op, Flags, Alpha, Format; }
    [DllImport("msimg32.dll")] static extern bool AlphaBlend(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, BLEND blend);

    // Copia de una parte de esta memoria sobre otra: directa, o mezclada con la opacidad indicada.
    public void CopyTo(Layer to, int x, int y, int w, int h, int sx, int sy) { BitBlt(to.dc, x, y, w, h, dc, sx, sy, 0xCC0020); }
    public void BlendTo(Layer to, int x, int y, int w, int h, int sx, int sy, float alpha)
    {
        if (x < 0) { sx -= x; w += x; x = 0; }
        if (w <= 0 || h <= 0) return;
        AlphaBlend(to.dc, x, y, w, h, dc, sx, sy, w, h, new BLEND { Alpha = (byte)(255 * Anim.Clamp(alpha)), Format = 1 });
    }
    public void PushContent(IntPtr hwnd, int w, int h) { Native.UpdateContent(hwnd, dc, w, h); }

    IntPtr dc, dib, old, bits;
    int capW, capH;

    // Una imagen de w × h sobre esta memoria; crece de a tramos para no recrearla mientras se cambia el ancho.
    public Bitmap Begin(int w, int h)
    {
        if (w > capW || h > capH)
        {
            Dispose();
            int newW = (w + 255) / 256 * 256, newH = (h + 63) / 64 * 64;
            var info = new BITMAPINFO { biSize = 40, biWidth = newW, biHeight = -newH, biPlanes = 1, biBitCount = 32 };
            dib = CreateDIBSection(IntPtr.Zero, ref info, 0, out bits, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero) throw new OutOfMemoryException("No se pudo crear la memoria de dibujo");
            dc = CreateCompatibleDC(IntPtr.Zero);
            old = SelectObject(dc, dib);
            capW = newW; capH = newH;
        }
        return new Bitmap(w, h, capW * 4, PixelFormat.Format32bppPArgb, bits);
    }

    public void Push(IntPtr hwnd, int x, int y, int w, int h, byte opacity) { Native.UpdateLayer(hwnd, dc, x, y, w, h, opacity); }

    public void Dispose()
    {
        if (dc != IntPtr.Zero) { SelectObject(dc, old); DeleteDC(dc); }
        if (dib != IntPtr.Zero) DeleteObject(dib);
        dc = dib = old = bits = IntPtr.Zero;
        capW = capH = 0;
    }
}

// Lo que se está arrastrando: una ventana aparte, encima del panel, que solo cambia de posición. Así sigue al mouse al
// instante, sin esperar a que se redibuje el panel. No recibe clics.
class FloatWindow : Form
{
    public FloatWindow()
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

    public void Open(Bitmap image, int x, int y)
    {
        Bounds = new Rectangle(x, y, image.Width, image.Height);
        Native.ApplyBitmap(Handle, image, x, y, 255);
        if (!Visible) Show();
        Native.KeepOnTop(Handle);
    }
}
