using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OsatMark.App.Controls;
using OsatMark.App.Tests;
using OsatMark.App.ViewModels;
using OsatMark.App.Views;
using OsatMark.Core.Model;
using OsatMark.LaserSim;

[assembly: AvaloniaTestApplication(typeof(TestApp))]

namespace OsatMark.App.Tests;

public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UseSkia().UseHeadless(new() { UseHeadlessDrawing = false });
}

public sealed class WorkflowTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("osatui").FullName;
    private readonly LaserSimulator _sim = new(0, 401, 297);
    private AppServices _app = null!;
    private ShellViewModel _shell = null!;
    private MainWindow _win = null!;

    public void Dispose() { _sim.Dispose(); _app?.Dispose(); Directory.Delete(_home, true); }

    private void Start(int w = 1280, int h = 984)
    {
        _app = new(_home);
        _app.Config.Laser.Host = "127.0.0.1";
        _app.Config.Laser.Port = _sim.Port;
        _app.Config.Laser.TimeoutMs = 500;
        _app.Save(_app.Config);
        _shell = new(_app);
        _win = new() { DataContext = _shell, WindowState = WindowState.Normal, Width = w, Height = h };
        _win.Show();
    }

    private static async Task Until(Func<bool> ok)
    {
        for (var i = 0; i < 500 && !ok(); i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
        Assert.True(ok());
    }

    private void Shot(string name)
    {
        if (Environment.GetEnvironmentVariable("OSAT_SHOTS") is not { Length: > 0 } dir) return;
        Dispatcher.UIThread.RunJobs();
        _win.CaptureRenderedFrame()!.Save(Path.Combine(dir, name + ".png"));
    }

    private void Click(Point p) { _win.MouseDown(p, MouseButton.Left); _win.MouseUp(p, MouseButton.Left); Dispatcher.UIThread.RunJobs(); }

    private void Click(string text)
    {
        Dispatcher.UIThread.RunJobs();
        var b = _win.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && b.IsEffectivelyEnabled
            && (b.Content as string == text || b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == text)));
        Click(b.TranslatePoint(new(b.Bounds.Width / 2, b.Bounds.Height / 2), _win)!.Value);
    }

    private void Scan(string text) { _win.KeyTextInput(text); _win.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None); Dispatcher.UIThread.RunJobs(); }

    private Point Unit(int unit)
    {
        Dispatcher.UIThread.RunJobs();
        var m = _win.GetVisualDescendants().OfType<LeadframeView>().First(v => v.IsEffectivelyVisible);
        return m.TranslatePoint(m.CenterOf(unit), _win)!.Value;
    }

    private async Task Enter(Role role, string process = "DB", string id = "")
    {
        if (_shell.SignedIn) { await _shell.SwitchIdentityCommand.ExecuteAsync(null); }
        _shell.PickRoleCommand.Execute(_shell.Roles.First(r => r.Role == role));
        _shell.SelectedProcess = process;
        _shell.OperatorId = id;
        Click("进入");
        await Until(() => _shell.Page is { Busy: false });
    }

    private async Task Answer(string title, string button)
    {
        await Until(() => _shell.Dialog.IsOpen && _shell.Dialog.Title == title);
        Click(button);
    }

    [AvaloniaFact]
    public async Task Full_workflow_from_recipe_to_restore()
    {
        Start();
        Shot("01-identity");

        await Enter(Role.Admin, id: "ADMIN");
        Click("品种配方");
        await Until(() => _shell.Page is RecipePageViewModel { Busy: false });
        Click("新建品种");
        var rp = (RecipePageViewModel)_shell.Page!;
        await rp.PublishCommand.ExecuteAsync(null);
        Assert.NotEqual("", rp.Errors);
        (rp.Id, rp.Package, rp.Pins, rp.Jobs) = ("DEMO-QFN48", "QFN 7x7", "48", "401,403");
        Shot("08-recipe-basic");
        rp.Tab = 1;
        rp.ReferenceFace = RecipePageViewModel.FaceChoices[1]; // 改基准面时各工程随之改变
        Assert.All(rp.Processes, p => Assert.Equal((ResinFace.Down, ""), (p.Face.Value, p.Problem)));
        Shot("20-recipe-numbering");
        rp.ReferenceFace = RecipePageViewModel.FaceChoices[0];
        rp.Tab = 3;
        rp.Codes[2].ShapeChoice = RecipePageViewModel.ShapeChoices[1];
        rp.Codes[3].ShapeChoice = RecipePageViewModel.ShapeChoices[2];
        rp.Codes[4].ShapeChoice = RecipePageViewModel.ShapeChoices[3];
        Shot("21-recipe-codes");
        rp.Tab = 2;
        // WB 旋转 180°，MARK 翻面
        (rp.Processes[1].Notch, rp.Processes[1].Porous) = (RecipePageViewModel.NotchChoices[1], RecipePageViewModel.PorousChoices[1]);
        rp.Processes[4].Notch = RecipePageViewModel.NotchChoices[1];
        Assert.Equal("", rp.Processes[1].Problem);
        Assert.Contains("树脂面应朝下", rp.Processes[4].Problem); // 只反了一条边，必然是翻面
        Shot("22-recipe-conflict");
        await rp.PublishCommand.ExecuteAsync(null);
        Assert.Contains("Mark：实物不可能", rp.Errors);
        rp.Processes[4].Face = RecipePageViewModel.FaceChoices[1];
        Assert.Equal("", rp.Processes[4].Problem);
        Click(Unit(35));
        Assert.All(rp.Processes, p => Assert.Equal(35, p.Scene!.Highlight));
        Assert.Equal(35, rp.Picked);
        Assert.Contains("WB X32 Y8", rp.PickedText);
        Shot("09-recipe-orientation");
        rp.Tab = 0;
        Click("检查并发布");
        await Answer("发布配方", "发布");
        await Until(() => rp.Notice.StartsWith("已发布"));

        await Enter(Role.FrontOp, "DB", "DB001");
        Click("新建批次");
        await Until(() => ((MapPageViewModel)_shell.Page!).Creating);
        var mp = (MapPageViewModel)_shell.Page!;
        Scan("DEMO-LOT-001"); // 按空缺顺序填入
        Scan("KEY-001");
        Assert.Equal(("DEMO-LOT-001", "KEY-001"), (mp.NewLot, mp.NewKey));
        mp.Prefix = "SPL-A";
        Click("批量生成");
        Shot("02-create-lot");
        Click("确定");
        await Until(() => mp.HasLot && !mp.Busy);

        Click(Unit(35));
        Assert.Equal(1, mp.EditCount);
        Click(Unit(35)); // 再点一次取消
        Assert.Equal(0, mp.EditCount);
        var (a, b) = (Unit(1), Unit(36)); // 框选 2 行 × 3 列
        _win.MouseDown(a, MouseButton.Left);
        _win.MouseMove(new((a.X + b.X) / 2, b.Y));
        _win.MouseMove(b);
        Shot("03-box-select");
        _win.MouseUp(b, MouseButton.Left);
        Assert.Equal(6, mp.EditCount);
        Click("撤销");
        Assert.Equal(0, mp.EditCount);
        Click("重做");
        Click(Unit(297));
        Shot("04-map-edit");
        Click("履历查询"); // 有未保存修改时离开再回来，修改和选择都要保留
        await Answer("还有未保存的修改", "仍然离开");
        await Until(() => _shell.Page is HistoryPageViewModel { Busy: false });
        Click("不良录入");
        await Until(() => _shell.Page == mp);
        Assert.Equal("SPL-A01", mp.SelectedFrame?.SplNo);
        Assert.Equal("DB", mp.View?.Value);
        Click(Unit(50));
        Assert.Equal(8, mp.EditCount);
        Click(Unit(50));
        Click("新建批次"); // 不能静默丢掉修改
        await Answer("放弃未保存的修改？", "返回保存");
        Assert.Equal(7, mp.EditCount);
        Click("保存 7 处修改");
        Shot("05-save-dialog");
        await Answer("确认保存", "保存");
        await Until(() => !mp.HasEdits && !mp.Busy);
        Click("整批确认完成");
        await Answer("确认整个批次", "全部确认");
        await Until(() => mp.Confirmed && !mp.Busy);

        await Enter(Role.FrontOp, "WB", "WB001");
        Scan("DEMO-LOT-001");
        mp = (MapPageViewModel)_shell.Page!;
        await Until(() => mp.HasLot && !mp.Busy);
        Click(Unit(1)); // DB 的不良，WB OP 不能改
        Assert.Equal(0, mp.EditCount);
        Assert.Contains("ENG", mp.Notice);
        Click(Unit(100));
        Assert.Equal(1, mp.EditCount);
        await mp.SaveCommand.ExecutionTask.OrDone();
        Click("保存 1 处修改");
        await Answer("确认保存", "保存");
        await Until(() => !mp.HasEdits && !mp.Busy);
        Shot("06-wb-view");

        await Enter(Role.MarkOp, id: "MK001");
        Scan("SPL-A01+DEMO-QFN48");
        var mk = (MarkPageViewModel)_shell.Page!;
        await Until(() => mk.Ready && !mk.Busy);
        Assert.Equal("8 / 297", mk.SkipText);
        Shot("07-mark-preview");
        Click("发送到 laser");
        await Answer("请确认以下情况", "已知晓，继续发送");
        await Until(() => mk.Pending && !mk.Busy);
        Assert.Equal("1 次", mk.CountText);
        // MARK 为左右翻面：标准第 1～3 列落在 laser 第 31～33 格。
        Assert.Equal([31, 32, 33], _sim.Jobs[401].Take(33).Select((on, i) => (on, i)).Where(x => !x.on).Select(x => x.i + 1));
        Assert.Equal(8, _sim.Jobs[401].Count(on => !on));
        Shot("10-mark-pending");
        Click("打标完成，全部恢复为 1");
        await Answer("确认打标已完成？", "已完成，恢复为 1");
        await Until(() => !mk.Pending && !mk.Busy);
        Assert.All(_sim.Jobs[401], Assert.True);

        Scan("SPL-A01+DEMO-QFN48"); // 重复执行
        await Until(() => mk.Ready && !mk.Busy);
        Click("发送到 laser");
        await Until(() => _shell.Dialog.IsOpen);
        Shot("11-repeat-warning");
        await Answer("重复执行警告", "取消");
        await Until(() => !mk.Busy);

        _sim.JobNo = 999;
        Click("重新读取程序和数据");
        await Until(() => !mk.Busy && mk.Blockers != "");
        Assert.False(mk.Ready);
        Shot("12-mark-blocked");

        Click("履历查询");
        await Until(() => _shell.Page is HistoryPageViewModel { Busy: false });
        Scan("DEMO-LOT-001");
        var hp = (HistoryPageViewModel)_shell.Page!;
        await Until(() => hp.Rows.Count > 5 && !hp.Busy);
        Shot("13-history");

        await Enter(Role.MarkEng);
        Click("Laser 设置");
        await Until(() => _shell.Page is LaserPageViewModel { Busy: false });
        Click("测试连接");
        await Until(() => ((LaserPageViewModel)_shell.Page!).Notice.Contains("0999"));
        Shot("14-laser");
        await Enter(Role.FrontEng);
        Click("数据设置");
        await Until(() => _shell.Page is StoragePageViewModel);
        Shot("15-storage");
    }

    [AvaloniaFact]
    public async Task Soft_keyboard_types_into_the_tapped_box()
    {
        Start(1920, 1040);
        await Enter(Role.FrontOp);
        var box = _win.GetVisualDescendants().OfType<TextBox>().First(t => t.IsEffectivelyVisible);
        Click(box.TranslatePoint(new(20, 20), _win)!.Value);
        Assert.True(_shell.KeyboardOpen);
        foreach (var k in "L0T-1") Click(k.ToString());
        Click("退格");
        Assert.Equal("L0T-", box.Text);
        Shot("16-keyboard-1920");
        Click("确定"); // 等同回车：查找
        await Until(() => _shell.Dialog.IsOpen);
    }

    [AvaloniaFact]
    public async Task Conflict_with_another_pc_is_shown_and_resolved()
    {
        Start();
        var admin = new Session(Role.Admin, "DB", "AD", "PC0");
        var recipe = await _app.Store.PublishAsync(Recipe.CreateDefault() with { Id = "R", Package = "P", Pins = 8, JobNos = [401] }, 0, admin);
        await _app.Maps.CreateAsync("L", "K", recipe, ["S1"], admin);
        await Enter(Role.FrontEng, "WB");
        Scan("L");
        var mp = (MapPageViewModel)_shell.Page!;
        await Until(() => mp.HasLot && !mp.Busy);
        Click(Unit(5));
        Click(Unit(6));
        await _app.Maps.SaveAsync("L", [new("S1", 5, "001", "011")], [], admin with { Station = "PC2" });
        Click("保存 2 处修改");
        await Answer("确认保存", "保存");
        await Until(() => _shell.Dialog.Title == "与他人的修改冲突" && _shell.Dialog.IsOpen);
        Shot("17-conflict");
        Click("采用他人的结果");
        await Until(() => !mp.HasEdits && !mp.Busy);
        var f = (await _app.Store.LoadAsync("L"))!.GetFrame("S1");
        Assert.Equal(("011", "012"), (f.CodeOf(5), f.CodeOf(6)));
    }
}

internal static class TaskExt { public static Task OrDone(this Task? t) => t ?? Task.CompletedTask; }
