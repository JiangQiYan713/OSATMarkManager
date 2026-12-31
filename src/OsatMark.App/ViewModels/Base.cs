using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OsatMark.Core.Model;

namespace OsatMark.App.ViewModels;

public sealed record Choice<T>(T Value, string Name) { public override string ToString() => Name; }

public partial class DialogViewModel : ObservableObject
{
    private TaskCompletionSource<int>? _result;
    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _message = "";
    public ObservableCollection<DialogButton> Buttons { get; } = [];

    /// <summary>显示对话框并返回所选按钮序号。第一个按钮为主按钮；cancel 表示没有选择时的返回值。</summary>
    public async Task<int> AskAsync(string title, string message, params string[] buttons)
    {
        while (_result is { } current) await current.Task; // 同时只显示一个，后来的排队
        var mine = _result = new TaskCompletionSource<int>();
        Title = title;
        Message = message;
        Buttons.Clear();
        for (var i = 0; i < buttons.Length; i++) Buttons.Add(new(i, buttons[i], i == 0));
        IsOpen = true;
        return await mine.Task;
    }

    public Task ShowAsync(string title, string message) => AskAsync(title, message, "知道了");
    public async Task<bool> ConfirmAsync(string title, string message, string yes, string no = "取消") => await AskAsync(title, message, yes, no) == 0;

    [RelayCommand]
    private void Pick(int index)
    {
        var r = _result;
        _result = null;
        IsOpen = false;
        r?.TrySetResult(index);
    }
}

public sealed record DialogButton(int Index, string Text, bool Primary);

public abstract partial class PageViewModel(AppServices app, Session session) : ObservableObject
{
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private string _notice = "";
    protected AppServices App { get; } = app;
    protected Session Session { get; } = session;
    public abstract string Title { get; }
    public virtual void OnScan(string text) { }
    public virtual Task ActivateAsync() => Task.CompletedTask;
    /// <summary>离开页面或切换身份前调用，返回 false 表示留在本页。</summary>
    public virtual Task<bool> CanLeaveAsync() => Task.FromResult(true);
    public virtual void Close() { }

    /// <summary>统一的执行入口：防止重复点击，并把业务错误显示给操作者。</summary>
    protected async Task Guard(Func<Task> work)
    {
        if (Busy) return;
        Busy = true;
        string? error = null;
        try { await work(); }
        catch (UserFacingException e) { error = e.Message; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { error = "文件读写失败：" + e.Message; }
        finally { Busy = false; }
        if (error != null) await App.Dialog.ShowAsync("操作未完成", error);
    }
}
