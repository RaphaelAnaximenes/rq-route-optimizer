using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using RQ.Core;

namespace RQ.App.Controls;

/// <summary>Mapa vetorial offline. Só desenha pontos com localização informada ou estimada por uma base local.</summary>
public sealed class RouteMap : FrameworkElement
{
    public static readonly DependencyProperty ModelProperty = DependencyProperty.Register(nameof(Model), typeof(MapModel), typeof(RouteMap),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public MapModel? Model { get => (MapModel?)GetValue(ModelProperty); set => SetValue(ModelProperty, value); }

    static readonly Lazy<Geometry> Land = new(() =>
    {
        using var s = typeof(RouteMap).Assembly.GetManifestResourceStream("world-land.txt")!;
        using var r = new StreamReader(s);
        var g = Geometry.Parse("F1 " + r.ReadToEnd().Replace('\n', ' ')); g.Freeze(); return g;
    });
    static Brush B(string hex, double opacity = 1) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)) { Opacity = opacity }; b.Freeze(); return b; }
    static Pen P(string hex, double w, DashStyle? dash = null, double opacity = 1)
    { var p = new Pen(B(hex, opacity), w) { DashStyle = dash ?? DashStyles.Solid, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }; p.Freeze(); return p; }
    static readonly Brush Background = B("#20272F"), LandBrush = B("#39434B"), Text = B("#F1F3F5"), Muted = B("#A4AFB9"), Accent = B("#E4B670"), Success = B("#9DE2BB");
    static readonly Pen LandPen = P("#525F69", .9), GridPen = P("#313D47", 1, new DashStyle([3, 5], 0)), Glow = P("#E4B670", 8, null, .14), Line = P("#E4B670", 2.4),
        Gap = P("#E4B670", 2.4, new DashStyle([1.5, 3], 0)), Reference = P("#A4AFB9", 1.8, new DashStyle([4, 3.5], 0), .75), Halo = P("#20272F", 3.5);

    (double Scale, double X, double Y) Fit()
    {
        var s = Math.Max(.01, Math.Min(ActualWidth / MapProjection.Width, ActualHeight / MapProjection.Height));
        return (s, (ActualWidth - MapProjection.Width * s) / 2, (ActualHeight - MapProjection.Height * s) / 2);
    }
    Point At(MapPoint p) { var (s, ox, oy) = Fit(); var (x, y) = MapProjection.Project(p.Latitude, p.Longitude); return new(ox + x * s, oy + y * s); }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth < 2 || ActualHeight < 2) return;
        dc.DrawRectangle(Background, null, new(0, 0, ActualWidth, ActualHeight));
        dc.PushClip(new RectangleGeometry(new(0, 0, ActualWidth, ActualHeight)));
        var (scale, ox, oy) = Fit();
        dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, ox, oy));
        for (var x = 100; x < 1000; x += 100) dc.DrawLine(GridPen, new(x, 0), new(x, MapProjection.Height));
        for (var y = 80; y < 580; y += 80) dc.DrawLine(GridPen, new(0, y), new(MapProjection.Width, y));
        dc.DrawGeometry(LandBrush, LandPen, Land.Value);
        dc.Pop();

        if (Model is { } m)
        {
            foreach (var s in m.Reference) dc.DrawGeometry(null, Reference, Curve(At(s.From), At(s.To), .08));
            foreach (var s in m.Selected)
            {
                var g = Curve(At(s.From), At(s.To), .2);
                dc.DrawGeometry(null, Glow, g); dc.DrawGeometry(null, s.HasGap ? Gap : Line, g);
                if (s.HasGap) Label(dc, "?", Accent, 13, g.GetFlattenedPathGeometry().Bounds is var b ? new(b.X + b.Width / 2, b.Y + b.Height / 2 - 16) : default, true);
            }
            foreach (var p in m.Points)
            {
                var c = At(p);
                // Outro ponto logo à direita cobriria o texto: nesse caso o rótulo vai para a esquerda.
                var crowded = m.Points.Any(o => o != p && At(o) is var q && q.X >= c.X && q.X - c.X < 130 && Math.Abs(q.Y - c.Y) < 22);
                Label(dc, p.Label, Text, 11.5, new(c.X + (crowded ? -10 : 10), c.Y - 9), false, left: crowded);
            }
            foreach (var p in m.Points) dc.DrawEllipse(p.IsDestination ? Success : Accent, Halo, At(p), 6, 6);
            if (m.Points.Count == 0) Label(dc, m.Caption, Text, 13, new(ActualWidth / 2, ActualHeight / 2 - 10), true, 9);
        }
        dc.Pop();
    }

    static Geometry Curve(Point a, Point b, double bend)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(a, false, false);
            c.QuadraticBezierTo(new((a.X + b.X) / 2 - Math.Abs(b.Y - a.Y) * bend * .5, (a.Y + b.Y) / 2 - Math.Abs(b.X - a.X) * bend), b, true, true);
        }
        g.Freeze(); return g;
    }

    void Label(DrawingContext dc, string text, Brush brush, double size, Point at, bool center, double pad = 4, bool left = false)
    {
        var f = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(new("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip)
        { MaxTextWidth = Math.Max(40, ActualWidth - 32), TextAlignment = TextAlignment.Left };
        if (center) at.X -= f.Width / 2; else if (left) at.X -= f.Width;
        at.X = Math.Clamp(at.X, 4, Math.Max(4, ActualWidth - f.Width - 4));
        dc.DrawRoundedRectangle(B("#20272F", .84), null, new(at.X - pad, at.Y - pad / 2, f.Width + pad * 2, f.Height + pad), 5, 5);
        dc.DrawText(f, at);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var pos = e.GetPosition(this);
        var tip = Model?.Points.FirstOrDefault(p => (At(p) - pos).Length < 12)?.Tooltip;
        if (!Equals(ToolTip, tip)) ToolTip = tip;
    }
    protected override Size MeasureOverride(Size a) => new(double.IsInfinity(a.Width) ? 400 : a.Width, double.IsInfinity(a.Height) ? 232 : a.Height);
}
