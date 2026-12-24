using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// Cursor de mano cerrada ("agarrando") para cuando se arrastra algo. Windows no trae uno, así que se dibuja como los
// suyos: blanca con borde negro, al tamaño de cursor del sistema y con la escala de la pantalla.
static class GrabCursor
{
    [StructLayout(LayoutKind.Sequential)]
    struct ICONINFO { public bool fIcon; public int xHotspot, yHotspot; public IntPtr hbmMask, hbmColor; }
    [DllImport("user32.dll")] static extern IntPtr CreateIconIndirect(ref ICONINFO info);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern IntPtr CreateBitmap(int w, int h, uint planes, uint bits, IntPtr data);

    static Cursor cursor;
    static float cursorScale;

    public static Cursor Get(float scale)
    {
        if (cursor != null && cursorScale == scale) return cursor;
        try { cursor = Make(scale); cursorScale = scale; }
        catch { cursor = Cursors.Hand; }
        return cursor;
    }

    static Cursor Make(float scale)
    {
        int size = (int)Math.Round(32 * scale);
        using (var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                g.ScaleTransform(scale, scale);
                // Puño visto de frente: cuatro nudillos arriba, la palma y el pulgar recogido a la izquierda.
                var parts = new[]
                {
                    Round(9.5f, 9, 4.2f, 8, 2.1f), Round(13.6f, 8, 4.2f, 9, 2.1f), Round(17.7f, 8.5f, 4.2f, 8.5f, 2.1f), Round(21.8f, 10, 4f, 7.5f, 2f),
                    Round(9.5f, 13, 16.3f, 12.5f, 5f), Round(6, 15.5f, 6, 5.5f, 2.75f)
                };
                // Primero todo en negro y un poco más grueso (el borde), después el relleno blanco encima: así el borde
                // sigue el contorno de la mano entera, sin líneas por dentro.
                using (var black = new SolidBrush(Color.Black))
                using (var edge = new Pen(Color.Black, 2f) { LineJoin = LineJoin.Round })
                    foreach (var p in parts) { g.FillPath(black, p); g.DrawPath(edge, p); }
                using (var white = new SolidBrush(Color.White))
                    foreach (var p in parts) g.FillPath(white, p);
                // Las separaciones entre los dedos.
                using (var line = new Pen(Color.Black, 1f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawLine(line, 13.65f, 12, 13.65f, 15.5f);
                    g.DrawLine(line, 17.75f, 12, 17.75f, 15.5f);
                    g.DrawLine(line, 21.85f, 12.5f, 21.85f, 15.5f);
                }
                foreach (var p in parts) p.Dispose();
            }
            IntPtr color = bmp.GetHbitmap(Color.FromArgb(0, 0, 0, 0)), mask = CreateBitmap(size, size, 1, 1, IntPtr.Zero);
            var info = new ICONINFO { fIcon = false, xHotspot = size / 2, yHotspot = size / 2, hbmColor = color, hbmMask = mask };
            IntPtr handle = CreateIconIndirect(ref info);
            DeleteObject(color);
            DeleteObject(mask);
            return new Cursor(handle);
        }
    }

    static GraphicsPath Round(float x, float y, float w, float h, float r)
    {
        var p = new GraphicsPath();
        float d = Math.Min(2 * r, Math.Min(w, h));
        p.AddArc(x, y, d, d, 180, 90);
        p.AddArc(x + w - d, y, d, d, 270, 90);
        p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        p.AddArc(x, y + h - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}
