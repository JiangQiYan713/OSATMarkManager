using Avalonia.Data.Converters;
using Avalonia.Media;

namespace OsatMark.App.Views;

public static class ColorText
{
    public static readonly IValueConverter Brush = new FuncValueConverter<string?, IBrush?>(s => Color.TryParse(s, out var c) ? new SolidColorBrush(c) : null);
}
