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

// Medidas: fuentes, márgenes, anchos y altos de cada línea.
partial class InfoPopup
{
    // Pasar de un panel a otro: el fondo queda quieto, el encabezado se reemplaza y el contenido se desliza; el nuevo entra
    // por la derecha si su indicador está más a la derecha en la barra (dir 1), o por la izquierda (dir -1). Corre en su
    // propio hilo, al ritmo de la pantalla, con imágenes ya dibujadas: no depende de lo que esté haciendo la app.
    const int SwapMs = 420;
    Layer swapOld;
    Thread swapThread;
    volatile bool swapping, swapCancel;
    int swapDir, lastW, lastH;
    public Action Settled;        // el panel terminó de abrirse o de cambiar
    bool settled;
    public Bitmap BodyImage;      // contenido ya dibujado, para el panel que tiene controles de verdad (Ajustes)
    public bool BodyScrolled;     // ese contenido está desplazado: va la línea debajo del encabezado
    Rectangle? field;
    // Dónde va el texto del botón expandido (la búsqueda), en la pantalla.
    public Rectangle? FieldRect { get { return field.HasValue ? new Rectangle(Left + field.Value.X, Top + field.Value.Y, field.Value.Width, field.Value.Height) : (Rectangle?)null; } }
    public void ScrollToTop() { scroll = 0; dirty = true; }
    public IntPtr Over;           // ventana que va justo encima del panel (la de Ajustes)
    public int HeaderHeight { get { return (int)Math.Round(headerH); } }

    void EnsureFonts()
    {
        if (titleFont != null) return;
        float t = T; // el panel lateral, con letra más grande; las tarjetas y menús, como siempre
        // En el panel lateral, un título grande como el de las páginas de Configuración; en las tarjetas y menús, como siempre.
        titleFont = Side ? PickFont(new[] { "Segoe UI Variable Display Semibold", "Segoe UI Variable Text Semibold", "Segoe UI Semibold" }, 20f * S)
                         : PickFont(new[] { "Segoe UI Variable Text Semibold", "Segoe UI Semibold" }, 14f * t * S);
        bodyFont = PickFont(new[] { "Segoe UI Variable Text", "Segoe UI" }, 12f * t * S);
        metaFont = PickFont(new[] { "Segoe UI Variable Text", "Segoe UI" }, 12f * S);
        boldFont = PickFont(new[] { "Segoe UI Variable Text Semibold", "Segoe UI Semibold" }, 12f * t * S);
        headFont = PickFont(new[] { "Segoe UI Variable Text Semibold", "Segoe UI Semibold" }, 12f * t * S);
        buttonFont = PickFont(new[] { "Segoe UI Variable Text", "Segoe UI" }, 12f * t * S);
        pillFont = PickFont(new[] { "Segoe UI Variable Text Semibold", "Segoe UI Semibold" }, 11f * t * S);
        iconFont = PickFont(new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" }, 12f * t * S);
    }

    public static Font PickFont(string[] names, float px)
    {
        foreach (var name in names)
        {
            var f = new Font(name, px, GraphicsUnit.Pixel);
            if (f.Name == name) return f; // GDI+ sustituye en silencio las fuentes que no existen
            f.Dispose();
        }
        return new Font("Segoe UI Symbol", px, GraphicsUnit.Pixel);
    }

    // Ancho según el contenido, entre un mínimo y el de la tarjeta de Jira (480); el menú es fijo.
    float panelWidth = 320;
    float PanelWidth { get { return panelWidth; } }
    // Un submenú puede ser largo (los participantes de una reunión): pasado este alto, se desplaza.
    const int SubMax = 420;
    bool IsSub { get { return Key == "ctx-sub-menu"; } }
    bool IsMenu { get { return Key != null && Key.EndsWith("-menu") || Key != null && Key.StartsWith("repo-menu:"); } }
    float MinWidth { get { return (Key == "jira-menu" ? JiraMenuWidth : IsMenu ? 220 : 240) * S; } }
    public const int JiraMenuWidth = 290;
    float MaxWidth { get { return (Key == "ctx-menu" || Key == "ctx-sub-menu" ? 340 : Key == "jira-menu" ? JiraMenuWidth : IsMenu ? 220 : 480) * S; } }

    // Lo que necesita una línea para verse completa (texto, etiqueta y botones).
    float NaturalWidth(Graphics g, PanelLine l)
    {
        var typo = StringFormat.GenericTypographic;
        Func<string, Font, float> tw = (t, f) => string.IsNullOrEmpty(t) ? 0 : g.MeasureString(t, f, PointF.Empty, typo).Width + 4 * S;
        int buttons = l.Kind == PanelLine.K.Title ? l.AllButtons.Count() : 0; // las filas no muestran botones (clic derecho)
        // Los botones llegan hasta Inset (6 px dentro del margen del texto): 22 px cada uno y 4 entre ellos.
        float extra = (buttons > 0 ? buttons * HdrCtl + 4 * S - (Pad - Inset) + 10 * S : 0);
        switch (l.Kind)
        {
            case PanelLine.K.Title: return tw(l.Left, titleFont) + 12 * S + extra;
            case PanelLine.K.Muted: return tw(l.Left, bodyFont);
            case PanelLine.K.Header: return tw(l.Left, headFont);
            case PanelLine.K.Row:
                float pill = l.Segments != null ? l.Segments.Sum(x => tw(x.Key, pillFont) + 3 * S) + 8 * S
                    : string.IsNullOrEmpty(l.Right) ? 0 : tw(l.Right, pillFont) + 14 * S + 8 * S;
                return (l.Check.HasValue ? 24 * S : l.Icon != null ? 17 * S : 0) + tw(l.Left, l.Bold ? boldFont : bodyFont) + (IsMenu ? 28 : 12) * S + (l.Arrow ? 14 * S : 0) + pill + extra; // + el margen que agrega DrawString
            default: return 0;
        }
    }
    // Medidas de la tarjeta: el texto queda a Pad del borde; los fondos de hover (filas y botones) a Inset, o sea
    // 6 px por fuera del texto a ambos lados, y lo mismo arriba y abajo. Redondeos: tarjeta 10, controles 6.
    float Pad { get { return 14 * S; } }
    float Inset { get { return 8 * S; } }
    float topPad, bottomPad;
    float headerH; // alto de la franja del encabezado (0 si la tarjeta no tiene título)
    // Redondeo concéntrico: el de la tarjeta es el de los controles más su distancia al borde, así la curva del
    // hover sigue a la de la tarjeta a la misma distancia en todo su recorrido.
    float CardRadius { get { return Side ? 0 : IsMenu ? 14 * S : Inset + ControlRadius; } } // el panel lateral va pegado a los bordes, sin redondeo
    // Redondeo por niveles: tarjeta 12, hover 12 − 8 = 4 (concéntrico); la etiqueta, a 6 px dentro del hover, quedaría
    // en 0, así que se deja en 2 para que no se vea cuadrada.
    float ControlRadius { get { return 4 * S; } }
    float TagRadius { get { return 2 * S; } }
    float Ctl { get { return 30 * T * S; } } // alto de las filas y de su hover
    // Botones del encabezado, más chicos: con su margen de 8 px la franja mide 40. Su redondeo (4) sigue siendo
    // el de la tarjeta (12) menos ese margen.
    float HdrCtl { get { return 24 * S; } }
    // Encabezado del panel lateral: más alto y con aire, el título alineado con los de las secciones y botones
    // redondos de 32 px con el mismo color y borde que las listas, separados 8 px, como los de las barras de Apple. El
    // de abrir lleva texto (una cápsula); los demás, solo el ícono.
    float HdrBtn { get { return Side ? 32 * S : HdrCtl; } }
    float SideHeader { get { return 60 * S; } }
    float HdrGap { get { return 8 * S; } }
    float CaptionWidth(Graphics g, string text) { return 9 * S + 18 * S + 5 * S + TextWidth(g, text, bodyFont) + 14 * S; }
    const int HoverAlpha = 16; // el mismo fondo de hover para filas, opciones de menú y botones

    // Panel lateral con listas agrupadas, como en iOS o en Configuración de Windows 11: las filas seguidas forman una
    // lista con fondo propio y esquinas redondeadas, separadas por líneas finas; el encabezado del grupo va arriba,
    // tenue y alineado con el texto de las filas.
    // Los menús desplegables llevan el mismo diseño: una lista por sección, con título o sin él (un título vacío solo separa).
    float CardM { get { return Side ? 12 * S : 8 * S; } } // margen de la lista con el borde del panel
    float CardPad { get { return 12 * S; } }  // del borde de la lista al texto
    float CardR { get { return 8 * S; } }
    float GroupRow { get { return (Side ? 40 : 34) * S; } } // alto de una fila dentro de una lista
    float LeadW { get { return 26 * S; } }    // ícono a la izquierda (16 px) y el espacio hasta el texto
    float LineH { get { return 19 * T * S; } }
    float SubPadV { get { return 10 * S; } }  // arriba y abajo de una fila de dos líneas
    float SubGap { get { return 2 * S; } }    // entre la primera línea y la segunda

    float TextWidth(Graphics g, string text, Font font)
    {
        var key = Tuple.Create(font, text);
        float v;
        if (widths.TryGetValue(key, out v)) return v;
        if (widths.Count > 3000) widths.Clear();
        return widths[key] = g.MeasureString(text, font, PointF.Empty, StringFormat.GenericTypographic).Width;
    }

    float WrappedHeight(Graphics g, string text, Font font, float width)
    {
        var key = Tuple.Create(font, text, (int)Math.Max(1, width));
        float v;
        if (wrapped.TryGetValue(key, out v)) return v;
        if (wrapped.Count > 3000) wrapped.Clear();
        return wrapped[key] = g.MeasureString(text, font, new SizeF(key.Item3, 1000), SubFormat).Height;
    }

    // Renglones de la segunda línea de una fila (hasta dos) en el ancho que le queda.
    int SubLines(Graphics g, PanelLine l, float width)
    {
        if (string.IsNullOrEmpty(l.Sub)) return 0;
        return TextWidth(g, l.Sub, l.Bold ? boldFont : bodyFont) > width - 2 * S ? 2 : 1; // el ancho del texto no depende del panel: se mide una vez
    }
    float MetaLine { get { return 17 * S; } }
    int MetaLines(Graphics g, PanelLine l, float width) { return string.IsNullOrEmpty(l.Meta) ? 0 : TextWidth(g, l.Meta, metaFont) > width - 2 * S ? 2 : 1; }
    float MetaHeight(Graphics g, PanelLine l, float width) { int n = MetaLines(g, l, width); return n == 0 ? 0 : n * MetaLine + 3 * S; }

    // Tipográfico: sin el relleno que GDI+ agrega por defecto, que estiraba los espacios entre palabras al partir el texto.
    static readonly StringFormat SubFormat = new StringFormat(StringFormat.GenericTypographic) { Trimming = StringTrimming.EllipsisWord };
    float SubWidth(PanelLine l) { return PanelWidth - 2 * (CardM + CardPad) - (l.Lead != null ? LeadW : 0); }

    // El grupo de cada línea (-1 si no va en una lista).
    int[] Groups(List<PanelLine> lines)
    {
        var groups = new int[lines.Count];
        int id = -1;
        bool open = false;
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].Kind == PanelLine.K.Row) { if (!open) { id++; open = true; } groups[i] = id; }
            else { groups[i] = -1; open = false; }
        }
        return groups;
    }
}
