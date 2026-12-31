using System.Globalization;
using System.Windows;
using System.Windows.Media;
using RQ.Core;

namespace RQ.App.Controls;

/// <summary>Série de conexões TCP. Uma falha abre lacuna na linha e recebe um X; nunca é ligada aos vizinhos.</summary>
public sealed class LatencyChart : FrameworkElement
{
    public static readonly DependencyProperty SamplesProperty = DependencyProperty.Register(nameof(Samples), typeof(IReadOnlyList<ProbeSample>), typeof(LatencyChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public IReadOnlyList<ProbeSample>? Samples { get => (IReadOnlyList<ProbeSample>?)GetValue(SamplesProperty); set => SetValue(SamplesProperty, value); }

    static Brush B(string h) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(h)); b.Freeze(); return b; }
    static readonly Brush Muted = B("#A4AFB9"), Accent = B("#E4B670"), Fail = B("#F0958A");
    static readonly Pen Grid = new(B("#353E49"), 1), Line = new(Accent, 2) { LineJoin = PenLineJoin.Round }, Cross = new(Fail, 2);

    protected override void OnRender(DrawingContext dc)
    {
        const double left = 52, right = 10, top = 12, bottom = 22;
        double w = ActualWidth - left - right, h = ActualHeight - top - bottom;
        if (w < 20 || h < 20) return;
        void Text(string t, double x, double y, bool alignRight = false)
        {
            var f = new FormattedText(t, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11, Muted, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(f, new(alignRight ? x - f.Width : x, y - f.Height / 2));
        }
        var s = (Samples ?? []).Where(x => x.Outcome != ProbeOutcome.Cancelled).TakeLast(120).ToList();
        if (s.Count == 0) { Text("Sem amostras. O gráfico aparece quando a medição começar.", left, top + h / 2); return; }
        var ok = s.Where(x => x.IsSuccess).Select(x => x.Ms!.Value).ToList();
        double lo = ok.Count > 0 ? ok.Min() : 0, hi = ok.Count > 0 ? ok.Max() : 100, pad = Math.Max(2, (hi - lo) * .2);
        lo = Math.Max(0, lo - pad); hi += pad;
        for (var i = 0; i <= 2; i++)
        {
            var y = top + h * i / 2; dc.DrawLine(Grid, new(left, y), new(left + w, y));
            Text($"{(hi - (hi - lo) * i / 2):0.#} ms", left - 6, y, true);
        }
        Point At(int i) => new(left + (s.Count == 1 ? w / 2 : w * i / (s.Count - 1)), s[i].Ms is { } v ? top + h * (hi - v) / (hi - lo) : top + h);
        for (var i = 0; i < s.Count; i++)
        {
            var p = At(i);
            if (s[i].IsSuccess)
            {
                if (i > 0 && s[i - 1].IsSuccess) dc.DrawLine(Line, At(i - 1), p);
                dc.DrawEllipse(Accent, null, p, 2.2, 2.2);
            }
            else { dc.DrawLine(Cross, new(p.X - 4, p.Y - 8), new(p.X + 4, p.Y)); dc.DrawLine(Cross, new(p.X + 4, p.Y - 8), new(p.X - 4, p.Y)); }
        }
        Text($"{s.Count} tentativas; X marca falha", left, ActualHeight - 8);
    }
    protected override Size MeasureOverride(Size a) => new(double.IsInfinity(a.Width) ? 300 : a.Width, double.IsInfinity(a.Height) ? 130 : a.Height);
}
