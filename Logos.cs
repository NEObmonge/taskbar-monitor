using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Text.RegularExpressions;

// Logos de Claude, Jira y Git en línea, como los íconos nativos de Windows. Claude y Jira son de Arcticons
// (CC BY-SA 4.0, https://github.com/Arcticons-Team/Arcticons); Git, de Tabler Icons (MIT, https://tabler.io/icons).
static class Logos
{
    // Cada logo: trazados SVG y círculos (x, y, radio) que se dibujan como línea, en sus propias coordenadas.
    static readonly string[] ClaudePaths =
    {
        "M23.956 24.475L9.652 14.182m14.304 10.293L15.763 7.299m8.193 17.176l3.233-16.747m-3.233 16.747L35.97 11.263M23.956 24.475l17.237-2.764m-17.237 2.764l17.353 3.839m-17.353-3.839l13.392 11.472M23.956 24.475l9.108 14.512m-9.108-14.512l-.849 16.262m.849-16.262l-9.178 14.343m9.178-14.343l-13.15 8.935m13.15-8.935l-17.23-1.19"
    };
    static readonly string[] JiraPaths =
    {
        "M5.5 22.972za8.736 8.736 0 0 0 8.736 8.736h2.056v2.056a8.736 8.736 0 0 0 8.736 8.736V22.972Z",
        "M14.236 14.236za8.736 8.736 0 0 0 8.736 8.736h2.056v2.056a8.736 8.736 0 0 0 8.736 8.736V14.236Z",
        "M22.972 5.5za8.736 8.736 0 0 0 8.736 8.736h2.056v2.056a8.736 8.736 0 0 0 8.736 8.736V5.5Z"
    };
    // Repositorios: "git-merge" de Tabler, una rama que se une a la principal; a 16 px se lee mejor que el rombo de Git.
    static readonly string[] GitPaths =
    {
        "M7 18m-2 0a2 2 0 1 0 4 0a2 2 0 1 0 -4 0", "M7 6m-2 0a2 2 0 1 0 4 0a2 2 0 1 0 -4 0",
        "M17 12m-2 0a2 2 0 1 0 4 0a2 2 0 1 0 -4 0", "M7 8l0 8", "M7 8a4 4 0 0 0 4 4h4"
    };
    static readonly float[][] GitCircles = new float[0][];
    // Lado del dibujo dentro del cuadro de 16 px, para que se vea del mismo tamaño que los glifos de Segoe Fluent Icons.
    static float Size(string key) { return key == "jira" ? 12.5f : key == "git" ? 14f : 14f; }

    // Dibuja el logo centrado en el cuadro, como línea con suavizado. Se traza con un lápiz (rellenar una Region
    // lo dejaría pixelado: GDI+ pinta las regiones sin suavizado). El grosor va en píxeles reales.
    public static void Draw(Graphics g, string key, RectangleF box, Color color, float strokePx)
    {
        DrawPaths(g, key == "claude" ? ClaudePaths : key == "jira" ? JiraPaths : GitPaths,
            key == "git" ? GitCircles : new float[0][], Size(key), box, color, strokePx);
    }

    // Trazados SVG (y puntos llenos) centrados en el cuadro con el lado indicado en px de un cuadro de 16.
    public static void DrawPaths(Graphics g, string[] paths, float[][] circles, float size, RectangleF box, Color color, float strokePx)
    {
        using (var all = new GraphicsPath())
        {
            foreach (var d in paths) using (var p = Parse(d)) all.AddPath(p, false);
            var bounds = all.GetBounds();
            var dots = new GraphicsPath(); // los nodos de Git van llenos, como en el original (radio 1 con línea de 2)
            foreach (var c in circles) dots.AddEllipse(c[0] - 2 * c[2], c[1] - 2 * c[2], 4 * c[2], 4 * c[2]);
            float k = size / 16f * box.Width / Math.Max(bounds.Width, bounds.Height);
            using (var m = new Matrix())
            {
                // Centro en un píxel entero: las líneas rectas caen sobre una fila o columna de píxeles y se ven nítidas.
                m.Translate((float)Math.Round(box.X + box.Width / 2), (float)Math.Round(box.Y + box.Height / 2));
                m.Scale(k, k);
                m.Translate(-(bounds.X + bounds.Width / 2), -(bounds.Y + bounds.Height / 2));
                dots.Transform(m);
                all.Transform(m); // se escala el trazado y no el lápiz: el grosor queda exacto en píxeles
            }
            var snapped = Snap(all); // cada punto al centro de un píxel, como hace el hinting de las fuentes
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(color, strokePx) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                g.DrawPath(pen, snapped);
            snapped.Dispose();
            using (var b = new SolidBrush(color)) g.FillPath(b, dots);
            dots.Dispose();
            g.Restore(state);
        }
    }
    static GraphicsPath Snap(GraphicsPath path)
    {
        var points = path.PathPoints;
        for (int i = 0; i < points.Length; i++) points[i] = new PointF((float)Math.Round(points[i].X), (float)Math.Round(points[i].Y));
        return new GraphicsPath(points, path.PathTypes, path.FillMode);
    }

    // Lector mínimo de trazados SVG: M L H V C S Q A Z, absolutos y relativos.
    static GraphicsPath Parse(string d)
    {
        var path = new GraphicsPath(FillMode.Winding);
        var tokens = new List<string>();
        foreach (Match m in Regex.Matches(d, @"[A-Za-z]|-?(?:\d+\.?\d*|\.\d+)(?:[eE]-?\d+)?")) tokens.Add(m.Value);
        int i = 0;
        char cmd = 'M';
        PointF cur = PointF.Empty, start = PointF.Empty, lastCtrl = PointF.Empty;
        Func<float> num = () => float.Parse(tokens[i++], CultureInfo.InvariantCulture);
        while (i < tokens.Count)
        {
            if (char.IsLetter(tokens[i][0])) cmd = tokens[i++][0];
            bool rel = char.IsLower(cmd);
            float ox = rel ? cur.X : 0, oy = rel ? cur.Y : 0;
            switch (char.ToUpper(cmd))
            {
                case 'M':
                    path.StartFigure();
                    cur = start = new PointF(ox + num(), oy + num());
                    cmd = rel ? 'l' : 'L'; // coordenadas extra después de M son líneas
                    break;
                case 'L': { var p = new PointF(ox + num(), oy + num()); path.AddLine(cur, p); cur = p; break; }
                case 'H': { var p = new PointF(ox + num(), cur.Y); path.AddLine(cur, p); cur = p; break; }
                case 'V': { var p = new PointF(cur.X, oy + num()); path.AddLine(cur, p); cur = p; break; }
                case 'C':
                {
                    var c1 = new PointF(ox + num(), oy + num()); var c2 = new PointF(ox + num(), oy + num()); var p = new PointF(ox + num(), oy + num());
                    path.AddBezier(cur, c1, c2, p); lastCtrl = c2; cur = p; break;
                }
                case 'S':
                {
                    var c1 = new PointF(2 * cur.X - lastCtrl.X, 2 * cur.Y - lastCtrl.Y);
                    var c2 = new PointF(ox + num(), oy + num()); var p = new PointF(ox + num(), oy + num());
                    path.AddBezier(cur, c1, c2, p); lastCtrl = c2; cur = p; break;
                }
                case 'Q':
                {
                    var q = new PointF(ox + num(), oy + num()); var p = new PointF(ox + num(), oy + num());
                    path.AddBezier(cur, Lerp(cur, q, 2f / 3), Lerp(p, q, 2f / 3), p); lastCtrl = q; cur = p; break;
                }
                case 'A':
                {
                    float rx = num(), ry = num(), rot = num(); bool large = num() != 0, sweep = num() != 0;
                    var p = new PointF(ox + num(), oy + num());
                    Arc(path, cur, p, rx, ry, rot, large, sweep); cur = p; break;
                }
                case 'Z':
                    path.CloseFigure(); cur = start; break;
                default: i++; break;
            }
        }
        return path;
    }

    static PointF Lerp(PointF a, PointF b, float t) { return new PointF(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t); }

    // Arco elíptico de SVG convertido a curvas Bézier (parametrización por el centro).
    static void Arc(GraphicsPath path, PointF p0, PointF p1, float rx, float ry, float rotDeg, bool large, bool sweep)
    {
        if (rx == 0 || ry == 0) { path.AddLine(p0, p1); return; }
        double phi = rotDeg * Math.PI / 180, cos = Math.Cos(phi), sin = Math.Sin(phi);
        double dx = (p0.X - p1.X) / 2.0, dy = (p0.Y - p1.Y) / 2.0;
        double x1 = cos * dx + sin * dy, y1 = -sin * dx + cos * dy;
        double rxs = Math.Abs(rx), rys = Math.Abs(ry);
        double lambda = x1 * x1 / (rxs * rxs) + y1 * y1 / (rys * rys);
        if (lambda > 1) { rxs *= Math.Sqrt(lambda); rys *= Math.Sqrt(lambda); }
        double n = rxs * rxs * rys * rys - rxs * rxs * y1 * y1 - rys * rys * x1 * x1;
        double den = rxs * rxs * y1 * y1 + rys * rys * x1 * x1;
        double coef = (large == sweep ? -1 : 1) * Math.Sqrt(Math.Max(0, n / den));
        double cx1 = coef * rxs * y1 / rys, cy1 = -coef * rys * x1 / rxs;
        double cx = cos * cx1 - sin * cy1 + (p0.X + p1.X) / 2.0, cy = sin * cx1 + cos * cy1 + (p0.Y + p1.Y) / 2.0;
        double th1 = Math.Atan2((y1 - cy1) / rys, (x1 - cx1) / rxs);
        double dth = Math.Atan2((-y1 - cy1) / rys, (-x1 - cx1) / rxs) - th1;
        if (sweep && dth < 0) dth += 2 * Math.PI;
        if (!sweep && dth > 0) dth -= 2 * Math.PI;
        int segments = Math.Max(1, (int)Math.Ceiling(Math.Abs(dth) / (Math.PI / 2)));
        double step = dth / segments, k = 4.0 / 3 * Math.Tan(step / 4);
        Func<double, PointF> at = t => new PointF((float)(cx + rxs * Math.Cos(t) * cos - rys * Math.Sin(t) * sin), (float)(cy + rxs * Math.Cos(t) * sin + rys * Math.Sin(t) * cos));
        Func<double, PointF> deriv = t => new PointF((float)(-rxs * Math.Sin(t) * cos - rys * Math.Cos(t) * sin), (float)(-rxs * Math.Sin(t) * sin + rys * Math.Cos(t) * cos));
        double a = th1;
        for (int s = 0; s < segments; s++)
        {
            double b = a + step;
            PointF pa = at(a), pb = at(b), da = deriv(a), db = deriv(b);
            path.AddBezier(pa, new PointF((float)(pa.X + k * da.X), (float)(pa.Y + k * da.Y)),
                new PointF((float)(pb.X - k * db.X), (float)(pb.Y - k * db.Y)), pb);
            a = b;
        }
    }
}
