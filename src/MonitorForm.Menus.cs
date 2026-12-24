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

// Los menús desplegables y de clic derecho, con su submenú.
partial class MonitorForm
{
    string menuOwner;            // la tarjeta a la que pertenece el menú abierto
    Point? ctxPoint;             // dónde se hizo el clic derecho
    Rectangle menuButton;        // el botón que abrió el menú (vacío si se abrió con clic derecho)
    int menuAway;                // desde cuándo el mouse está lejos del menú (0: está encima)
    int subAway;                 // desde cuándo el mouse está en otra opción que la del submenú abierto
    List<PanelAction> ctxActions = new List<PanelAction>();

    void CloseMenu()
    {
        if (submenu.Visible) submenu.CloseNow();
        popup.Held = null;
        if (!menu.Visible) return;
        menu.CloseNow();
        menuAway = subAway = 0;
        popup.Touch(); // el botón del menú vuelve a su color
    }

    // El mismo menú, debajo de un botón del panel y alineado a su borde derecho; con el menú ya abierto, lo cierra.
    void ToggleButtonMenu(List<PanelAction> acts, Rectangle button)
    {
        bool same = menu.IsOpen && menuButton == button;
        CloseMenu();
        if (same) return;
        ctxPoint = null;
        ctxActions = acts;
        menuButton = button;
        menuOwner = popup.Key;
        menu.S = scale;
        menu.Light = lightTheme;
        int width = (int)(250 * scale);
        popup.Held = popup.HoverId; // el botón sigue a la vista mientras su menú está abierto
        menu.OpenFor("ctx-menu", new Rectangle(button.Right - width, button.Top, width, button.Height), Native.ABE_TOP);
    }

    // Clic derecho sobre una fila: sus acciones en un menú donde está el mouse. Un worktree abre su menú de siempre.
    void OpenContextMenu(List<PanelAction> acts, Point at, Rectangle rowRect)
    {
        CloseMenu();
        ctxPoint = at;
        var more = acts.FirstOrDefault(a => a.Id.StartsWith("more:"));
        if (more != null) { more.Run(); ctxPoint = null; return; }
        ctxPoint = null;
        ctxActions = acts;
        menuButton = Rectangle.Empty;
        menuOwner = popup.Key;
        menu.S = scale;
        menu.Light = lightTheme;
        menu.OpenFor("ctx-menu", new Rectangle(at.X, at.Y - (int)(10 * scale), 1, 1), Native.ABE_TOP);
    }

    // Las opciones de un menú contextual o de su submenú.
    List<PanelLine> MenuLines(IEnumerable<PanelAction> acts)
    {
        var lines = new List<PanelLine>();
        foreach (var a in acts.Where(x => x != null))
        {
            var act = a;
            var row = PanelLine.Row(act.Label ?? act.Tip, "");
            row.Icon = act.Icon;
            if (act.Section != null) { var head = PanelLine.Header(act.Section); head.Right = act.SectionCount; lines.Add(head); }
            else if (act.SeparatorBefore && lines.Count > 0) lines.Add(PanelLine.Header("")); // otra sección
            row.Arrow = act.Children != null;
            row.Check = act.Checked;
            if (act.Value != null) { row.Right = act.Value; row.PlainRight = true; }
            if (!act.Enabled) row.LeftColor = Color.FromArgb(120, lightTheme ? Color.Black : Color.White);
            else if (act.Run != null || act.Children != null) row.OnClick(new PanelAction { Id = "ctx:" + act.Id, Run = () => { if (act.Children != null) OpenSubmenu(act); else { CloseMenu(); Safe(act.Run); } } });
            lines.Add(row);
        }
        return lines;
    }

    void OpenSubmenu(PanelAction act)
    {
        string id = "ctx:" + act.Id;
        if (submenu.IsOpen && menu.Held == id) return;
        var row = menu.ButtonRect(id);
        if (!row.HasValue) return;
        menu.Held = id;
        submenu.S = scale;
        submenu.Light = lightTheme;
        submenu.Source = k => MenuLines(act.Children());
        // Pegado a la derecha del menú, con su primera opción a la altura de la que lo abre.
        submenu.OpenFor("ctx-sub-menu", new Rectangle(menu.Left, row.Value.Top, menu.Width - (int)(8 * scale), row.Value.Height), Native.ABE_LEFT);
    }

    // Los menús se comportan como los del clic derecho: el submenú se abre al pasar el mouse por su opción, y todo se
    // cierra al alejar el mouse un momento. (Un clic fuera también los cierra: ver WatchClicks.)
    void TrackMenu(Point p, int now)
    {
        if (!menu.IsOpen) return;
        bool inMenu = menu.Contains(p);
        if (inMenu && (menu.Key == "ctx-menu" || menu.Key == "jira-menu"))
        {
            var over = ctxActions.FirstOrDefault(a => a != null && "ctx:" + a.Id == menu.HoverId);
            if (over != null && over.Children != null) { subAway = 0; OpenSubmenu(over); }
            else if (submenu.IsOpen)
            {
                // Una pausa corta: deja cruzar en diagonal hacia el submenú sin que se cierre.
                if (subAway == 0) subAway = now;
                else if (now - subAway > 250) { submenu.CloseNow(); menu.Held = null; menu.Touch(); subAway = 0; }
            }
        }
        else subAway = 0;
        int near = (int)(24 * scale);
        Func<Rectangle, bool> close = r => { r.Inflate(near, near); return r.Contains(p); };
        if (close(menu.Bounds) || (submenu.IsOpen && close(submenu.Bounds)) || (!menuButton.IsEmpty && close(menuButton))) menuAway = 0;
        else if (menuAway == 0) menuAway = now;
        else if (now - menuAway > 300) CloseMenu();
    }
}
