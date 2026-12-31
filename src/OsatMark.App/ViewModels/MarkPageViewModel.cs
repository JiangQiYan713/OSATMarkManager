using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OsatMark.App.Controls;
using OsatMark.Core.Laser;
using OsatMark.Core.Model;
using OsatMark.Core.Services;

namespace OsatMark.App.ViewModels;

public partial class MarkPageViewModel(AppServices app, Session session) : PageViewModel(app, session)
{
    private static readonly string[] Reasons = ["卡料", "设备报警", "打标不良重打", "其他"];
    private LfBarcode? _barcode;
    private MarkPreview? _preview;
    private CancellationTokenSource? _watch;

    public override string Title => "打标执行";
    public ObservableCollection<CommandCheck> Checks { get; } = [];
    [ObservableProperty] private string _query = "";
    [ObservableProperty] private MapScene? _scene;
    [ObservableProperty] private string _splText = "—";
    [ObservableProperty] private string _lotText = "—";
    [ObservableProperty] private string _recipeText = "—";
    [ObservableProperty] private string _jobText = "—";
    [ObservableProperty] private string _skipText = "—";
    [ObservableProperty] private string _countText = "—";
    [ObservableProperty] private string _command = "";
    [ObservableProperty] private string _response = "";
    [ObservableProperty] private string _blockers = "";
    [ObservableProperty] private string _warnings = "";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SendCommand))] private bool _ready;
    [ObservableProperty] private bool _pending;
    [ObservableProperty] private string _pendingText = "";
    [ObservableProperty] private int _step = 1;
    [ObservableProperty] private bool _autoComplete;

    public override Task ActivateAsync() { RefreshPending(); return Task.CompletedTask; }
    public override void Close() => _watch?.Cancel();
    public override void OnScan(string text) { Query = text; LoadCommand.Execute(null); }

    private void RefreshPending()
    {
        var p = App.Marks.Pending;
        Pending = p != null;
        if (p != null)
        {
            Step = 4;
            PendingText = $"SPL {p.SplNo}　批次 {p.LotNo}　程序 {p.JobNo:0000}　{p.At:MM-dd HH:mm:ss}" + (p.Acknowledged ? "" : "\n没有收到 laser 的确认，请到设备上核对实际状态。");
        }
        else if (Step == 4) Step = 1;
    }

    private void Reset()
    {
        _preview = null;
        Ready = false;
        Scene = null;
        Checks.Clear();
        SplText = LotText = RecipeText = JobText = SkipText = CountText = "—";
        Command = Blockers = Warnings = Response = Notice = "";
        if (!Pending) Step = 1;
    }

    /// <summary>扫描 LF 条码后，依次查批次、读 laser 程序、生成预览。</summary>
    [RelayCommand]
    private Task Load() => Guard(async () =>
    {
        if (Query.Trim() == "") return;
        if (Pending) throw new UserFacingException("请先完成当前 LF，并把 laser 恢复为全部 1");
        Reset();
        _barcode = LfBarcode.Parse(Query, App.Config.BarcodeSeparator);
        Query = "";
        SplText = _barcode.SplNo;
        var lots = await App.Resolver.ResolveAsync(_barcode.SplNo, _barcode.RecipeId);
        if (lots.Count == 0) throw new UserFacingException($"没有找到 SPL No {_barcode.SplNo} 的 Map 数据，禁止打标。\n请确认前工程已经创建批次。");
        if (lots.Count > 6) throw new UserFacingException($"有 {lots.Count} 个批次包含 {_barcode.SplNo}，无法确定，请联系工程师");
        var i = lots.Count == 1 ? 0 : await App.Dialog.AskAsync("请核对批次", $"多个批次都包含 {_barcode.SplNo}，请按实物选择。", [.. lots, "取消"]);
        if (i >= lots.Count) { Reset(); return; }
        LotText = lots[i];
        Step = 2;
        await Preview(lots[i]);
    });

    [RelayCommand]
    private Task Reread() => Guard(async () => { if (LotText != "—" && !Pending) await Preview(LotText); });

    private async Task Preview(string lot)
    {
        _preview = null;
        Ready = false;
        JobText = "读取中";
        int job;
        try { job = await App.Marks.ReadJobAsync(); }
        catch { JobText = "读取失败"; throw; }
        var p = _preview = await App.Marks.PreviewAsync(lot, _barcode!.SplNo, _barcode.RecipeId, job, Session);
        JobText = job.ToString("0000");
        RecipeText = $"{p.Recipe.Id} V{p.Recipe.Version}";
        SkipText = $"{p.SkipCount} / {p.Recipe.Layout.UnitCount}";
        CountText = $"{p.Frame.ExecutedCount} 次";
        Command = p.Command;
        Blockers = string.Join("\n", p.Blockers);
        Warnings = string.Join("\n", p.Warnings);
        Checks.Clear();
        foreach (var c in p.Checks) Checks.Add(c);
        // 重复的单元会出现在 Blockers 中，这里只需保证画面不出错。
        Scene = new(p.Recipe, ProcessKeys.Mark, p.Frame.Defects.GroupBy(d => d.Unit).ToDictionary(g => g.Key, g => g.First().Code), LaserMask: true);
        Ready = p.CanSend;
        Step = 3;
    }

    [RelayCommand(CanExecute = nameof(Ready))]
    private Task Send() => Guard(async () =>
    {
        if (_preview is not { CanSend: true } p) return;
        var reason = "";
        if (p.IsRepeat)
        {
            var i = await App.Dialog.AskAsync("重复执行警告", $"{p.Frame.SplNo} 已经执行过 {p.Frame.ExecutedCount} 次。\n请核对实物，并选择再次执行的原因。", ["取消", .. Reasons]);
            if (i == 0) return;
            reason = Reasons[i - 1];
        }
        if (p.Warnings.Count > (p.IsRepeat ? 1 : 0) &&
            !await App.Dialog.ConfirmAsync("请确认以下情况", string.Join("\n", p.Warnings), "已知晓，继续发送", "返回")) return;

        var r = await App.Marks.SendAsync(p, _barcode!.RecipeId, reason, Session);
        Response = r.Response;
        Ready = false;
        RefreshPending();
        if (r.Outcome == ExecutionOutcome.Ok)
        {
            Warnings = "";
            CountText = $"{p.Frame.ExecutedCount + 1} 次";
            StartWatch();
        }
        else
            await App.Dialog.ShowAsync(MarkService.OutcomeName(r.Outcome), r.Outcome switch
            {
                ExecutionOutcome.Unknown => "命令已发出，但没有收到 laser 的应答，设置可能已经生效。\n请不要直接打标，先核对设备，再执行恢复。",
                ExecutionOutcome.Rejected => $"返回：{r.Response}\n{LaserCommand.Explain(r.Response)}",
                _ => r.Response,
            });
        if (r.RecordError != null) await App.Dialog.ShowAsync("履历写入失败", r.RecordError + "\n恢复 laser 时会再次尝试写入。");
    });

    private async void StartWatch()
    {
        var c = App.Config.Laser.Completion;
        var w = new CompletionWatcher(App.Laser, c.Query, c.BusyPattern, c.DonePattern, c.IntervalMs);
        if (!w.Enabled) return;
        _watch = new();
        var token = _watch.Token;
        AutoComplete = true;
        try
        {
            await w.WaitAsync(token);
            while (Busy) await Task.Delay(100, token);
            token.ThrowIfCancellationRequested();
            await Guard(() => Restore(true));
        }
        catch (OperationCanceledException) { }
        catch (ArgumentException) { await App.Dialog.ShowAsync("完工信号设置有误", "正则表达式无效，请由 Mark ENG 检查。本次请手动确认完成。"); }
        finally { AutoComplete = false; }
    }

    [RelayCommand]
    private Task Complete() => Guard(async () =>
    {
        if (!await App.Dialog.ConfirmAsync("确认打标已完成？", "请确认 laser 已停止扫描。\n确认后会把该程序的所有单元恢复为 1。", "已完成，恢复为 1", "还没有")) return;
        await Restore(true);
    });

    [RelayCommand]
    private Task Abort() => Guard(async () =>
    {
        if (!await App.Dialog.ConfirmAsync("中止本次打标？", "用于没有打标或中途停止的情况。\n请确认 laser 已停止扫描，之后所有单元恢复为 1。", "中止并恢复为 1", "返回")) return;
        await Restore(false);
    });

    private async Task Restore(bool completed)
    {
        _watch?.Cancel();
        var spl = App.Marks.Pending?.SplNo;
        var r = await App.Marks.RestoreAsync(completed, Session);
        if (r.Outcome != ExecutionOutcome.Ok)
        {
            Response = r.Response;
            RefreshPending();
            throw new UserFacingException($"laser 没有确认恢复：{r.Response}\n跳过设置可能仍然存在，请排除故障后重试。");
        }
        Pending = false;
        Reset();
        Response = r.Response;
        Notice = $"{spl} {(completed ? "打标完成" : "已中止")}，laser 已恢复为全部 1";
        if (r.RecordError != null) await App.Dialog.ShowAsync("laser 已恢复，但履历未写入", r.RecordError);
    }
}
