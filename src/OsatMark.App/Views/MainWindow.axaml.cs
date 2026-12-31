using System.Text;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using OsatMark.App.ViewModels;

namespace OsatMark.App.Views;

public static class Converters
{
    public static readonly IMultiValueConverter Same = new FuncMultiValueConverter<object?, bool>(v => v.ToArray() is [{ } a, { } b] && Equals(a, b));
}

public partial class MainWindow : Window
{
    private readonly StringBuilder _scan = new();
    private DateTime _lastKey;
    private bool _closeConfirmed;

    public MainWindow()
    {
        InitializeComponent();
        AddHandler(TextInputEvent, OnScanText, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnScanKey, RoutingStrategies.Tunnel);
        AddHandler(GotFocusEvent, (_, e) =>
        {
            if (e.Source is not TextBox box) return;
            Keyboard.Target = box;
            if (e.NavigationMethod == NavigationMethod.Pointer && Shell is { } s) s.KeyboardOpen = true;
        });
        Keyboard.CloseRequested += () => { if (Shell is { } s) s.KeyboardOpen = false; };
        Closing += async (_, e) =>
        {
            if (_closeConfirmed || Shell is not { } s) return;
            e.Cancel = true;
            if (s.Dialog.IsOpen || !await s.CanCloseAsync()) return;
            _closeConfirmed = true;
            Close();
        };
    }

    private ShellViewModel? Shell => DataContext as ShellViewModel;

    // 键盘模式扫码枪：焦点不在输入框时也能接收，操作者无需先点输入框。
    private void OnScanText(object? sender, TextInputEventArgs e)
    {
        if (FocusManager?.GetFocusedElement() is TextBox || string.IsNullOrEmpty(e.Text)) return;
        if ((DateTime.UtcNow - _lastKey).TotalMilliseconds > 300) _scan.Clear();
        _lastKey = DateTime.UtcNow;
        _scan.Append(e.Text);
        e.Handled = true;
    }

    private void OnScanKey(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Return) || FocusManager?.GetFocusedElement() is TextBox) return;
        if (_scan.Length == 0 || (DateTime.UtcNow - _lastKey).TotalMilliseconds > 300) { _scan.Clear(); return; }
        e.Handled = true; // 扫码枪的回车不能误触发当前聚焦的按钮
        var text = _scan.ToString();
        _scan.Clear();
        Shell?.App.RaiseScan(text);
    }
}
