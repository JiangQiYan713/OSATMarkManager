using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace OsatMark.App.Views;

public sealed class StartupErrorWindow : Window
{
    public StartupErrorWindow(string message)
    {
        Title = "OSAT Mark 管理程序无法启动";
        (Width, Height, WindowStartupLocation) = (640, 300, WindowStartupLocation.CenterScreen);
        var close = new Button { Content = "关闭" };
        close.Click += (_, _) => Close();
        Content = new StackPanel
        {
            Margin = new Thickness(28), Spacing = 18,
            Children = { new TextBlock { Text = "程序无法启动", FontSize = 22, FontWeight = FontWeight.Bold }, new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, close },
        };
    }
}
