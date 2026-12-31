using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OsatMark.App.Controls;
using OsatMark.Core.Laser;
using OsatMark.Core.Model;
using OsatMark.Core.Services;
using OsatMark.Core.Storage;

namespace OsatMark.App.ViewModels;

public sealed record HistoryRow(HistoryEntry E)
{
    public string Time => E.At.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    public string Who => $"{E.Role}{(E.By == "" ? "" : " · " + E.By)}";
    public string Units => string.Join("  ", E.Changes.Take(40).Select(c => $"{c.Unit}:{c.From}→{c.To}")) + (E.Changes.Count > 40 ? $"  …共 {E.Changes.Count} 个" : "");
    public bool HasUnits => E.Changes.Count > 0;
}

public partial class HistoryPageViewModel(AppServices app, Session session) : PageViewModel(app, session)
{
    private LotMap? _lot;
    public override string Title => "履历查询";
    public ObservableCollection<HistoryRow> Rows { get; } = [];
    public ObservableCollection<LotSummary> Recent { get; } = [];
    public ObservableCollection<string> Spls { get; } = [];
    [ObservableProperty] private string _query = "";
    [ObservableProperty] private string _header = "";
    [ObservableProperty] private string? _splFilter;
    [ObservableProperty] private bool _hasLot;

    public override Task ActivateAsync() => Guard(async () =>
    {
        var list = await App.Store.ListAsync();
        Recent.Clear();
        foreach (var l in list.Take(50)) Recent.Add(l);
        if (_lot != null) await LoadLot(_lot.LotNo);
    });

    public override void OnScan(string text) { Query = text; OpenCommand.Execute(null); }
    [RelayCommand] private Task OpenRecent(LotSummary l) => Guard(() => LoadLot(l.LotNo));

    [RelayCommand]
    private Task Open() => Guard(async () =>
    {
        var t = Query.Trim();
        if (t == "") return;
        var code = LfBarcode.Parse(t, App.Config.BarcodeSeparator);
        var no = await App.Store.LoadAsync(t) != null ? t : await App.Store.FindLotByKeyAsync(t);
        string? spl = null;
        if (no is null)
        {
            var found = await App.Resolver.ResolveAsync(code.SplNo, code.RecipeId);
            if (found.Count > 1) throw new UserFacingException($"{code.SplNo} 存在于多个批次：{string.Join("、", found)}");
            (no, spl) = (found.FirstOrDefault(), code.SplNo);
        }
        await LoadLot(no ?? throw new UserFacingException($"没有找到 {t}"));
        if (spl != null) SplFilter = Spls.FirstOrDefault(s => s == spl);
        Query = "";
    });

    private async Task LoadLot(string lotNo)
    {
        _lot = await App.Store.LoadAsync(lotNo) ?? throw new UserFacingException($"批次 {lotNo} 不存在");
        Header = $"{_lot.LotNo}　Key {_lot.KeyNo}　{_lot.RecipeId} V{_lot.RecipeVersion}　打标 {_lot.Frames.Count(f => f.ExecutedCount > 0)}/{_lot.Frames.Count}";
        HasLot = true;
        Spls.Clear();
        Spls.Add("全部 LF");
        foreach (var f in _lot.Frames) Spls.Add(f.SplNo);
        SplFilter = Spls[0];
        Fill();
    }

    partial void OnSplFilterChanged(string? value) => Fill();

    private void Fill()
    {
        Rows.Clear();
        if (_lot is null || SplFilter is null) return;
        var all = SplFilter == Spls[0];
        foreach (var h in _lot.History.AsEnumerable().Reverse().Where(h => all || h.SplNo == SplFilter)) Rows.Add(new(h));
    }

    [RelayCommand]
    private Task Export() => Guard(async () =>
    {
        if (_lot is null) return;
        var dir = Path.Combine(App.Home, "export");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"{JsonFile.SafeName(_lot.LotNo)}-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
        await File.WriteAllTextAsync(file, HistoryCsv.Build(_lot));
        await App.Dialog.ShowAsync("已导出", file);
    });
}

public partial class StoragePageViewModel : PageViewModel
{
    public override string Title => "数据设置";
    [ObservableProperty] private string _path;
    [ObservableProperty] private bool _serial;
    [ObservableProperty] private string _comPort;
    [ObservableProperty] private string _baud;
    [ObservableProperty] private string _resolved = "";

    public StoragePageViewModel(AppServices app, Session session) : base(app, session)
    {
        var c = app.Config;
        (_path, _serial, _comPort, _baud) = (c.Storage.Path, c.Scanner.Mode == "serial", c.Scanner.Port, c.Scanner.BaudRate.ToString());
        OnPathChanged(_path);
    }

    partial void OnPathChanged(string value)
    {
        try { Resolved = "实际位置：" + App.ResolvePath(value); }
        catch (ArgumentException) { Resolved = "路径无效"; }
    }

    private Task Probe()
    {
        var p = Path.Trim();
        if (p == "") throw new UserFacingException("数据目录不能为空");
        var full = App.ResolvePath(p);
        return Task.Run(() =>
        {
            if (AppServices.IsRelative(p)) Directory.CreateDirectory(full);
            FileStore.Probe(full);
        });
    }

    [RelayCommand] private Task Test() => Guard(async () => { Notice = "测试中"; try { await Probe(); Notice = "可以正常读写"; } catch { Notice = "测试未通过"; throw; } });

    [RelayCommand]
    private Task Save() => Guard(async () =>
    {
        await Probe();
        if (!int.TryParse(Baud, out var baud)) throw new UserFacingException("波特率必须是数字");
        var old = App.Config;
        if (App.ResolvePath(Path.Trim()) != App.DataPath && App.LaserState.Load() != null) throw new UserFacingException("laser 还有未恢复的跳过设置，请先恢复再更换数据目录");
        App.Save(new AppConfig
        {
            Storage = new() { Path = Path.Trim() }, Laser = old.Laser, BarcodeSeparator = old.BarcodeSeparator,
            Scanner = new() { Mode = Serial ? "serial" : "keyboard", Port = ComPort.Trim(), BaudRate = baud },
        });
        Notice = App.ScannerError ?? "已保存并生效";
        await App.Dialog.ShowAsync("设置已保存", $"数据目录：{App.DataPath}\n已有数据不会自动搬移。如需沿用，请复制原 data 目录的内容。");
    });
}

public partial class LaserPageViewModel : PageViewModel
{
    public override string Title => "Laser 设置";
    public ObservableCollection<string> Lines { get; } = [];
    [ObservableProperty] private string _host;
    [ObservableProperty] private string _port;
    [ObservableProperty] private string _timeout;
    [ObservableProperty] private string _query;
    [ObservableProperty] private string _busyPattern;
    [ObservableProperty] private string _donePattern;

    public LaserPageViewModel(AppServices app, Session session) : base(app, session)
    {
        var l = app.Config.Laser;
        (_host, _port, _timeout) = (l.Host, l.Port.ToString(), l.TimeoutMs.ToString());
        (_query, _busyPattern, _donePattern) = (l.Completion.Query, l.Completion.BusyPattern, l.Completion.DonePattern);
        app.Log.Changed += OnLog;
        Fill();
    }

    public override void Close() => App.Log.Changed -= OnLog;
    private void OnLog() => Dispatcher.UIThread.Post(Fill);
    private void Fill() { Lines.Clear(); foreach (var l in App.Log.Lines.Take(100)) Lines.Add(l); }

    private AppConfig Build()
    {
        if (!int.TryParse(Port, out var port) || !int.TryParse(Timeout, out var timeout)) throw new UserFacingException("端口和超时必须是数字");
        foreach (var p in new[] { BusyPattern, DonePattern })
            try { _ = new System.Text.RegularExpressions.Regex(p); }
            catch (ArgumentException e) { throw new UserFacingException($"正则表达式无效：{p}", e); }
        if (new[] { Query, BusyPattern, DonePattern }.Count(x => x.Trim() == "") is 1 or 2) throw new UserFacingException("完工信号的三项必须全部填写，或全部留空");
        var c = App.Config;
        var n = new AppConfig
        {
            Storage = c.Storage, Scanner = c.Scanner, BarcodeSeparator = c.BarcodeSeparator,
            Laser = new()
            {
                Host = Host.Trim(), Port = port, TimeoutMs = timeout, JobKeyword = c.Laser.JobKeyword,
                Completion = new() { Query = Query.Trim(), BusyPattern = BusyPattern.Trim(), DonePattern = DonePattern.Trim(), IntervalMs = c.Laser.Completion.IntervalMs },
            },
        };
        n.Validate();
        return n;
    }

    /// <summary>只读取程序编号，不会改变 laser。</summary>
    [RelayCommand]
    private Task Test() => Guard(async () =>
    {
        var l = Build().Laser;
        Notice = "连接中";
        try { Notice = $"连接正常，当前程序 {await new TcpLaserClient(l.Host, l.Port, l.TimeoutMs, App.Log.Add).ReadJobAsync():0000}"; }
        catch { Notice = "连接失败"; throw; }
    });

    [RelayCommand]
    private Task Save() => Guard(async () =>
    {
        var n = Build();
        if ((n.Laser.Host != App.Config.Laser.Host || n.Laser.Port != App.Config.Laser.Port) && App.LaserState.Load() != null)
            throw new UserFacingException("当前 laser 还有未恢复的跳过设置，请先恢复再更换地址");
        if (!await App.Dialog.ConfirmAsync("保存 laser 设置", $"新地址：{n.Laser.Host}:{n.Laser.Port}", "保存")) return;
        App.Log.Add("CFG", $"{Session.RoleName(Session.Role)} {Session.OperatorId} 将地址由 {App.Config.Laser.Host}:{App.Config.Laser.Port} 改为 {n.Laser.Host}:{n.Laser.Port}");
        App.Save(n);
        Notice = "已保存并生效";
    });
}

public partial class ProcessEdit(ProcessView v) : ObservableObject
{
    public string Key { get; } = v.Key;
    public string Name { get; } = v.Name;
    public bool IsFront => Key != ProcessKeys.Mark;
    [ObservableProperty] private Choice<NotchSide> _notch = RecipePageViewModel.NotchChoices.First(c => c.Value == v.Orientation.Notch);
    [ObservableProperty] private Choice<PorousSide> _porous = RecipePageViewModel.PorousChoices.First(c => c.Value == v.Orientation.Porous);
    [ObservableProperty] private Choice<Corner> _axis = RecipePageViewModel.CornerChoices.First(c => c.Value == v.AxisOrigin);
    [ObservableProperty] private bool _required = v.Required;
    public ProcessView Build() => new() { Key = Key, Name = Name, Orientation = new(Notch.Value, Porous.Value), AxisOrigin = Axis.Value, Required = IsFront && Required };
}

public partial class CodeEdit(UnitCode c) : ObservableObject
{
    [ObservableProperty] private string _code = c.Code;
    [ObservableProperty] private string _name = c.Name;
    [ObservableProperty] private string _process = c.Process == "" ? "通用" : c.Process;
    [ObservableProperty] private string _color = c.Color;
    public bool IsGood { get; } = c.IsGood;
    public bool Editable => !IsGood;
    public string[] Processes { get; } = ["通用", .. ProcessKeys.Front];
    public UnitCode Build() => new() { Code = Code.Trim(), Name = Name.Trim(), Process = Process == "通用" ? "" : Process, Color = Color.Trim(), IsGood = IsGood };
}

public partial class RecipePageViewModel(AppServices app, Session session) : PageViewModel(app, session)
{
    public static Choice<NotchSide>[] NotchChoices { get; } = [new(NotchSide.Left, "左"), new(NotchSide.Right, "右")];
    public static Choice<PorousSide>[] PorousChoices { get; } = [new(PorousSide.Top, "上"), new(PorousSide.Bottom, "下")];
    public static Choice<Corner>[] CornerChoices { get; } = [new(Corner.TopLeft, "左上"), new(Corner.TopRight, "右上"), new(Corner.BottomLeft, "左下"), new(Corner.BottomRight, "右下")];
    public static Choice<bool>[] DirectionChoices { get; } = [new(true, "先沿行"), new(false, "先沿列")];

    private int _baseVersion;
    private LeadframeLayout _layout = new();
    private string _original = "";
    private bool _loading;

    public override string Title => "品种配方";
    public ObservableCollection<Recipe> List { get; } = [];
    public ObservableCollection<ProcessEdit> Processes { get; } = [];
    public ObservableCollection<CodeEdit> Codes { get; } = [];
    [ObservableProperty] private bool _editing;
    [ObservableProperty] private bool _isNew;
    [ObservableProperty] private string _editTitle = "";
    [ObservableProperty] private string _id = "";
    [ObservableProperty] private string _package = "";
    [ObservableProperty] private string _pins = "";
    [ObservableProperty] private string _jobs = "";
    [ObservableProperty] private string _rows = "9";
    [ObservableProperty] private string _cols = "33";
    [ObservableProperty] private string _startNo = "1";
    [ObservableProperty] private Choice<Corner> _start = CornerChoices[0];
    [ObservableProperty] private Choice<bool> _direction = DirectionChoices[0];
    [ObservableProperty] private bool _serpentine;
    [ObservableProperty] private Choice<Corner> _laserStart = CornerChoices[0];
    [ObservableProperty] private Choice<bool> _laserDirection = DirectionChoices[0];
    [ObservableProperty] private bool _laserSerpentine;
    [ObservableProperty] private MapScene? _scene;
    [ObservableProperty] private string _previewProcess = ProcessKeys.Db;
    [ObservableProperty] private int? _picked;
    [ObservableProperty] private string _pickedText = "点击任一单元，查看它在各工程中的位置";
    [ObservableProperty] private string _errors = "";
    public string[] PreviewProcesses { get; } = [.. ProcessKeys.Front, ProcessKeys.Mark];

    public override Task ActivateAsync() => Guard(Reload);

    private async Task Reload()
    {
        var l = await App.Store.ListLatestAsync();
        List.Clear();
        foreach (var r in l) List.Add(r);
    }

    private bool Dirty => Editing && JsonText() != _original;
    private string JsonText()
    {
        try { return System.Text.Json.JsonSerializer.Serialize(Build(), JsonFile.Options); }
        catch (UserFacingException) { return "invalid"; }
    }

    public override async Task<bool> CanLeaveAsync() => !Dirty || await App.Dialog.ConfirmAsync("配方尚未发布", "切换到其他页面不会丢失，但切换身份或关闭程序会丢失。", "仍然离开", "继续编辑");

    [RelayCommand] private Task New() => Load(Recipe.CreateDefault(), true, 0, "新建品种");
    [RelayCommand] private Task Edit(Recipe r) => Load(r, false, r.Version, $"{r.Id}　当前 V{r.Version}");
    [RelayCommand] private Task Copy(Recipe r) => Load(r with { Id = "", JobNos = [], Version = 0 }, true, 0, $"复制自 {r.Id}");

    private async Task Load(Recipe r, bool isNew, int version, string title)
    {
        if (Dirty && !await App.Dialog.ConfirmAsync("放弃当前修改？", "正在编辑的配方尚未发布。", "放弃修改", "继续编辑")) return;
        _loading = true;
        foreach (var p in Processes) p.PropertyChanged -= OnPart;
        (_baseVersion, _layout, IsNew, EditTitle) = (version, r.Layout, isNew, title);
        (Id, Package, Pins, Jobs) = (r.Id, r.Package, r.Pins == 0 ? "" : r.Pins.ToString(), string.Join(",", r.JobNos));
        (Rows, Cols, StartNo) = (r.Layout.Rows.ToString(), r.Layout.Cols.ToString(), r.Numbering.StartNo.ToString());
        (Start, Direction, Serpentine) = (Pick(CornerChoices, r.Numbering.Start), Pick(DirectionChoices, r.Numbering.AlongRowFirst), r.Numbering.Serpentine);
        (LaserStart, LaserDirection, LaserSerpentine) = (Pick(CornerChoices, r.LaserOrder.Start), Pick(DirectionChoices, r.LaserOrder.AlongRowFirst), r.LaserOrder.Serpentine);
        Processes.Clear();
        foreach (var p in r.Processes) { var e = new ProcessEdit(p); e.PropertyChanged += OnPart; Processes.Add(e); }
        Codes.Clear();
        foreach (var c in r.Codes) Codes.Add(new(c));
        _loading = false;
        Editing = true;
        Picked = null;
        _original = JsonText();
        Refresh();
    }

    private static Choice<T> Pick<T>(Choice<T>[] all, T v) => all.First(c => Equals(c.Value, v));
    private void OnPart(object? s, System.ComponentModel.PropertyChangedEventArgs e) => Refresh();

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(Id) or nameof(Package) or nameof(Pins) or nameof(Jobs) or nameof(Rows) or nameof(Cols) or nameof(EditTitle)) Errors = Notice = "";
        if (e.PropertyName is nameof(Rows) or nameof(Cols) or nameof(StartNo) or nameof(Start) or nameof(Direction) or nameof(Serpentine)
            or nameof(LaserStart) or nameof(LaserDirection) or nameof(LaserSerpentine) or nameof(PreviewProcess)) Refresh();
    }

    private static int Int(string s, string name) => int.TryParse(s.Trim(), out var v) ? v : throw new UserFacingException($"{name}必须是数字");

    private Recipe Build() => new()
    {
        Id = Id.Trim().ToUpperInvariant(), Package = Package.Trim(), Pins = Int(Pins, "引脚数"),
        JobNos = Jobs.Split([',', '，', ' ', '、'], StringSplitOptions.RemoveEmptyEntries).Select(j => Int(j, "程序编号")).ToList(),
        Layout = _layout with { Rows = Int(Rows, "行数"), Cols = Int(Cols, "列数") },
        Numbering = new(Start.Value, Direction.Value, Serpentine, Int(StartNo, "起始号")),
        LaserOrder = new(LaserStart.Value, LaserDirection.Value, LaserSerpentine),
        Processes = Processes.Select(p => p.Build()).ToList(), Codes = Codes.Select(c => c.Build()).ToList(),
    };

    private void Refresh()
    {
        if (_loading || !Editing || PreviewProcess is null) return;
        if (!int.TryParse(Rows, out var r) || !int.TryParse(Cols, out var c) || r is < 1 or > 255 || c is < 1 or > 255 || !int.TryParse(StartNo, out var n)) return;
        var recipe = new Recipe
        {
            Layout = _layout with { Rows = r, Cols = c }, Numbering = new(Start.Value, Direction.Value, Serpentine, n),
            LaserOrder = new(LaserStart.Value, LaserDirection.Value, LaserSerpentine),
            Processes = Processes.Select(p => p.Build()).ToList(), Codes = Codes.Select(x => x.Build()).ToList(),
        };
        var scene = new MapScene(recipe, PreviewProcess, new Dictionary<int, string>());
        if (Picked is { } u && !scene.Units.Contains(u)) Picked = null;
        Scene = scene with { Highlight = Picked ?? n };
        if (Picked is not { } unit) { PickedText = $"蓝框为编号 {n}。点击任一单元，查看它在各工程中的位置"; return; }
        PickedText = $"编号 {unit}：" + string.Join("　", recipe.Processes.Select(p =>
        {
            var (x, y) = scene.Units.AxisLabel(scene.Units.ToView(unit, p.Orientation), p.AxisOrigin);
            return $"{p.Name} X{x} Y{y}";
        })) + $"　laser No.{scene.Units.UnitsInLaserOrder().ToList().IndexOf(unit) + 1}";
    }

    public void PickUnit(int unit) { Picked = unit; Refresh(); }

    [RelayCommand] private void AddCode() => Codes.Add(new(new() { Name = "待定", Color = "#6B7280" }));
    [RelayCommand] private void RemoveCode(CodeEdit c) => Codes.Remove(c);

    [RelayCommand]
    private Task Publish() => Guard(async () =>
    {
        Errors = "";
        Recipe r;
        try { r = Build(); }
        catch (UserFacingException e) { Errors = e.Message; return; }
        var problems = r.Validate(App.Config.BarcodeSeparator);
        foreach (var c in r.Codes) if (!Avalonia.Media.Color.TryParse(c.Color, out _)) problems.Add($"代码 {c.Code} 的颜色格式应为 #RRGGBB");
        foreach (var o in await App.Store.ListLatestAsync())
            if (o.Id != r.Id && o.JobNos.Intersect(r.JobNos).ToList() is { Count: > 0 } same)
                problems.Add($"程序 {string.Join("、", same.Select(j => j.ToString("0000")))} 已被品种 {o.Id} 使用");
        if (problems.Count > 0) { Errors = string.Join("\n", problems); return; }
        if (!await App.Dialog.ConfirmAsync("发布配方", $"{r.Id} 将发布为 V{_baseVersion + 1}。\n{r.Layout.Rows} 行 × {r.Layout.Cols} 列 = {r.Layout.UnitCount} 单元。\n已有批次继续使用原版本，不受影响。", "发布")) return;
        var done = await App.Store.PublishAsync(r, _baseVersion, Session);
        await Reload();
        _original = JsonText();
        await Load(done, false, done.Version, $"{done.Id}　当前 V{done.Version}");
        Notice = $"已发布 V{done.Version}　{DateTime.Now:HH:mm:ss}";
    });
}
