using Avalonia.Controls;
using OsatMark.App.ViewModels;

namespace OsatMark.App.Views;

public partial class MapPage : UserControl
{
    public MapPage()
    {
        InitializeComponent();
        Map.UnitsSelected += (units, single) => (DataContext as MapPageViewModel)?.Apply(units, single);
        Map.UnitHovered += u => (DataContext as MapPageViewModel)?.SetHover(u);
        Scroll.SizeChanged += (_, _) => Map.InvalidateMeasure();
    }
}
