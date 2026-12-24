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

class RepoInfo
{
    public string Name, Path, Branch = "";
    public int Changes, Modified, Added, Deleted, Untracked, Ahead, Behind;
    public bool IsWorktree;
    public string Main; // carpeta del repositorio principal

    // "git status --porcelain -b": la primera línea trae ahead/behind; las demás, un archivo con su código XY.
    public void ParseStatus(string output)
    {
        foreach (var raw in output.Split('\n'))
        {
            string l = raw.TrimEnd('\r');
            if (l.Length < 2) continue;
            if (l.StartsWith("## "))
            {
                // "## rama...origin/rama [ahead 1]", "## No commits yet on rama" o "## HEAD (no branch)".
                string head = l.Substring(3);
                if (head.StartsWith("No commits yet on ")) head = head.Substring(18);
                int dots = head.IndexOf("...");
                Branch = head.StartsWith("HEAD (") ? "" : (dots >= 0 ? head.Substring(0, dots) : head.Split(' ')[0]);
                var m = Regex.Match(l, @"ahead (\d+)"); if (m.Success) Ahead = int.Parse(m.Groups[1].Value);
                m = Regex.Match(l, @"behind (\d+)"); if (m.Success) Behind = int.Parse(m.Groups[1].Value);
                continue;
            }
            string xy = l.Substring(0, 2);
            Changes++;
            if (xy == "??") Untracked++;
            else if (xy.Contains('D')) Deleted++;
            else if (xy.Contains('A')) Added++;
            else Modified++;
        }
    }
}

class PanelAction
{
    public string Id, Icon, Tip;
    public string Label; // texto corto para el menú de clic derecho (si no, se usa Tip)
    public string Value;   // en un menú, el valor elegido, tenue a la derecha
    public bool? Checked;  // en un menú, opción con marca
    public string Caption; // texto al lado del ícono en los botones del encabezado (los demás van solo con ícono)
    public Action Run;
    public string Done;         // aviso breve junto al mouse al terminar (por ejemplo "Copiada")
    public string Section;      // en un menú, título de la sección que empieza con esta opción
    public string SectionCount; // cuántos hay en esa sección, al final del título
    public bool SeparatorBefore;              // en un menú, empieza otra sección
    public Func<List<PanelAction>> Children;  // en el menú contextual, submenú que se abre al pasar el mouse
    public bool Enabled = true; // deshabilitado se ve tenue y solo muestra su tooltip
    public Func<bool> Shown;    // en el encabezado: si devuelve false no está; aparece y se va con la animación de cambiar de panel
    public bool Pressed;        // botón de alternar activo (por ejemplo, las opciones de Jira abiertas)
    public Func<float> Stretch; // en el encabezado, un botón que se expande en una caja de texto: cuánto (0 a 1)
    public Func<string> Written; // lo escrito en ella
    public Action Clear;        // y lo que la cierra
    public Func<bool> Busy;     // mientras devuelve true, el botón muestra un círculo de carga y no responde
    public bool IsBusy { get { try { return Busy != null && Busy(); } catch { return false; } } }
}

// Los colores de los paneles, los menús y Ajustes. En oscuro, como iOS: fondo negro y grises neutros muy cercanos entre
// sí, con el texto claro.
class Theme
{
    public readonly Color Page, Card, Edge, Rule, Line, Text, Muted, Hover, MenuHover, Active, Field, FieldLine;

    // Cómo se suavizan las letras en toda la app: ClearType, más nítido que el suavizado en grises (que en oscuro deja las
    // letras finas y lavadas). Necesita un fondo opaco debajo, así que la barra del taskbar, que es transparente, no lo usa.
    public const TextRenderingHint Hint = TextRenderingHint.ClearTypeGridFit;

    public Theme(bool light)
    {
        Func<int, int, int, int, int, int, Color> pick = (r, g, b, dr, dg, db) => light ? Color.FromArgb(r, g, b) : Color.FromArgb(dr, dg, db);
        Page = pick(243, 243, 243, 0, 0, 0);
        Card = pick(255, 255, 255, 28, 28, 30);
        Edge = pick(229, 229, 229, 36, 36, 38);       // borde de las tarjetas
        Rule = pick(235, 235, 235, 44, 44, 46);       // línea entre filas
        Line = pick(218, 218, 218, 48, 48, 51);       // borde del panel y de los menús
        Text = pick(26, 26, 26, 229, 229, 234);
        Muted = pick(115, 115, 115, 142, 142, 147);
        Hover = pick(249, 249, 249, 38, 38, 40);
        MenuHover = pick(241, 241, 241, 44, 44, 46);
        Active = pick(64, 64, 64, 209, 209, 214);     // botón con su menú abierto: al revés que el tema
        Field = pick(249, 249, 249, 44, 44, 46);      // cajas de texto
        FieldLine = pick(213, 213, 213, 58, 58, 60);
    }
}

// Glifos de Segoe Fluent Icons / Segoe MDL2 Assets.
static class Icons
{
    public const string Today = "\uE8D1", Search = "\uE721";
    public const string AllDone = "\uE930", Problem = "\uE783";
    public const string Add = "\uE710", Fetch = "\uE753"; // fetch: una nube, lo que hay en el remoto
    public const string Pin = "\uE718", Pinned = "\uE841", Expanded = "\uE70D", Collapsed = "\uE76C";
    public const string More = "\uE712", Terminal = "\uE756", Copy = "\uE8C8";
    public const string Download = "\uE896", Delete = "\uE74D", Sort = "\uE9E9", Previous = "\uE76B", Next = "\uE76C";
    public const string Cancel = "", Open = "", Join = "",
                        Settings = "", Folder = "", Confirm = "",
                        Calendar = "\uE787", Refresh = "";
}

class PanelLine
{
    public enum K { Title, Muted, Header, Row, Empty, Paint }
    public K Kind;
    public string Left, Right;
    public List<KeyValuePair<string, Color>> Segments; // textos de colores a la derecha (por ejemplo ~3 +1 −2 ↑1)
    public List<string> SegmentTips;                   // tooltip de cada uno
    public bool BoldRight; // con PlainRight: en la misma negrita que la clave
    public bool PlainRight;                            // el texto de la derecha sin fondo de etiqueta
    public string Sub;                                 // segunda línea (en las listas del panel lateral; hasta dos renglones)
    public string AfterTip;                            // su tooltip
    public string After;                               // a la derecha del texto de la izquierda, tenue (la prioridad)
    public string RightMeta;                           // al final de la primera línea, tenue (el principal)
    public string Meta;                                // datos extra debajo de la segunda línea, en texto tenue (hasta dos renglones)
    public Action<Graphics, RectangleF, float> Lead;   // ícono a la izquierda de todo (16 px): cuadro y opacidad
    public Action<Graphics, RectangleF, float> Lead2;  // otro ícono debajo, a la altura de la segunda línea
    public string Lead2Tip;                            // su tooltip
    public PanelAction LeftAct;                        // clic en el texto de la izquierda (subrayado al pasar el mouse)
    public string DragKey, DragScope;                  // se puede mover manteniéndola pulsada: su clave y su sección
    public bool Arrow;                                 // opción de menú con submenú: flecha al final
    public PanelAction Pin;                            // botón de fijar, sin fondo, justo después del título del panel
    public PanelAction Toggle;                         // en el título de una sección: abrirla o cerrarla (flecha al final)
    public bool Section;                               // título de una sección que se puede mover (su DragKey es la sección)
    public string Icon;                                // ícono a la izquierda (opciones de menú)
    public Color? LeftColor, RightColor;
    public PanelAction Act;

    public static PanelLine Title(string text) { return new PanelLine { Kind = K.Title, Left = text }; }
    public static PanelLine Muted(string text, Color? color = null) { return new PanelLine { Kind = K.Muted, Left = text, LeftColor = color }; }
    // Línea que se dibuja sola (ver PaintContext): su alto y su dibujo.
    public Func<PaintContext, float> PaintHeight;
    public Action<PaintContext> Painter;
    public static PanelLine Paint(Func<PaintContext, float> height, Action<PaintContext> painter) { return new PanelLine { Kind = K.Paint, PaintHeight = height, Painter = painter }; }
    // Panel sin nada que mostrar: un ícono grande y el texto debajo, en el centro del panel.
    public static PanelLine Empty(string icon, string text) { return new PanelLine { Kind = K.Empty, Icon = icon, Left = text }; }
    public static PanelLine Header(string text) { return new PanelLine { Kind = K.Header, Left = text }; }
    public static PanelLine Row(string left, string right, Color? rightColor = null)
    {
        return new PanelLine { Kind = K.Row, Left = left, Right = right, RightColor = rightColor };
    }

    public PanelAction RowAct; // toda la línea responde al clic (por ejemplo, un ticket de Jira)
    public PanelAction Act2;   // segundo botón, a la izquierda del primero

    public PanelLine With(PanelAction act) { Act = act; return this; }
    public PanelLine OnClick(PanelAction act) { RowAct = act; return this; }

    public PanelAction[] More = new PanelAction[0]; // más botones, a la izquierda de Act2
    public bool Bold;                               // lo que tienes abierto ahora (chat, pestaña, worktree)
    public bool? Check;                             // fila de menú: con espacio para la marca, marcada si es true

    // Botones de derecha a izquierda: el primero queda al borde.
    public PanelLine Buttons(params PanelAction[] acts)
    {
        Act = acts.Length > 0 ? acts[0] : null;
        Act2 = acts.Length > 1 ? acts[1] : null;
        More = acts.Skip(2).ToArray();
        return this;
    }
    public IEnumerable<PanelAction> AllButtons { get { return new[] { Act, Act2 }.Concat(More).Where(a => a != null); } }
}
