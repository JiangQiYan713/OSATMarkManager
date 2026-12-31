using System.Globalization;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using OsatMark.Core.Mapping;
using OsatMark.Core.Model;

namespace OsatMark.App.Controls;

public sealed record MapScene(Recipe Recipe, string Process, IReadOnlyDictionary<int, string> Codes,
    IReadOnlySet<int>? Changed = null, bool LaserMask = false, int? Highlight = null, bool ShowNumbers = false)
{
    public UnitMap Units { get; } = new(Recipe);
    public ProcessView View { get; } = Recipe.View(Process);
}

/// <summary>按工程方向绘制 LF，支持点选与框选。所有单元一次绘制，几千格也不会产生大量控件。</summary>
public sealed class LeadframeView : Control
{
    public static readonly StyledProperty<MapScene?> SceneProperty = AvaloniaProperty.Register<LeadframeView, MapScene?>(nameof(Scene));
    public static readonly StyledProperty<double> ZoomProperty = AvaloniaProperty.Register<LeadframeView, double>(nameof(Zoom), 1);
    public static readonly StyledProperty<bool> SelectableProperty = AvaloniaProperty.Register<LeadframeView, bool>(nameof(Selectable));

    /// <summary>点击单个单元时执行，参数为标准编号。</summary>
    public static readonly StyledProperty<ICommand?> PickCommandProperty = AvaloniaProperty.Register<LeadframeView, ICommand?>(nameof(PickCommand));

    private static readonly IBrush Metal = Brush.Parse("#C9D1D8"), Body = Brush.Parse("#F7F9FA"), Ink = Brush.Parse("#17212B"),
        Muted = Brush.Parse("#5A6875"), Good = Brush.Parse("#E3EFE8"), Skip = Brush.Parse("#2B3640"), Unknown = Brush.Parse("#6B7280");
    private static readonly IPen Edge = new Pen(Brush.Parse("#71808D"), 1), Grid = new Pen(Brush.Parse("#B6C2CB"), 1),
        ChangedPen = new Pen(Brush.Parse("#0B6E99"), 2.5), HighlightPen = new Pen(Brush.Parse("#0B6E99"), 4),
        SelectPen = new Pen(Brush.Parse("#0B6E99"), 2, DashStyle.Dash);
    private static readonly IBrush SelectFill = new SolidColorBrush(Color.Parse("#0B6E99"), 0.18);
    private readonly Dictionary<string, IBrush> _brushes = [];
    private Point? _from;
    private Point _to;

    static LeadframeView()
    {
        AffectsRender<LeadframeView>(SceneProperty, ZoomProperty);
        AffectsMeasure<LeadframeView>(SceneProperty, ZoomProperty);
    }

    public MapScene? Scene { get => GetValue(SceneProperty); set => SetValue(SceneProperty, value); }
    public double Zoom { get => GetValue(ZoomProperty); set => SetValue(ZoomProperty, value); }
    public bool Selectable { get => GetValue(SelectableProperty); set => SetValue(SelectableProperty, value); }

    public ICommand? PickCommand { get => GetValue(PickCommandProperty); set => SetValue(PickCommandProperty, value); }

    public event Action<IReadOnlyList<int>, bool>? UnitsSelected;
    public event Action<int?>? UnitHovered;

    private const double Rail = 30, LabelW = 30, LabelH = 20, Side = 26, Foot = 22;

    // 放在 ScrollViewer 中时可用空间为无限大，因此以父容器视口为基准再乘缩放。
    protected override Size MeasureOverride(Size available)
    {
        var view = (this.Parent as Control)?.Bounds.Size ?? default;
        var w = double.IsInfinity(available.Width) ? Math.Max(400, view.Width - 2) : available.Width;
        var h = double.IsInfinity(available.Height) ? Math.Max(200, view.Height - 2) : available.Height;
        return new Size(w * Zoom, h * Zoom);
    }

    private (Rect Frame, Rect Area, double Cw, double Ch) Layout(MapScene s)
    {
        var rows = s.Units.Rows;
        var cols = s.Units.Cols;
        var w = Bounds.Width - LabelW - 4 - Side * 2;
        var h = Bounds.Height - LabelH - Foot - Rail * 2;
        var cw = Math.Max(2, w / cols);
        var ch = Math.Max(2, h / rows);
        // 单元保持接近方形，不随窗口任意拉伸。
        cw = Math.Min(cw, ch * 1.25);
        ch = Math.Min(ch, cw * 1.6);
        var area = new Rect(LabelW + Side + (w - cw * cols) / 2, LabelH + Rail + (h - ch * rows) / 2, cw * cols, ch * rows);
        return (area.Inflate(new Thickness(Side, Rail)), area, cw, ch);
    }

    public override void Render(DrawingContext g)
    {
        g.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // 使空白处也能接收指针
        if (Scene is not { } s) return;
        var (frame, area, cw, ch) = Layout(s);
        DrawFrame(g, s, frame);
        var o = s.View.Orientation;
        Text(g, $"缺口{(o.Notch == NotchSide.Left ? "左" : "右")} · 多孔边{(o.Porous == PorousSide.Top ? "上" : "下")} · 树脂面朝{(s.Recipe.FaceOf(s.View) == ResinFace.Up ? "上" : "下")}",
            13, Ink, new(frame.Center.X, frame.Bottom + 12), true);

        var rows = s.Units.Rows;
        var cols = s.Units.Cols;
        var stepX = LabelStep(cw, 20);
        var stepY = LabelStep(ch, 15);
        for (var c = 0; c < cols; c++)
        {
            var x = s.Units.AxisLabel(new(0, c), s.View.AxisOrigin).X;
            if (x == 1 || x % stepX == 0) Text(g, x.ToString(), 11, Muted, new(area.X + (c + .5) * cw, frame.Y - 10));
        }
        for (var r = 0; r < rows; r++)
        {
            var y = s.Units.AxisLabel(new(r, 0), s.View.AxisOrigin).Y;
            if (y == 1 || y % stepY == 0) Text(g, y.ToString(), 11, Muted, new(frame.X - 14, area.Y + (r + .5) * ch));
        }

        for (var r = 0; r < rows; r++)
            for (var c = 0; c < cols; c++)
            {
                var unit = s.Units.UnitAt(new(r, c), s.View.Orientation);
                var rect = new Rect(area.X + c * cw, area.Y + r * ch, cw, ch);
                var code = s.Codes.GetValueOrDefault(unit, Recipe.GoodCode);
                var def = s.Recipe.FindCode(code);
                var good = def is { IsGood: true };
                var symbol = !good && !s.LaserMask && def is { Shape: not MarkShape.Fill };
                g.DrawRectangle(good ? Good : symbol ? Brushes.White : s.LaserMask ? Skip : def is null ? Unknown : BrushOf(def.Color), Grid, rect);
                if (symbol) DrawSymbol(g, def!.Shape, BrushOf(def.Color), rect);
                else if (!good && Math.Min(cw, ch) >= 12)
                    Text(g, s.LaserMask ? "×" : def is null ? "?" : code.TrimStart('0'), Math.Min(s.LaserMask ? 20 : 13, cw * .52), Brushes.White, rect.Center, true);
                if (good && s.ShowNumbers && cw >= 20 && ch >= 12)
                    Text(g, unit.ToString(), Math.Min(11, cw * .4), Muted, rect.Center);
                if (s.Changed?.Contains(unit) == true) g.DrawRectangle(null, ChangedPen, rect.Deflate(1.5));
            }

        // 最后绘制，避免被相邻单元盖住。
        if (s.Highlight is { } h && s.Units.Contains(h))
        {
            var c = s.Units.ToView(h, s.View.Orientation);
            g.DrawRectangle(null, HighlightPen, new Rect(area.X + c.Col * cw, area.Y + c.Row * ch, cw, ch).Inflate(1));
        }

        if (_from is { } a) g.DrawRectangle(SelectFill, SelectPen, new Rect(a, _to).Normalize());
    }

    private static void DrawFrame(DrawingContext g, MapScene s, Rect f)
    {
        g.DrawRectangle(Metal, Edge, f);
        g.FillRectangle(Body, f.Deflate(new Thickness(Side - 4, Rail - 4)));
        var l = s.Recipe.Layout;
        var o = s.View.Orientation;

        // 梯形缺口：宽边在 LF 外缘。
        var right = o.Notch == NotchSide.Right;
        var edge = right ? f.Right : f.X;
        var dir = right ? -1 : 1;
        for (var i = 0; i < l.Notches; i++)
        {
            var y = f.Y + f.Height * (i + 1) / (l.Notches + 1);
            var geo = new StreamGeometry();
            using (var c = geo.Open())
            {
                c.BeginFigure(new(edge - dir, y - 17), true);
                c.LineTo(new(edge + dir * 13, y - 9));
                c.LineTo(new(edge + dir * 13, y + 9));
                c.LineTo(new(edge - dir, y + 17));
                c.EndFigure(true);
            }
            g.DrawGeometry(Brushes.White, Edge, geo);
        }

        // 多孔边：圆孔 + 方孔；少孔边只有圆孔。左右翻转时孔位随之翻转。
        double X(double t) => f.X + f.Width * (right ? 1 - t : t);
        var porousY = o.Porous == PorousSide.Top ? f.Y + 13 : f.Bottom - 13;
        var plainY = o.Porous == PorousSide.Top ? f.Bottom - 13 : f.Y + 13;
        for (var i = 0; i < l.RoundHoles; i++)
        {
            var x = X((i + .5) / l.RoundHoles);
            g.DrawEllipse(Brushes.White, Edge, new Point(x, porousY), 6, 6);
            g.DrawEllipse(Brushes.White, Edge, new Point(x, plainY), 6, 6);
        }
        for (var i = 0; i < l.SquareHoles; i++)
            g.DrawRectangle(Brushes.White, Edge, new Rect(X(Math.Round((i + 1.0) * l.RoundHoles / (l.SquareHoles + 1)) / Math.Max(1, l.RoundHoles)) - 6, porousY - 6, 12, 12));
    }

    /// <summary>在区域中央绘制代码形状，画面与图例共用。</summary>
    public static void DrawSymbol(DrawingContext g, MarkShape shape, IBrush brush, Rect area)
    {
        var size = Math.Min(area.Width, area.Height);
        var r = size * .34;
        var c = area.Center;
        var pen = new Pen(brush, Math.Max(1.5, size * .13), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        switch (shape)
        {
            case MarkShape.Cross:
                g.DrawLine(pen, new(c.X - r, c.Y - r), new(c.X + r, c.Y + r));
                g.DrawLine(pen, new(c.X + r, c.Y - r), new(c.X - r, c.Y + r));
                break;
            case MarkShape.Circle: g.DrawEllipse(null, pen, c, r, r); break;
            case MarkShape.Square: g.DrawRectangle(null, pen, new Rect(c.X - r, c.Y - r, r * 2, r * 2)); break;
            case MarkShape.Triangle:
                var geo = new StreamGeometry();
                using (var t = geo.Open())
                {
                    t.BeginFigure(new(c.X, c.Y - r), true);
                    t.LineTo(new(c.X + r * 1.1, c.Y + r * .9));
                    t.LineTo(new(c.X - r * 1.1, c.Y + r * .9));
                    t.EndFigure(true);
                }
                g.DrawGeometry(brush, null, geo);
                break;
            default: g.FillRectangle(brush, new Rect(c.X - size * .4, c.Y - size * .4, size * .8, size * .8)); break;
        }
    }

    private static int LabelStep(double size, double need) => size >= need ? 1 : size * 5 >= need ? 5 : 10;

    private IBrush BrushOf(string color)
    {
        if (!_brushes.TryGetValue(color, out var b))
            _brushes[color] = b = Color.TryParse(color, out var c) ? new SolidColorBrush(c) : Unknown;
        return b;
    }

    private void Text(DrawingContext g, string s, double size, IBrush brush, Point center, bool bold = false)
    {
        var t = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(Avalonia.Controls.Documents.TextElement.GetFontFamily(this), weight: bold ? FontWeight.Bold : FontWeight.Normal), size, brush);
        g.DrawText(t, new(center.X - t.Width / 2, center.Y - t.Height / 2));
    }

    /// <summary>单元中心在控件中的位置。</summary>
    public Point CenterOf(int unit)
    {
        var s = Scene!;
        var (_, area, cw, ch) = Layout(s);
        var c = s.Units.ToView(unit, s.View.Orientation);
        return new(area.X + (c.Col + .5) * cw, area.Y + (c.Row + .5) * ch);
    }

    private int? Hit(Point p)
    {
        if (Scene is not { } s) return null;
        var (_, area, cw, ch) = Layout(s);
        var (c, r) = ((int)Math.Floor((p.X - area.X) / cw), (int)Math.Floor((p.Y - area.Y) / ch));
        return r >= 0 && c >= 0 && r < s.Units.Rows && c < s.Units.Cols ? s.Units.UnitAt(new(r, c), s.View.Orientation) : null;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (!Selectable || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _from = _to = e.GetPosition(this);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var p = e.GetPosition(this);
        UnitHovered?.Invoke(Hit(p));
        if (_from is null) return;
        _to = p;
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e) => UnitHovered?.Invoke(null);

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        _from = null;
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_from is not { } a || Scene is not { } s) return;
        var b = e.GetPosition(this);
        _from = null;
        e.Pointer.Capture(null);
        InvalidateVisual();
        // 小于 6 像素的移动按点击处理，避免手抖变成框选。
        if (Math.Abs(a.X - b.X) < 6 && Math.Abs(a.Y - b.Y) < 6)
        {
            if (Hit(b) is { } one)
            {
                UnitsSelected?.Invoke([one], true);
                PickCommand?.Execute(one);
            }
            return;
        }
        var box = new Rect(a, b).Normalize();
        var (_, area, cw, ch) = Layout(s);
        var list = new List<int>();
        for (var r = 0; r < s.Units.Rows; r++)
            for (var c = 0; c < s.Units.Cols; c++)
                if (box.Intersects(new Rect(area.X + c * cw, area.Y + r * ch, cw, ch).Deflate(1)))
                    list.Add(s.Units.UnitAt(new(r, c), s.View.Orientation));
        if (list.Count > 0) UnitsSelected?.Invoke(list, false);
    }
}
