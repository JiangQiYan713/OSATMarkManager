using Avalonia.Controls;
using OsatMark.App.ViewModels;

namespace OsatMark.App.Views;

public partial class RecipePage : UserControl
{
    public RecipePage()
    {
        InitializeComponent();
        Map.UnitsSelected += (units, single) => { if (single) (DataContext as RecipePageViewModel)?.PickUnit(units[0]); };
    }
}
