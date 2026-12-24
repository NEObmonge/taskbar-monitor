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

// Arrastrar filas y secciones para ordenarlas.
partial class InfoPopup
{
    // La imagen de una línea en su lugar, sin pasar de donde empieza la sección siguiente.
    static void DrawSprite(Graphics g, Bitmap image, float y, float limit)
    {
        int top = (int)Math.Round(y), h = (int)Math.Min(image.Height, Math.Ceiling(limit - top));
        if (limit > top + image.Height) h = image.Height;
        if (h > 0) g.DrawImage(image, new Rectangle(0, top, image.Width, h), 0, 0, image.Width, h, GraphicsUnit.Pixel);
    }

    void ClearSprites()
    {
        foreach (var b in sprites.Values) b.Dispose();
        sprites.Clear();
    }

    // Arma la ventana flotante con la imagen de la línea: crece 3 px por lado (el texto queda igual de nítido, no se
    // estira) y lleva una sombra muy suave. Entra en el ancho del panel.
    void OpenFloat(Bitmap line, int panelW, Color fill, Color edge)
    {
        float grow = (float)Math.Round(3 * S);
        floatPad = grow + (float)Math.Round(7 * S);
        float cw = panelW - 2 * CardM;
        using (var img = new Bitmap((int)Math.Ceiling(cw + 2 * floatPad), (int)Math.Ceiling(floatH + 2 * floatPad), PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(img))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var card = new RectangleF(floatPad - grow, floatPad - grow, (float)Math.Round(cw + 2 * grow) - 1, (float)Math.Round(floatH + 2 * grow) - 1);
                for (int k = 5; k >= 1; k--)
                    using (var path = Native.RoundRect(new RectangleF(card.X - k * S, card.Y - k * S + S, card.Width + 2 * k * S, card.Height + 2 * k * S), CardR + k * S))
                    using (var b = new SolidBrush(Color.FromArgb(Light ? 3 : 9, 0, 0, 0))) g.FillPath(b, path);
                using (var path = Native.RoundRect(card, CardR))
                {
                    using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                    using (var p = new Pen(edge, 1)) g.DrawPath(p, path);
                }
                g.DrawImage(line, new RectangleF(floatPad, floatPad, cw, floatH), new RectangleF(CardM, floatCrop, cw, floatH), GraphicsUnit.Pixel);
            }
            var at = FloatPosition();
            floating.Open(img, at.X, at.Y);
        }
        floatReady = true;
    }

    // El lugar donde caería: cuántas de las otras líneas que se mueven quedan por encima del mouse.
    void UpdateTarget()
    {
        int n = 0;
        for (int i = 0; i < shown.Count && i < lineRects.Count; i++)
        {
            var l = shown[i];
            bool peer = dragSection ? l.Section : l.Kind == PanelLine.K.Row && l.DragKey != null && l.DragScope == dragScope;
            if (peer && l.DragKey != dragKey && lineRects[i].Top + lineRects[i].Height / 2 < dragY) n++;
        }
        if (n != dragTarget) { dragTarget = n; dirty = true; }
    }

    // Con un ítem agarrado cerca del borde de arriba o de abajo, la lista se desplaza sola.
    void EdgeScroll()
    {
        if (dragSection) return;
        float zone = 48 * S, up = headerH + zone - dragY, down = dragY - (cur.Height - zone);
        float step = up > 0 ? -Math.Min(1, up / zone) : down > 0 ? Math.Min(1, down / zone) : 0;
        float next = Math.Max(0, Math.Min(contentH - cur.Height, scroll + step * 14 * S));
        if (step == 0 || next == scroll) return;
        scroll = next;
        scrollTick = Environment.TickCount;
        dirty = true;
        Frame();
        UpdateTarget();
    }

    void ResetDrag()
    {
        dragKey = dragScope = null;
        dragSection = false;
        bodyShift = 0;
        floatReady = false;
        floating.Hide();
        Cursor = Cursors.Default;
    }

    // Se suelta: el orden que se ve es el nuevo, y la línea baja a su lugar desde donde quedó flotando.
    void Drop()
    {
        pressing = false;
        var order = DragPeers(shown).Select(x => x.DragKey).ToList();
        bool section = dragSection;
        string scope = dragScope;
        animY[(section ? "s:" : "r:") + dragKey] = floatTop + scroll;
        if (section) focusSection = dragKey;
        try { if (section) { if (SectionsReordered != null) SectionsReordered(order); } else if (ItemsReordered != null) ItemsReordered(scope, order); }
        catch (Exception ex) { Program.LogError(ex); }
        // Primero se dibuja la línea en el panel y después se esconde la flotante, así no parpadea.
        dragKey = dragScope = null;
        dragSection = false;
        bodyShift = 0;
        Frame();
        ResetDrag();
    }
}
