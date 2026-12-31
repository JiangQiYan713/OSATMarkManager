using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace OsatMark.App.Views;

/// <summary>内置英数软键盘。按键不抢焦点，因此始终输入到最后点选的输入框。</summary>
public sealed class SoftKeyboard : Border
{
    public TextBox? Target { get; set; }
    public event Action? CloseRequested;

    public SoftKeyboard()
    {
        Background = Brush.Parse("#D9E0E6");
        Padding = new Thickness(10, 8);
        var rows = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var row in new[] { "1234567890-", "QWERTYUIOP_", "ASDFGHJKL.+", "ZXCVBNM,/#\\" })
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            foreach (var ch in row) line.Children.Add(Key(ch.ToString(), 62, () => Insert(ch.ToString())));
            line.Children.Add(rows.Children.Count switch
            {
                0 => Key("退格", 110, Backspace),
                1 => Key("清空", 110, () => { if (Target is { } t) t.Text = ""; }),
                2 => Key("确定", 110, Enter),
                _ => Key("收起", 110, () => CloseRequested?.Invoke()),
            });
            line.Children.Add(rows.Children.Count switch
            {
                0 => Key("系统键盘", 110, SystemKeyboard),
                3 => Key("空格", 110, () => Insert(" ")),
                _ => new Border { Width = 110 },
            });
            rows.Children.Add(line);
        }
        Child = rows;
    }

    private static Button Key(string text, double width, Action action)
    {
        var b = new Button { Content = text, Width = width, Height = 48, Focusable = false, Padding = default, FontSize = text.Length == 1 ? 19 : 15 };
        b.Click += (_, _) => action();
        return b;
    }

    private void Insert(string s)
    {
        if (Target is not { IsEffectivelyEnabled: true, IsReadOnly: false } t) return;
        t.Focus();
        t.RaiseEvent(new TextInputEventArgs { RoutedEvent = TextInputEvent, Text = s, Source = t });
    }

    private void Backspace() => Press(Avalonia.Input.Key.Back);

    private void Enter()
    {
        if (Target is not { IsEffectivelyEnabled: true } t) return;
        // 输入框上的快捷键由系统键盘通道处理，合成的按键不会经过那里，因此直接触发。
        var e = new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Avalonia.Input.Key.Enter, Source = t };
        foreach (var b in t.KeyBindings) b.TryHandle(e);
        if (!e.Handled) Press(Avalonia.Input.Key.Enter);
    }

    private void Press(Key k)
    {
        if (Target is not { IsEffectivelyEnabled: true } t) return;
        t.Focus();
        t.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = k, Source = t });
    }

    // 需要输入中文名称时使用。
    private static void SystemKeyboard()
    {
        if (!OperatingSystem.IsWindows()) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("osk.exe") { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
