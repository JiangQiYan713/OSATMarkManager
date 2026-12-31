using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using OsatMark.Core.Model;

namespace OsatMark.App.Controls;

/// <summary>单元格代码的图例。</summary>
public sealed class CodeSymbol : Control
{
    public static readonly StyledProperty<string?> ColorProperty = AvaloniaProperty.Register<CodeSymbol, string?>(nameof(Color));
    public static readonly StyledProperty<MarkShape> ShapeProperty = AvaloniaProperty.Register<CodeSymbol, MarkShape>(nameof(Shape));
    static CodeSymbol() => AffectsRender<CodeSymbol>(ColorProperty, ShapeProperty);
    public string? Color { get => GetValue(ColorProperty); set => SetValue(ColorProperty, value); }
    public MarkShape Shape { get => GetValue(ShapeProperty); set => SetValue(ShapeProperty, value); }

    public override void Render(DrawingContext g)
    {
        if (Avalonia.Media.Color.TryParse(Color, out var c)) LeadframeView.DrawSymbol(g, Shape, new SolidColorBrush(c), new Rect(Bounds.Size));
    }
}
