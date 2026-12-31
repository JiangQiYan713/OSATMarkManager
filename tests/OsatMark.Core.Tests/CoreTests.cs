using OsatMark.Core.Laser;
using OsatMark.Core.Mapping;
using OsatMark.Core.Model;
using OsatMark.Core.Services;
using OsatMark.Core.Storage;
using OsatMark.LaserSim;

namespace OsatMark.Core.Tests;

public sealed class TempDir : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("osat").FullName;
    public void Dispose() => Directory.Delete(Path, true);
}

public static class Make
{
    public static readonly Session Db = new(Role.FrontOp, "DB", "A1", "PC1"), Wb = new(Role.FrontOp, "WB", "B1", "PC2"),
        Eng = new(Role.FrontEng, "DB", "E1", "PC1"), Mark = new(Role.MarkOp, "MARK", "M1", "PC3"),
        MarkEng = new(Role.MarkEng, "MARK", "ME", "PC3"), Admin = new(Role.Admin, "DB", "AD", "PC1");

    public static Recipe Recipe(int rows = 3, int cols = 4, Orientation? mark = null)
    {
        var r = Model.Recipe.CreateDefault() with { Id = "QFN-A", Package = "QFN", Pins = 48, JobNos = [401, 403], Layout = new() { Rows = rows, Cols = cols } };
        return mark is null ? r : r with { Processes = r.Processes.Select(p => p.Key == "MARK" ? p with { Orientation = mark } : p).ToList() };
    }
}

public class MappingTests
{
    private static readonly Orientation Rot = new(NotchSide.Right, PorousSide.Bottom), Mirror = new(NotchSide.Right, PorousSide.Top), Flip = new(NotchSide.Left, PorousSide.Bottom);

    [Fact]
    public void Four_orientations_put_unit_1_in_the_expected_corner()
    {
        var m = new UnitMap(Make.Recipe());
        Assert.Equal(new Cell(0, 0), m.ToView(1, Orientation.Reference));
        Assert.Equal(new Cell(2, 3), m.ToView(1, Rot));
        Assert.Equal(new Cell(0, 3), m.ToView(1, Mirror));
        Assert.Equal(new Cell(2, 0), m.ToView(1, Flip));
    }

    [Fact]
    public void Every_rule_is_a_bijection_in_every_orientation()
    {
        foreach (var start in Enum.GetValues<Corner>())
            foreach (var row in new[] { true, false })
                foreach (var snake in new[] { true, false })
                    foreach (var o in new[] { Orientation.Reference, Rot, Mirror, Flip })
                    {
                        var rule = new NumberingRule(start, row, snake, 5);
                        var m = new UnitMap(Make.Recipe(mark: o) with { Numbering = rule, LaserOrder = rule });
                        var seen = new HashSet<int>();
                        for (var r = 0; r < 3; r++) for (var c = 0; c < 4; c++)
                        {
                            var u = m.UnitAt(new(r, c), o);
                            Assert.Equal(new Cell(r, c), m.ToView(u, o));
                            seen.Add(u);
                        }
                        Assert.Equal(Enumerable.Range(5, 12), seen.Order());
                        Assert.Equal(Enumerable.Range(5, 12), m.UnitsInLaserOrder().Order());
                    }
    }

    [Theory]
    [InlineData(NotchSide.Left, PorousSide.Top, false)]
    [InlineData(NotchSide.Right, PorousSide.Bottom, false)]
    [InlineData(NotchSide.Right, PorousSide.Top, true)]
    [InlineData(NotchSide.Left, PorousSide.Bottom, true)]
    public void Resin_face_must_match_edges(NotchSide n, PorousSide p, bool turned)
    {
        foreach (var reference in Enum.GetValues<ResinFace>())
            foreach (var face in Enum.GetValues<ResinFace>())
            {
                var r = Make.Recipe();
                r = r with { Processes = r.Processes.Select(v => v.Key == "MARK" ? v with { Face = reference } : v.Key == "WB" ? v with { Orientation = new(n, p), Face = face } : v).ToList() };
                Assert.Equal((face != reference) == turned, r.Validate().Count == 0);
            }
    }

    /// <summary>V0.2 及以前的编号算法：以缺口左、多孔边上为准，独立实现用于核对换算。</summary>
    private static int OldUnit(NumberingRule rule, int row, int col, int rows, int cols)
    {
        if (rule.Start is Corner.BottomLeft or Corner.BottomRight) row = rows - 1 - row;
        if (rule.Start is Corner.TopRight or Corner.BottomRight) col = cols - 1 - col;
        var (a, b, n) = rule.AlongRowFirst ? (row, col, cols) : (col, row, rows);
        return rule.StartNo + a * n + (rule.Serpentine && a % 2 == 1 ? n - 1 - b : b);
    }

    [Fact]
    public void Upgrading_an_old_recipe_keeps_every_physical_unit_number()
    {
        foreach (var start in Enum.GetValues<Corner>())
            foreach (var row in new[] { true, false })
                foreach (var snake in new[] { true, false })
                    foreach (var mark in new[] { Orientation.Reference, Rot, Mirror, Flip })
                    {
                        var rule = new NumberingRule(start, row, snake, 3);
                        var m = new UnitMap((Make.Recipe(mark: mark) with { Schema = 1, Numbering = rule }).Upgrade());
                        for (var r = 0; r < 3; r++) for (var c = 0; c < 4; c++)
                            Assert.Equal(OldUnit(rule, r, c, 3, 4), m.UnitAt(new(r, c), Orientation.Reference));
                    }
    }

    [Fact]
    public async Task Recipe_file_from_v0_1_is_upgraded_when_read()
    {
        using var d = new TempDir();
        Directory.CreateDirectory(Path.Combine(d.Path, "recipes", "_OLD"));
        await File.WriteAllTextAsync(Path.Combine(d.Path, "recipes", "_OLD", "v0001.json"),
            """{"schema":1,"id":"OLD","version":1,"processes":[{"key":"MARK","name":"Mark","orientation":{"notch":"Right","porous":"Top"}}],"codes":[{"code":"011","name":"x","color":"#D64545"}]}""");
        var r = (await new FileStore(d.Path).LoadAsync("OLD", null))!;
        Assert.Equal((2, Corner.TopRight), (r.Schema, r.Numbering.Start));
        Assert.Equal(ResinFace.Down, r.FaceOf(r.View("MARK")));
        Assert.Equal(MarkShape.Fill, r.Codes[0].Shape);
    }

    [Fact]
    public void Numbering_starts_at_the_chosen_corner_of_the_mark_view()
    {
        foreach (var mark in new[] { Orientation.Reference, Rot, Mirror, Flip })
            Assert.Equal(new Cell(0, 0), new UnitMap(Make.Recipe(mark: mark)).ToView(1, mark));
    }

    [Fact]
    public void Column_first_serpentine_order()
    {
        var m = new UnitMap(Make.Recipe() with { Numbering = new(Corner.TopRight, false, true) });
        Assert.Equal(new Cell(0, 3), m.ToView(1, Orientation.Reference));
        Assert.Equal(new Cell(2, 3), m.ToView(3, Orientation.Reference));
        Assert.Equal(new Cell(2, 2), m.ToView(4, Orientation.Reference));
    }
}

public class CommandTests
{
    [Fact]
    public void Skip_command_starts_at_cell_1_and_covers_every_cell()
    {
        var f = new Frame { SplNo = "S", Defects = [new() { Unit = 2, Code = "011" }, new() { Unit = 5, Code = "012" }] };
        var r = Make.Recipe();
        var c = LaserCommand.Skip(403, LaserCommand.BuildMask(r, f));
        Assert.Equal("WX,JOB=0403,CEL=00001,MatrixCellEnable=0,101101111111", c);
        Assert.All(LaserCommand.Check(c, 403, 12, 2), x => Assert.True(x.Passed));
        Assert.Contains(LaserCommand.Check(c, 403, 13, 2), x => !x.Passed);
        Assert.Contains(LaserCommand.Check(c, 401, 12, 2), x => !x.Passed);
        Assert.Contains(LaserCommand.Check(c, 403, 12, 1), x => !x.Passed);
        Assert.Contains(LaserCommand.Check(c.Replace("00001", "00010"), 403, 12, 2), x => !x.Passed);
        Assert.Equal("WX,JOB=0403,CEL=00001,MatrixCellEnable=1,111111111111", LaserCommand.RestoreAll(403, 12));
    }

    [Fact]
    public void Mask_follows_laser_order_in_mark_view()
    {
        var f = new Frame { Defects = [new() { Unit = 1, Code = "011" }] };
        var r = Make.Recipe(mark: new(NotchSide.Right, PorousSide.Bottom));
        Assert.Equal("011111111111", LaserCommand.BuildMask(r, f)); // 编号与 laser 顺序相同
        Assert.Equal("111111111110", LaserCommand.BuildMask(r with { LaserOrder = new(Corner.BottomRight) }, f));
        Assert.Equal("111011111111", LaserCommand.BuildMask(r with { Numbering = new(Corner.TopRight) }, f));
    }

    [Fact]
    public void Unknown_code_or_out_of_range_unit_blocks_command()
    {
        Assert.Throws<UserFacingException>(() => LaserCommand.BuildMask(Make.Recipe(), new() { Defects = [new() { Unit = 1, Code = "099" }] }));
        Assert.Throws<UserFacingException>(() => LaserCommand.BuildMask(Make.Recipe(), new() { Defects = [new() { Unit = 13, Code = "011" }] }));
    }

    [Theory]
    [InlineData("RX,OK,0403", 403)]
    [InlineData("RX,OK,7", 7)]
    public void Parses_job(string s, int n) => Assert.Equal(n, LaserCommand.ParseJob(s));

    [Theory]
    [InlineData("RX,NG,S021")]
    [InlineData("")]
    public void Rejects_bad_job(string s) => Assert.Throws<UserFacingException>(() => LaserCommand.ParseJob(s));
}

public class StorageTests
{
    private static async Task<(FileStore, MapService)> Setup(TempDir d)
    {
        var s = new FileStore(d.Path);
        var r = await s.PublishAsync(Make.Recipe(), 0, Make.Admin);
        var m = new MapService(s, s);
        await m.CreateAsync("lot/1", "k1", r, ["S1", "S2"], Make.Db);
        return (s, m);
    }

    [Fact]
    public async Task Different_units_merge_and_same_unit_conflicts()
    {
        using var d = new TempDir();
        var (s, m) = await Setup(d);
        Assert.True((await m.SaveAsync("LOT/1", [new("S1", 1, "001", "011")], [], Make.Db)).Saved);
        Assert.True((await m.SaveAsync("LOT/1", [new("S1", 2, "001", "012")], [], Make.Wb)).Saved);
        var r = await m.SaveAsync("LOT/1", [new("S1", 1, "001", "012"), new("S1", 3, "001", "012")], [], Make.Wb);
        Assert.Equal(new EditConflict("S1", 1, "012", "011"), Assert.Single(r.Conflicts));
        var lot = (await s.LoadAsync("lot/1"))!;
        Assert.Equal([1, 2], lot.GetFrame("S1").Defects.Select(x => x.Unit)); // 冲突时整体不落盘
        Assert.Equal(3, lot.History.Count);
        Assert.Equal(new UnitDelta(1, "001", "011"), lot.History[1].Changes.Single());
    }

    [Fact]
    public async Task Concurrent_saves_lose_nothing()
    {
        using var d = new TempDir();
        var (s, _) = await Setup(d);
        await Task.WhenAll(Enumerable.Range(1, 12).Select(u =>
        {
            var other = new FileStore(d.Path); // 每个实例等同一台电脑
            return new MapService(other, other).SaveAsync("LOT/1", [new("S1", u, "001", "011")], [], Make.Db);
        }));
        var lot = (await s.LoadAsync("LOT/1"))!;
        Assert.Equal(12, lot.GetFrame("S1").Defects.Count);
        Assert.Equal(13, lot.Revision);
        Assert.Empty(Directory.GetFiles(d.Path, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Op_cannot_clear_other_process_but_eng_can()
    {
        using var d = new TempDir();
        var (_, m) = await Setup(d);
        await m.SaveAsync("LOT/1", [new("S1", 1, "001", "011")], [], Make.Db);
        await Assert.ThrowsAsync<UserFacingException>(() => m.SaveAsync("LOT/1", [new("S1", 1, "011", "001")], [], Make.Wb));
        await Assert.ThrowsAsync<UserFacingException>(() => m.SaveAsync("LOT/1", [new("S1", 2, "001", "011")], [], Make.Wb));
        await Assert.ThrowsAsync<UserFacingException>(() => m.SaveAsync("LOT/1", [new("S1", 2, "001", "011")], [], Make.Mark));
        await Assert.ThrowsAsync<UserFacingException>(() => m.SaveAsync("LOT/1", [new("S1", 99, "001", "011")], [], Make.Db));
        Assert.True((await m.SaveAsync("LOT/1", [new("S1", 1, "011", "001")], [], Make.Eng)).Saved);
    }

    [Fact]
    public async Task Keys_and_frames_are_unique_and_searchable()
    {
        using var d = new TempDir();
        var (s, m) = await Setup(d);
        var r = (await s.LoadAsync("QFN-A", null))!;
        await Assert.ThrowsAsync<UserFacingException>(() => m.CreateAsync("LOT/1", "K9", r, ["X"], Make.Db));
        await Assert.ThrowsAsync<UserFacingException>(() => m.CreateAsync("LOT2", "K1", r, ["X"], Make.Db));
        await Assert.ThrowsAsync<UserFacingException>(() => m.CreateAsync("LOT2", "K2", r, ["X", "x"], Make.Db));
        await m.CreateAsync("LOT2", "K2", r, ["S1"], Make.Db);
        Assert.Equal(["LOT/1", "LOT2"], (await s.ResolveAsync("s1", "QFN-A")).Order());
        Assert.Empty(await s.ResolveAsync("S1", "OTHER"));
        Assert.Equal("LOT/1", await s.FindLotByKeyAsync("k1"));
    }

    [Fact]
    public async Task Offline_root_is_an_error_not_missing_lot()
    {
        var s = new FileStore("/no/such/share");
        await Assert.ThrowsAsync<UserFacingException>(() => s.LoadAsync("A"));
    }

    [Fact]
    public async Task Recipe_versions_are_immutable_and_guarded()
    {
        using var d = new TempDir();
        var (s, _) = await Setup(d);
        var v2 = await s.PublishAsync(Make.Recipe(5, 5), 1, Make.Admin);
        Assert.Equal(2, v2.Version);
        Assert.Equal(12, (await s.LoadAsync("QFN-A", 1))!.Layout.UnitCount);
        await Assert.ThrowsAsync<UserFacingException>(() => s.PublishAsync(Make.Recipe(), 1, Make.Admin));
        await Assert.ThrowsAsync<UserFacingException>(() => s.PublishAsync(Make.Recipe(), 2, Make.Eng));
    }

    [Fact]
    public void Safe_names_do_not_collide()
    {
        Assert.NotEqual(JsonFile.SafeName("A/B"), JsonFile.SafeName("A_B"));
        Assert.Equal("_CON", JsonFile.SafeName("con"));
        Assert.DoesNotContain("..", JsonFile.SafeName("../x"));
    }
}

public sealed class MarkTests : IDisposable
{
    private readonly TempDir _d = new();
    private readonly LaserSimulator _sim = new(0, 401, 12);
    private readonly FileStore _s;
    private readonly MapService _map;
    private readonly MarkService _mark;

    public MarkTests()
    {
        Directory.CreateDirectory(Path.Combine(_d.Path, "data"));
        _s = new(Path.Combine(_d.Path, "data"));
        _map = new(_s, _s);
        _mark = Service(_sim.Port);
        _s.PublishAsync(Make.Recipe(), 0, Make.Admin).Wait();
        _map.CreateAsync("L1", "K1", _s.LoadAsync("QFN-A", null).Result!, ["S1", "S2"], Make.Db).Wait();
        _map.SaveAsync("L1", [new("S1", 2, "001", "011")], [], Make.Db).Wait();
    }

    private MarkService Service(int port) => new(_s, _s, new TcpLaserClient("127.0.0.1", port, 400), new(Path.Combine(_d.Path, "state", "l.json")), "127.0.0.1", port);
    private Task<MarkPreview> Preview(Session? s = null, int job = 401) => _mark.PreviewAsync("L1", "S1", "QFN-A", job, s ?? Make.Mark);
    private async Task<Frame> Frame() => (await _s.LoadAsync("L1"))!.GetFrame("S1");
    public void Dispose() { _sim.Dispose(); _d.Dispose(); }

    [Fact]
    public async Task Send_then_complete_restores_all_ones()
    {
        var p = await Preview();
        Assert.True(p.CanSend);
        Assert.Equal(4, p.Warnings.Count); // 四个工程都未确认
        Assert.Equal(ExecutionOutcome.Ok, (await _mark.SendAsync(p, "QFN-A", "", Make.Mark)).Outcome);
        Assert.Equal([1], _sim.Jobs[401].Select((on, i) => (on, i)).Where(x => !x.on).Select(x => x.i));
        Assert.Contains((await _mark.PreviewAsync("L1", "S2", null, 401, Make.Mark)).Blockers, b => b.Contains("S1"));

        Assert.Equal(ExecutionOutcome.Ok, (await _mark.RestoreAsync(true, Make.Mark)).Outcome);
        Assert.All(_sim.Jobs[401], Assert.True);
        Assert.Null(_mark.Pending);
        var e = Assert.Single((await Frame()).Executions);
        Assert.NotNull(e.CompletedAt);
        Assert.NotNull(e.RestoredAt);
        Assert.Equal(1, (await Frame()).ExecutedCount);
    }

    [Fact]
    public async Task Wrong_program_or_product_is_blocked()
    {
        Assert.False((await Preview(job: 999)).CanSend);
        Assert.False((await _mark.PreviewAsync("L1", "S1", "OTHER", 401, Make.Mark)).CanSend);
        var p = await Preview();
        _sim.JobNo = 999; // 预览之后程序被切换
        await Assert.ThrowsAsync<UserFacingException>(() => _mark.SendAsync(p, null, "", Make.Mark));
        Assert.DoesNotContain(_sim.Received, c => c.StartsWith("WX"));
    }

    [Fact]
    public async Task Data_changed_after_preview_is_blocked()
    {
        var p = await Preview();
        await _map.SaveAsync("L1", [new("S1", 3, "001", "012")], [], Make.Wb);
        await Assert.ThrowsAsync<UserFacingException>(() => _mark.SendAsync(p, null, "", Make.Mark));
        Assert.Empty((await Frame()).Executions);
    }

    [Fact]
    public async Task Repeat_needs_reason_and_third_needs_engineer()
    {
        for (var i = 0; i < 2; i++)
        {
            var p = await Preview();
            if (i == 1) await Assert.ThrowsAsync<UserFacingException>(() => _mark.SendAsync(p, null, "", Make.Mark));
            await _mark.SendAsync(p, null, i == 0 ? "" : "卡料", Make.Mark);
            await _mark.RestoreAsync(true, Make.Mark);
        }
        Assert.False((await Preview()).CanSend);
        Assert.True((await Preview(Make.MarkEng)).CanSend);
    }

    [Theory]
    [InlineData(SimMode.Timeout)]
    [InlineData(SimMode.Drop)]
    public async Task No_reply_is_unknown_and_must_be_restored(SimMode mode)
    {
        _sim.Mode = mode;
        var p = await Preview();
        Assert.Equal(ExecutionOutcome.Unknown, (await _mark.SendAsync(p, null, "", Make.Mark)).Outcome);
        Assert.Equal(0, (await Frame()).ExecutedCount);
        Assert.NotNull(_mark.Pending);
        Assert.NotEqual(ExecutionOutcome.Ok, (await _mark.RestoreAsync(false, Make.Mark)).Outcome);
        Assert.NotNull(_mark.Pending); // 恢复失败仍保留
        _sim.Mode = SimMode.Normal;
        await _mark.RestoreAsync(false, Make.Mark);
        Assert.Null(_mark.Pending);
        Assert.Equal(0, (await Frame()).ExecutedCount);
    }

    [Fact]
    public async Task Rejected_does_not_count_or_stay_pending()
    {
        _sim.Mode = SimMode.Error;
        Assert.Equal(ExecutionOutcome.Rejected, (await _mark.SendAsync(await Preview(), null, "", Make.Mark)).Outcome);
        Assert.Null(_mark.Pending);
        Assert.Equal(0, (await Frame()).ExecutedCount);
    }

    [Fact]
    public async Task Restore_works_with_nas_offline()
    {
        await _mark.SendAsync(await Preview(), null, "", Make.Mark);
        Directory.Move(Path.Combine(_d.Path, "data"), Path.Combine(_d.Path, "gone"));
        var r = await _mark.RestoreAsync(true, Make.Mark);
        Assert.Equal(ExecutionOutcome.Ok, r.Outcome);
        Assert.NotNull(r.RecordError);
        Assert.All(_sim.Jobs[401], Assert.True);
        Assert.Null(_mark.Pending);
    }

    [Fact]
    public async Task Nas_offline_before_send_sends_nothing()
    {
        var p = await Preview();
        Directory.Move(Path.Combine(_d.Path, "data"), Path.Combine(_d.Path, "gone"));
        await Assert.ThrowsAsync<UserFacingException>(() => _mark.SendAsync(p, null, "", Make.Mark));
        Assert.DoesNotContain(_sim.Received, c => c.StartsWith("WX"));
    }

    [Fact]
    public async Task Completion_requires_busy_before_done()
    {
        var replies = new Queue<string>(["READY", "READY", "BUSY", "READY"]);
        var w = new CompletionWatcher(new Fake(replies), "Q", "BUSY", "READY", 1);
        await w.WaitAsync(new CancellationTokenSource(2000).Token);
        Assert.Empty(replies);
    }

    private sealed class Fake(Queue<string> q) : ILaserClient
    {
        public Task<LaserReply> SendAsync(string c, CancellationToken ct = default) => Task.FromResult(new LaserReply(TransportStatus.Replied, q.Dequeue()));
    }
}

public class ConfigAndBarcodeTests
{
    [Fact]
    public void Config_round_trips_unc_path()
    {
        using var d = new TempDir();
        var f = Path.Combine(d.Path, "config.yml");
        var c = AppConfig.Load(f);
        Assert.Equal("192.168.1.20", c.Laser.Host);
        c.Storage.Path = @"\\nas\it's map";
        c.Laser.Port = 6000;
        c.Save(f);
        var r = AppConfig.Load(f);
        Assert.Equal(@"\\nas\it's map", r.Storage.Path);
        Assert.Equal(6000, r.Laser.Port);
    }

    [Theory]
    [InlineData("192.1681.20")]
    [InlineData("192.168.1.999")]
    [InlineData("")]
    public void Bad_host_is_rejected(string h) => Assert.Throws<UserFacingException>(() => new AppConfig { Laser = new() { Host = h } }.Validate());

    [Fact]
    public void Barcode_round_trips()
    {
        var t = LfBarcode.Format("SPL-001", "QFN-A", "+");
        Assert.Equal(new LfBarcode("SPL-001", "QFN-A"), LfBarcode.Parse(t + "\r\n", "+"));
        Assert.Equal(new LfBarcode("SPL-001", ""), LfBarcode.Parse("spl-001", "+"));
        Assert.Throws<UserFacingException>(() => LfBarcode.Format("A+B", "Q", "+"));
        Assert.Equal((t.Length + 2) * 11 + 13, Code128.Encode(t).Sum());
    }
}
