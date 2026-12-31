using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OsatMark.App.Controls;
using OsatMark.Core.Model;
using OsatMark.Core.Services;
using OsatMark.Core.Storage;

namespace OsatMark.App.ViewModels;

public sealed record FrameItem(string SplNo, int Defects, bool Confirmed, int Executed, bool Dirty)
{
    public string Detail => $"不良 {Defects}" + (Executed > 0 ? $" · 已打标 {Executed} 次" : "");
    public string State => Dirty ? "未保存" : Confirmed ? "已确认" : "待确认";
}

public partial class CodeItem(UnitCode code) : ObservableObject
{
    public UnitCode Code { get; } = code;
    public string Text => $"{Code.Code}  {Code.Name}";
    [ObservableProperty] private bool _active;
}

public partial class MapPageViewModel : PageViewModel
{
    private sealed record Change((string Spl, int Unit) Key, UnitEdit? Before, UnitEdit? After);

    private readonly Dictionary<(string Spl, int Unit), UnitEdit> _edits = [];
    private readonly Stack<List<Change>> _undo = [], _redo = [];
    private readonly DispatcherTimer _timer;
    private Recipe? _recipe;

    public override string Title => "不良录入";
    public ObservableCollection<FrameItem> Frames { get; } = [];
    public ObservableCollection<LotSummary> Recent { get; } = [];
    public ObservableCollection<CodeItem> Codes { get; } = [];
    public ObservableCollection<Recipe> Recipes { get; } = [];
    public ObservableCollection<Choice<string>> Views { get; } = [];

    [ObservableProperty] private string _query = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasLot), nameof(LotText))] private LotMap? _lot;
    [ObservableProperty] private FrameItem? _selectedFrame;
    [ObservableProperty] private MapScene? _scene;
    [ObservableProperty] private Choice<string>? _view;
    [ObservableProperty] private bool _erase;
    [ObservableProperty] private double _zoom = 1;
    [ObservableProperty] private string _hover = "";
    [ObservableProperty] private string _stats = "";
    [ObservableProperty] private bool _confirmed;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SaveText), nameof(HasEdits))] private int _editCount;
    public bool HasLot => Lot != null;
    public bool HasEdits => EditCount > 0;
    public string SaveText => HasEdits ? $"保存 {EditCount} 处修改" : "已保存";
    public string LotText => Lot is null ? "" : $"{Lot.Package} · {Lot.Pins} pin · 配方 {Lot.RecipeId} V{Lot.RecipeVersion}";
    public string ConfirmText => $"{Session.Process} 工程确认完成";

    // 新建批次
    [ObservableProperty] private bool _creating;
    [ObservableProperty] private bool _addingFrames;
    [ObservableProperty] private string _newLot = "";
    [ObservableProperty] private string _newKey = "";
    [ObservableProperty] private Recipe? _newRecipe;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(NewCountText))] private string _newSpls = "";
    [ObservableProperty] private string _prefix = "";
    [ObservableProperty] private string _from = "1";
    [ObservableProperty] private string _count = "10";
    public string NewCountText => $"共 {ParseSpls().Count} 条 LF";
    public bool FormOpen => Creating || AddingFrames;
    partial void OnCreatingChanged(bool value) => OnPropertyChanged(nameof(FormOpen));
    partial void OnAddingFramesChanged(bool value) => OnPropertyChanged(nameof(FormOpen));

    public MapPageViewModel(AppServices app, Session session) : base(app, session)
    {
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(4), DispatcherPriority.Background, async (_, _) => await PollAsync());
    }

    public override async Task ActivateAsync()
    {
        _timer.Start();
        if (Lot is null) await Guard(LoadRecent);
    }

    public override void Close() => _timer.Stop();

    public override async Task<bool> CanLeaveAsync() =>
        !HasEdits || await App.Dialog.ConfirmAsync("还有未保存的修改", $"有 {EditCount} 处修改尚未保存。切换到其他页面不会丢失，但切换身份或关闭程序会丢失。", "仍然离开", "留在本页");

    private async Task LoadRecent()
    {
        var list = await App.Store.ListAsync();
        Recent.Clear();
        foreach (var l in list.Take(30)) Recent.Add(l);
    }

    public override void OnScan(string text)
    {
        if (!FormOpen) { Query = text; OpenCommand.Execute(null); return; }
        // 新建时按空缺顺序填入：Lot No -> Key No -> 逐条 SPL No。
        var t = JsonFile.Normalize(text);
        if (Creating && NewLot == "") NewLot = t;
        else if (Creating && NewKey == "") NewKey = t;
        else NewSpls = (NewSpls.TrimEnd() + "\n" + LfBarcode.Parse(t, App.Config.BarcodeSeparator).SplNo).Trim();
    }

    [RelayCommand]
    private Task Open() => Guard(async () =>
    {
        var text = Query.Trim();
        if (text == "") return;
        if (!await DiscardOk()) return;
        var code = LfBarcode.Parse(text, App.Config.BarcodeSeparator);
        var lot = await App.Store.LoadAsync(text);
        if (lot is null && await App.Store.FindLotByKeyAsync(text) is { } byKey) lot = await App.Store.LoadAsync(byKey);
        if (lot is null && await PickLot(await App.Resolver.ResolveAsync(code.SplNo, code.RecipeId)) is { } bySpl) lot = await App.Store.LoadAsync(bySpl);
        if (lot is null)
        {
            if (await App.Dialog.ConfirmAsync("没有找到数据", $"没有与 {text} 匹配的批次、Key No 或 SPL No。", "以此为 Lot No 新建"))
            {
                await BeginCreate();
                NewLot = JsonFile.Normalize(text);
            }
            return;
        }
        await Show(lot, code.SplNo);
        Query = "";
    });

    private async Task<string?> PickLot(List<string> lots)
    {
        if (lots.Count <= 1) return lots.FirstOrDefault();
        if (lots.Count > 6) throw new UserFacingException($"有 {lots.Count} 个批次包含相同 SPL No，请改用 Lot No 打开");
        var i = await App.Dialog.AskAsync("请选择批次", "多个批次包含相同的 SPL No。", [.. lots, "取消"]);
        return i < lots.Count ? lots[i] : null;
    }

    private async Task<bool> DiscardOk()
    {
        if (HasEdits && !await App.Dialog.ConfirmAsync("放弃未保存的修改？", $"当前批次有 {EditCount} 处修改尚未保存。", "放弃修改", "返回保存")) return false;
        ClearEdits();
        return true;
    }

    private void ClearEdits()
    {
        _edits.Clear();
        _undo.Clear();
        _redo.Clear();
        EditCount = 0;
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand] private Task OpenRecent(LotSummary l) { Query = l.LotNo; return Open(); }

    [RelayCommand]
    private Task CloseLot() => Guard(async () =>
    {
        if (!await DiscardOk()) return;
        Lot = null;
        Scene = null;
        Notice = "";
        await LoadRecent();
    });

    private async Task Show(LotMap lot, string? spl = null)
    {
        _recipe = await App.Store.LoadAsync(lot.RecipeId, lot.RecipeVersion) ?? throw new UserFacingException($"找不到配方 {lot.RecipeId} V{lot.RecipeVersion}");
        Lot = lot;
        Notice = "";
        Zoom = 1;
        Codes.Clear();
        foreach (var c in _recipe.Codes.Where(c => !c.IsGood && (Session.CanEditAnyProcess || c.Process == "" || c.Process == Session.Process))) Codes.Add(new(c));
        PickCode(Codes.FirstOrDefault(c => c.Code.Process == Session.Process) ?? Codes.FirstOrDefault());
        Views.Clear();
        foreach (var p in _recipe.Processes) Views.Add(new(p.Key, p.Name + " 视图"));
        View = Views.First(v => v.Value == Session.Process);
        SelectedFrame = null;
        RefreshFrames(lot.FindFrame(spl ?? "")?.SplNo ?? lot.Frames[0].SplNo);
    }

    private bool _refreshing;
    private void RefreshFrames(string? select = null)
    {
        if (Lot is null) return;
        select ??= SelectedFrame?.SplNo;
        var items = Lot.Frames.Select(f => new FrameItem(f.SplNo, EffectiveCodes(f).Count, f.Confirmed.Any(c => c.Process == Session.Process),
            f.ExecutedCount, _edits.Keys.Any(k => k.Spl == f.SplNo))).ToList();
        _refreshing = true;
        for (var i = 0; i < items.Count; i++)
            if (i >= Frames.Count) Frames.Add(items[i]);
            else if (Frames[i] != items[i]) Frames[i] = items[i];
        while (Frames.Count > items.Count) Frames.RemoveAt(Frames.Count - 1);
        SelectedFrame = Frames.FirstOrDefault(f => f.SplNo == select) ?? Frames.FirstOrDefault();
        _refreshing = false;
        RefreshScene();
    }

    partial void OnSelectedFrameChanged(FrameItem? value) { if (!_refreshing && value != null) RefreshScene(); }
    partial void OnViewChanged(Choice<string>? value) => RefreshScene();

    private Dictionary<int, string> EffectiveCodes(Frame f)
    {
        var d = f.Defects.ToDictionary(x => x.Unit, x => x.Code);
        foreach (var e in _edits.Values.Where(e => e.SplNo == f.SplNo))
            if (e.To == Recipe.GoodCode) d.Remove(e.Unit); else d[e.Unit] = e.To;
        return d;
    }

    private void RefreshScene()
    {
        if (Lot is null || _recipe is null || View is null || SelectedFrame is null) return;
        var f = Lot.GetFrame(SelectedFrame.SplNo);
        var codes = EffectiveCodes(f);
        Scene = new MapScene(_recipe, View.Value, codes, _edits.Keys.Where(k => k.Spl == f.SplNo).Select(k => k.Unit).ToHashSet());
        Confirmed = f.Confirmed.Any(c => c.Process == Session.Process);
        var total = _recipe.Layout.UnitCount;
        Stats = $"共 {total}　良品 {total - codes.Count}　不良 {codes.Count}" + (codes.Count == 0 ? "" : "　（" +
            string.Join("，", codes.Values.GroupBy(c => c).OrderBy(g => g.Key).Select(g => $"{g.Key} × {g.Count()}")) + "）");
        if (f.ChangedAfterExecution) Notice = "此 LF 打标后数据又被修改，如需重打请通知 Mark 工程。";
    }

    [RelayCommand]
    private void PickCode(CodeItem? item)
    {
        foreach (var c in Codes) c.Active = c == item;
        Erase = item is null;
    }

    [RelayCommand] private void PickErase() => PickCode(null);
    [RelayCommand] private void ZoomIn() => Zoom = Math.Min(4, Zoom + .5);
    [RelayCommand] private void ZoomOut() => Zoom = Math.Max(1, Zoom - .5);

    /// <summary>点击：已是当前代码则取消，否则标记。框选：统一标记或取消。</summary>
    public void Apply(IReadOnlyList<int> units, bool single)
    {
        if (Lot is null || _recipe is null || SelectedFrame is null || Busy) return;
        var frame = Lot.GetFrame(SelectedFrame.SplNo);
        var now = EffectiveCodes(frame);
        var target = Codes.FirstOrDefault(c => c.Active)?.Code.Code ?? Recipe.GoodCode;
        var step = new List<Change>();
        var denied = 0;
        var kept = 0;
        string? why = null;
        foreach (var u in units)
        {
            var cur = now.GetValueOrDefault(u, Recipe.GoodCode);
            var to = single && cur == target ? Recipe.GoodCode : target;
            if (cur == to) continue;
            // 框选经过已有不良时保留最先的判定；要改代码请单独点击。
            if (!single && to != Recipe.GoodCode && cur != Recipe.GoodCode) { kept++; continue; }
            if (MapService.DenyReason(_recipe, cur, to, Session) is { } deny) { denied++; why = deny; continue; }
            var key = (frame.SplNo, u);
            var before = _edits.GetValueOrDefault(key);
            var from = before?.From ?? frame.CodeOf(u);
            var after = from == to ? null : new UnitEdit(frame.SplNo, u, from, to);
            step.Add(new(key, before, after));
        }
        Notice = denied > 0 ? (single ? why! : $"{denied} 个单元未修改：{why}") : kept > 0 ? $"{kept} 个已有不良的单元保持原代码" : "";
        if (step.Count == 0) return;
        Play(step, false);
        _undo.Push(step);
        _redo.Clear();
        AfterEdit();
    }

    private void Play(List<Change> step, bool back)
    {
        foreach (var c in step)
            if ((back ? c.Before : c.After) is { } e) _edits[c.Key] = e; else _edits.Remove(c.Key);
    }

    private void AfterEdit()
    {
        EditCount = _edits.Count;
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        RefreshFrames();
    }

    private bool CanUndo => _undo.Count > 0;
    private bool CanRedo => _redo.Count > 0;
    [RelayCommand(CanExecute = nameof(CanUndo))] private void Undo() { var s = _undo.Pop(); Play(s, true); _redo.Push(s); AfterEdit(); }
    [RelayCommand(CanExecute = nameof(CanRedo))] private void Redo() { var s = _redo.Pop(); Play(s, false); _undo.Push(s); AfterEdit(); }

    public void SetHover(int? unit)
    {
        if (unit is not { } u || Scene is not { } s) { Hover = ""; return; }
        var (x, y) = s.Units.AxisLabel(s.Units.ToView(u, s.View.Orientation), s.View.AxisOrigin);
        var code = s.Codes.GetValueOrDefault(u, Recipe.GoodCode);
        Hover = $"编号 {u}　X{x} Y{y}　{code} {s.Recipe.FindCode(code)?.Name ?? "未知"}";
    }

    [RelayCommand]
    private Task Save() => Guard(async () =>
    {
        if (!HasEdits) return;
        var marks = _edits.Values.Count(e => e.To != Recipe.GoodCode);
        var text = string.Join("\n", _edits.Values.GroupBy(e => e.SplNo).Take(12).Select(g => $"{g.Key}：标记 {g.Count(e => e.To != Recipe.GoodCode)}，取消 {g.Count(e => e.To == Recipe.GoodCode)}"));
        if (!await App.Dialog.ConfirmAsync("确认保存", $"标记 {marks} 个，取消 {EditCount - marks} 个。\n\n{text}", "保存", "返回修改")) return;
        await SaveCore([]);
    });

    private async Task<bool> SaveCore(List<ConfirmEdit> confirms)
    {
        while (true)
        {
            var r = await App.Maps.SaveAsync(Lot!.LotNo, _edits.Values.ToList(), confirms, Session);
            Lot = r.Lot;
            if (r.Saved)
            {
                ClearEdits();
                RefreshFrames();
                Notice = $"已保存　{DateTime.Now:HH:mm:ss}";
                return true;
            }
            var lines = string.Join("\n", r.Conflicts.Take(10).Select(c => $"{c.SplNo}　编号 {c.Unit}：我的 {c.Mine}，他人 {c.Theirs}"));
            var pick = await App.Dialog.AskAsync("与他人的修改冲突", $"{r.Conflicts.Count} 个单元刚被其他电脑改成了不同结果，本次还没有保存。\n\n{lines}", "采用他人的结果", "采用我的结果", "暂不保存");
            if (pick == 2) { RefreshFrames(); return false; }
            foreach (var c in r.Conflicts)
            {
                // 以对方的新值为起点再保存；若期间又被修改，会再次提示。
                var mineAllowed = pick == 1 && MapService.DenyReason(_recipe!, c.Theirs, c.Mine, Session) is null;
                if (mineAllowed) _edits[(c.SplNo, c.Unit)] = new(c.SplNo, c.Unit, c.Theirs, c.Mine);
                else _edits.Remove((c.SplNo, c.Unit));
                if (pick == 1 && !mineAllowed) await App.Dialog.ShowAsync("保留他人的结果", $"{c.SplNo} 编号 {c.Unit} 由其他工程标记，需要 ENG 权限才能覆盖。");
            }
            _undo.Clear();
            _redo.Clear();
            AfterEdit();
        }
    }

    [RelayCommand]
    private Task ToggleConfirm() => Guard(async () =>
    {
        if (Lot is null || SelectedFrame is null) return;
        var spl = SelectedFrame.SplNo;
        var target = !Lot.GetFrame(spl).Confirmed.Any(c => c.Process == Session.Process);
        if (target && _recipe!.View(Session.Process) is not null && HasEdits
            && !await App.Dialog.ConfirmAsync("先保存再确认", $"将同时保存当前 {EditCount} 处修改。", "保存并确认")) return;
        await SaveCore([new(spl, target)]);
    });

    [RelayCommand]
    private Task ConfirmAll() => Guard(async () =>
    {
        if (Lot is null) return;
        var open = Lot.Frames.Where(f => f.Confirmed.All(c => c.Process != Session.Process)).ToList();
        if (open.Count == 0) { Notice = "本批次已全部确认"; return; }
        if (!await App.Dialog.ConfirmAsync("确认整个批次", $"将 {open.Count} 条 LF 标记为 {Session.Process} 工程已完成" + (HasEdits ? $"，并保存 {EditCount} 处修改。" : "。"), "全部确认")) return;
        await SaveCore(open.Select(f => new ConfirmEdit(f.SplNo, true)).ToList());
    });

    private bool _polling;
    private async Task PollAsync()
    {
        if (_polling || Busy || Lot is not { } lot || App.Dialog.IsOpen) return;
        _polling = true;
        try
        {
            var latest = await App.Store.LoadAsync(lot.LotNo);
            if (Busy || Lot != lot || latest is null || latest.Revision == lot.Revision) return;
            Lot = latest; // 本地修改保留；保存时按单元合并
            RefreshFrames();
            Notice = "已更新为其他电脑保存的最新数据";
        }
        catch (UserFacingException e) { Notice = e.Message; }
        finally { _polling = false; }
    }

    [RelayCommand] private Task NewLotForm() => Guard(async () => { if (await DiscardOk()) { RefreshFrames(); await BeginCreate(); } });

    private async Task BeginCreate()
    {
        var list = await App.Store.ListLatestAsync();
        if (list.Count == 0) throw new UserFacingException("还没有品种配方，请先由 Admin 创建");
        Recipes.Clear();
        foreach (var r in list) Recipes.Add(r);
        NewRecipe = Recipes.Count == 1 ? Recipes[0] : null;
        (NewLot, NewKey, NewSpls, Prefix, From, Count) = ("", "", "", "", "1", "10");
        AddingFrames = false;
        Creating = true;
    }

    [RelayCommand] private void AddFramesForm() { NewSpls = ""; Creating = false; AddingFrames = true; }
    [RelayCommand] private void CancelForm() { Creating = false; AddingFrames = false; }

    private List<string> ParseSpls() => NewSpls.Split(['\n', '\r', ',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    [RelayCommand]
    private Task Generate() => Guard(() =>
    {
        if (!int.TryParse(From, out var from) || from < 0 || !int.TryParse(Count, out var n) || n is < 1 or > 500)
            throw new UserFacingException("起始号必须是数字，数量必须在 1～500 之间");
        var width = Math.Max(Math.Max(From.Trim().Length, (from + n - 1).ToString().Length), 2);
        NewSpls = string.Join("\n", ParseSpls().Concat(Enumerable.Range(from, n).Select(i => Prefix.Trim() + i.ToString("D" + width))).Distinct());
        return Task.CompletedTask;
    });

    [RelayCommand]
    private Task Submit() => Guard(async () =>
    {
        var spls = ParseSpls();
        foreach (var s in spls) LfBarcode.Format(s, "", App.Config.BarcodeSeparator); // 提前拒绝无法印成条码的编号
        if (AddingFrames)
        {
            Lot = await App.Maps.AddFramesAsync(Lot!.LotNo, spls, Session);
            CancelForm();
            RefreshFrames();
            return;
        }
        if (NewRecipe is null) throw new UserFacingException("请选择品种");
        var lot = await App.Maps.CreateAsync(NewLot, NewKey, NewRecipe, spls, Session);
        CancelForm();
        ClearEdits();
        await Show(lot);
        Notice = "批次已创建";
    });

    [RelayCommand]
    private Task PrintLabels() => Guard(async () =>
    {
        if (Lot is null) return;
        var dir = Path.Combine(App.Home, "labels");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, JsonFile.SafeName(Lot.LotNo).Replace('%', '~') + ".html");
        await File.WriteAllTextAsync(file, LabelSheet.Html(Lot, App.Config.BarcodeSeparator));
        Shell.Open(file);
        Notice = "条码页已在浏览器中打开";
    });
}

internal static class Shell
{
    public static void Open(string target)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception e) { throw new UserFacingException($"无法打开：{target}", e); }
    }
}
