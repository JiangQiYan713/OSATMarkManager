using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using OsatMark.App.ViewModels;
using OsatMark.App.Views;
using OsatMark.Core.Model;

namespace OsatMark.App;

public sealed class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        Fonts.Apply(this);
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            try
            {
                var services = new AppServices(AppServices.DefaultHome);
                desktop.MainWindow = new MainWindow { DataContext = new ShellViewModel(services) };
                desktop.Exit += (_, _) => services.Dispose();
                Dispatcher.UIThread.UnhandledException += (_, e) =>
                {
                    WriteCrash(e.Exception);
                    e.Handled = true;
                    _ = services.Dialog.ShowAsync("程序出现异常", $"{e.Exception.Message}\n详细信息已写入 logs/error.log。请核对刚才的操作是否生效。");
                };
            }
            catch (Exception e) when (e is UserFacingException or IOException or UnauthorizedAccessException)
            {
                desktop.MainWindow = new StartupErrorWindow(e.Message); // 配置错误时给出原因，而不是闪退
            }
        }
        base.OnFrameworkInitializationCompleted();
    }

    private static void WriteCrash(Exception e)
    {
        try
        {
            var dir = Path.Combine(AppServices.DefaultHome, "logs");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "error.log"), $"{DateTime.Now:O} {e}\n\n");
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
    }
}
