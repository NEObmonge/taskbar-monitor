using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Text.RegularExpressions;

// Logos de Jira y Git en línea (y el isotipo de Neo, relleno), como los íconos nativos de Windows. Jira y Claude son de Arcticons
// (CC BY-SA 4.0, https://github.com/Arcticons-Team/Arcticons); Git, de Tabler Icons (MIT, https://tabler.io/icons).
static class Logos
{
    // Cada logo: trazados SVG y círculos (x, y, radio) que se dibujan como línea, en sus propias coordenadas.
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
    // Isotipo de Neotecnologías (la "N" de cinta, sin texto), calcado del logo oficial en blanco del design system de
    // Neo: contorno exterior y el hueco, en px del PNG original (364 × 183). Va relleno, no como línea.
    const string NeoPath = "M134.5 0 141 -0.4 149 0.7 157 3.6 164 7.8 171.5 14 246.1 87 252 91.3 259 95.2 265 97.3 270 97.8 274 97.5 278 96.3 282.9 93 286 90 332.4 22 328 20.7 321 19.7 307 19.5 298 20.7 288 23.7 277.1 29 269 34.6 260 43 251 54 249 55.5 245 56.6 241 56.2 236.6 53 234.6 49 234.7 44 236 41.3 241.5 34 251 24 264 13.7 277 6.7 292 1.7 304 -0.2 320 -0.3 334 1.7 342 3.8 350 6.7 362.7 13 306.3 96 263.5 158 255 167.2 246 174.3 236 179.3 228 181.3 219 181.5 212 180.2 203 176.4 197 172.5 190.6 167 119 96.6 114 92.5 105 86.8 100 84.8 94 83.5 89 83.6 85 84.7 79 88.6 75.7 92 30 159 33 160.3 39 161.3 52 162 60 161.4 73 158.1 82 154.2 90 149.3 96 144.5 104 136.5 111 127.6 114 125.5 118 124.6 122 125.5 124 126.6 126.3 129 128 134 127.4 138 126.5 140 120.3 148 108 160.4 102 165.1 94 170.3 84 175.2 71 179.4 59 181.4 42 181.5 27 179.2 12 174.4 1 169.2 -0.2 168 97.6 25 102 19.5 108 13.5 115 7.9 120 4.8 127 1.7ZM136 19.8 131 21.5 127 23.7 122 27.5 117 32.5 112.6 38 95.6 63 96 63.6 103 64.9 111 67.7 117 70.6 126 76.5 132 81.5 207.1 155 215 160.2 220 161.5 226 161.5 230 160.5 236 157.3 244.4 150 249.4 144 266.9 118 259 116.3 251 113.4 245 110.4 236 104.4 229.6 99 157 27.6 152 23.6 146 20.6 141 19.5Z";
    // Lado del dibujo dentro del cuadro de 16 px, para que se vea del mismo tamaño que los glifos de Segoe Fluent Icons.
    static float Size(string key) { return key == "jira" ? 12.5f : key == "git" ? 14f : 14f; }

    // Dibuja el logo centrado en el cuadro, como línea con suavizado. Se traza con un lápiz (rellenar una Region
    // lo dejaría pixelado: GDI+ pinta las regiones sin suavizado). El grosor va en píxeles reales.
    public static void Draw(Graphics g, string key, RectangleF box, Color color, float strokePx)
    {
        DrawPaths(g, key == "jira" ? JiraPaths : GitPaths,
            key == "git" ? GitCircles : new float[0][], Size(key), box, color, strokePx);
    }

    // Claude: el destello, con su naranja. Trazado de Arcticons (CC BY-SA 4.0), con los rayos más gruesos para que se lea
    // como el de la app a 16 px.
    const string ClaudePath = "M23.956 24.475L9.652 14.182m14.304 10.293L15.763 7.299m8.193 17.176l3.233-16.747m-3.233 16.747L35.97 11.263M23.956 24.475l17.237-2.764m-17.237 2.764l17.353 3.839m-17.353-3.839l13.392 11.472M23.956 24.475l9.108 14.512m-9.108-14.512l-.849 16.262m.849-16.262l-9.178 14.343m9.178-14.343l-13.15 8.935m13.15-8.935l-17.23-1.19";
    static readonly Color ClaudeOrange = Color.FromArgb(217, 119, 87);

    public static void DrawClaude(Graphics g, RectangleF box, float alpha)
    {
        using (var path = Parse(ClaudePath))
        {
            var b = path.GetBounds();
            float k = box.Width * 0.86f / Math.Max(b.Width, b.Height);
            using (var m = new Matrix()) { m.Translate(box.X + box.Width / 2, box.Y + box.Height / 2); m.Scale(k, k); m.Translate(-23.956f, -24.475f); path.Transform(m); }
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            using (var pen = new Pen(Anim.Fade(ClaudeOrange, alpha * 0.6f), /* al 60 %: avisa sin destacar más que el tipo de tarea */ box.Width / 16f * 1.9f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round }) g.DrawPath(pen, path);
            g.Restore(state);
        }
    }

    // Repositorio: el libro que usa GitHub (Octicons, MIT, https://github.com/primer/octicons), relleno, en 16 × 16.
    const string RepoPath = "M2 2.5A2.5 2.5 0 0 1 4.5 0h8.75a.75.75 0 0 1 .75.75v12.5a.75.75 0 0 1-.75.75h-2.5a.75.75 0 0 1 0-1.5h1.75v-2h-8a1 1 0 0 0-.714 1.7.75.75 0 1 1-1.072 1.05A2.495 2.495 0 0 1 2 11.5Zm10.5-1h-8a1 1 0 0 0-1 1v6.708A2.486 2.486 0 0 1 4.5 9h8ZM5 12.25a.25.25 0 0 1 .25-.25h3.5a.25.25 0 0 1 .25.25v3.25a.25.25 0 0 1-.4.2l-1.45-1.087a.249.249 0 0 0-.3 0L5.4 15.7a.25.25 0 0 1-.4-.2Z";

    public static void DrawRepo(Graphics g, RectangleF box, Color color)
    {
        using (var path = Parse(RepoPath))
        {
            path.FillMode = FillMode.Alternate;
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Half; // cada unidad del dibujo, en un píxel exacto
            g.TranslateTransform((float)Math.Round(box.X), (float)Math.Round(box.Y));
            g.ScaleTransform(box.Width / 16f, box.Width / 16f);
            using (var b = new SolidBrush(color)) g.FillPath(b, path);
            g.Restore(state);
        }
    }

    // El isotipo relleno, centrado en el cuadro con el ancho indicado en px reales. Con suavizado y PixelOffsetMode.Half
    // las coordenadas son bordes de píxel: el centro del cuadro es el centro real y el borde sale parejo, sin el medio
    // píxel corrido que GDI+ aplica por defecto.
    public static void DrawNeo(Graphics g, RectangleF box, float widthPx, Color color)
    {
        using (var path = Parse(NeoPath))
        {
            path.FillMode = FillMode.Alternate; // el contorno interior es un hueco
            var bounds = path.GetBounds();
            float k = widthPx / bounds.Width;
            using (var m = new Matrix())
            {
                m.Translate(box.X + box.Width / 2, box.Y + box.Height / 2);
                m.Scale(k, k);
                m.Translate(-(bounds.X + bounds.Width / 2), -(bounds.Y + bounds.Height / 2));
                path.Transform(m);
            }
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            using (var b = new SolidBrush(color)) g.FillPath(b, path);
            g.Restore(state);
        }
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
    public static GraphicsPath Parse(string d)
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
