using OsatMark.Core.Laser;
using OsatMark.Core.Mapping;
using OsatMark.Core.Model;
using OsatMark.Core.Storage;

namespace OsatMark.Core.Services;

/// <summary>已写入 laser、尚未恢复为全 1 的跳过设置。</summary>
public sealed record LaserDirtyState
{
    public string Host { get; init; } = "";
    public int Port { get; init; }
    public int JobNo { get; init; }
    public int Cells { get; init; }
    public string LotNo { get; init; } = "";
    public string SplNo { get; init; } = "";
    public string ExecutionId { get; init; } = "";
    public DateTimeOffset At { get; init; }
    public bool Acknowledged { get; init; }
}

/// <summary>
/// 存在本机而不是 NAS：每台电脑直连自己的 laser（IP 可能都相同），并且 NAS 断线时也必须能恢复。
/// </summary>
public sealed class LaserStateFile(string path)
{
    public LaserDirtyState? Load() => JsonFile.Read<LaserDirtyState>(path);
    public void Save(LaserDirtyState s)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        JsonFile.Write(path, s);
    }
    public void Clear() => File.Delete(path);
}

public sealed record MarkPreview(LotMap Lot, Frame Frame, Recipe Recipe, int JobNo, string Command, int SkipCount,
    List<CommandCheck> Checks, List<string> Warnings, List<string> Blockers)
{
    public bool CanSend => Blockers.Count == 0 && Checks.All(c => c.Passed);
    public bool IsRepeat => Frame.ExecutedCount > 0;
}

public sealed record SendResult(ExecutionOutcome Outcome, string Response, string? RecordError);

public sealed class MarkService(ILotRepository lots, IRecipeRepository recipes, ILaserClient laser, LaserStateFile state,
    string host, int port, string jobKeyword = "JOB")
{
    /// <summary>第几次执行起需要 ENG。</summary>
    public const int EngineerFromExecution = 3;

    public LaserDirtyState? Pending => state.Load();

    public Task<int> ReadJobAsync(CancellationToken ct = default) => laser.ReadJobAsync(ct);

    public async Task<MarkPreview> PreviewAsync(string lotNo, string spl, string? barcodeRecipe, int jobNo, Session s)
    {
        var lot = await lots.LoadAsync(lotNo) ?? throw new UserFacingException($"批次 {lotNo} 不存在");
        var frame = lot.GetFrame(spl);
        var recipe = await recipes.LoadAsync(lot.RecipeId, lot.RecipeVersion)
            ?? throw new UserFacingException($"找不到配方 {lot.RecipeId} V{lot.RecipeVersion}");

        var blockers = new List<string>();
        var warnings = new List<string>();
        if (!string.IsNullOrEmpty(barcodeRecipe) && !string.Equals(barcodeRecipe, lot.RecipeId, StringComparison.OrdinalIgnoreCase))
            blockers.Add($"条码品种 {barcodeRecipe} 与批次品种 {lot.RecipeId} 不一致");
        if (!recipe.JobNos.Contains(jobNo))
            blockers.Add($"laser 当前程序 {jobNo:0000} 不属于品种 {recipe.Id}（允许 {string.Join("、", recipe.JobNos.Select(j => j.ToString("0000")))}）");
        if (Pending is { } p)
            blockers.Add($"laser 仍保留 {p.SplNo} 的跳过设置，请先完成或恢复");

        foreach (var v in recipe.Processes.Where(v => v.Required && frame.Confirmed.All(c => c.Process != v.Key)))
            warnings.Add($"{v.Name} 工程尚未确认完成");
        if (frame.ChangedAfterExecution) warnings.Add("上次执行后不良数据又被修改");
        if (frame.ExecutedCount is var n and > 0)
        {
            var last = frame.Executions.Last(e => e.Counts);
            warnings.Add($"该 LF 已执行 {n} 次，上次 {last.At:MM-dd HH:mm}　{last.By}");
            if (n + 1 >= EngineerFromExecution && !s.IsMarkEngineer) blockers.Add($"第 {n + 1} 次执行需要 Mark ENG 操作");
        }

        var command = "";
        var skips = 0;
        List<CommandCheck> checks = [];
        try
        {
            command = LaserCommand.Skip(jobNo, LaserCommand.BuildMask(recipe, frame), jobKeyword);
            skips = frame.Defects.Count(d => !recipe.FindCode(d.Code)!.IsGood);
            checks = LaserCommand.Check(command, jobNo, recipe.Layout.UnitCount, skips);
        }
        catch (UserFacingException e) { blockers.Add(e.Message); }
        return new(lot, frame, recipe, jobNo, command, skips, checks, warnings, blockers);
    }

    public async Task<SendResult> SendAsync(MarkPreview seen, string? barcodeRecipe, string repeatReason, Session s, CancellationToken ct = default)
    {
        if (!s.CanMark) throw new UserFacingException("当前身份不能执行打标");

        // 发送前重新读取程序号和数据，确保与操作者看到的预览完全一致。
        var job = await laser.ReadJobAsync(ct);
        var now = await PreviewAsync(seen.Lot.LotNo, seen.Frame.SplNo, barcodeRecipe, job, s);
        if (now.Blockers.Count > 0) throw new UserFacingException(string.Join("\n", now.Blockers));
        if (!now.CanSend) throw new UserFacingException("命令核对未通过，禁止发送");
        if (now.Command != seen.Command) throw new UserFacingException("数据或 laser 程序已变化，请重新核对预览");
        if (now.IsRepeat && string.IsNullOrWhiteSpace(repeatReason)) throw new UserFacingException("重复执行必须选择原因");

        var id = Guid.NewGuid().ToString("N");
        var signature = now.Frame.Signature();
        // 先登记再发送：若 NAS 此时不可用，就不会产生没有履历的打标。
        await lots.UpdateAsync(now.Lot.LotNo, lot =>
        {
            var f = lot.GetFrame(now.Frame.SplNo);
            if (f.Signature() != signature || f.ExecutedCount != now.Frame.ExecutedCount) throw new UserFacingException("数据刚被他人更新，请重新核对预览");
            f.Executions.Add(new Execution
            {
                Id = id, At = DateTimeOffset.Now, Role = Session.RoleName(s.Role), By = MapService.Who(s), Station = s.Station, JobNo = job,
                Command = now.Command, SkipCount = now.SkipCount, DefectSignature = signature, RepeatReason = repeatReason,
            });
            return true;
        });

        var dirty = new LaserDirtyState
        {
            Host = host, Port = port, JobNo = job, Cells = now.Recipe.Layout.UnitCount,
            LotNo = now.Lot.LotNo, SplNo = now.Frame.SplNo, ExecutionId = id, At = DateTimeOffset.Now,
        };
        state.Save(dirty);
        var reply = await laser.SendAsync(now.Command, CancellationToken.None);
        var outcome = reply.Status switch
        {
            TransportStatus.NotSent => ExecutionOutcome.NotSent,
            TransportStatus.NoReply => ExecutionOutcome.Unknown,
            _ => LaserCommand.IsWriteOk(reply.Text) ? ExecutionOutcome.Ok : ExecutionOutcome.Rejected,
        };
        if (outcome is ExecutionOutcome.NotSent or ExecutionOutcome.Rejected) state.Clear();
        else if (outcome == ExecutionOutcome.Ok) state.Save(dirty with { Acknowledged = true });

        var error = await TryRecord(dirty, s, OutcomeName(outcome), reply.Text, e => { e.Outcome = outcome; e.Response = reply.Text; });
        return new(outcome, reply.Text, error);
    }

    /// <summary>把 laser 任务的全部单元恢复为 1。completed 表示操作者确认本次打标已完成。</summary>
    public async Task<SendResult> RestoreAsync(bool completed, Session s)
    {
        if (!s.CanMark) throw new UserFacingException("当前身份不能操作 laser");
        var p = Pending ?? throw new UserFacingException("没有需要恢复的跳过设置");
        if (p.Host != host || p.Port != port)
            throw new UserFacingException($"待恢复的 laser 是 {p.Host}:{p.Port}，与当前设置不同，请先改回地址");
        var reply = await laser.SendAsync(LaserCommand.RestoreAll(p.JobNo, p.Cells, jobKeyword), CancellationToken.None);
        var ok = reply.Status == TransportStatus.Replied && LaserCommand.IsWriteOk(reply.Text);
        if (ok) state.Clear();
        var now = DateTimeOffset.Now;
        var error = await TryRecord(p, s, ok ? (completed ? "打标完成并恢复全部为 1" : "中止并恢复全部为 1") : "恢复失败", reply.Text, e =>
        {
            if (completed) e.CompletedAt ??= now;
            if (ok)
            {
                // OK 的回写曾失败时，用本机状态补正；否则保持“未知”，不当作成功。
                if (e.Outcome == ExecutionOutcome.Pending) e.Outcome = p.Acknowledged ? ExecutionOutcome.Ok : ExecutionOutcome.Unknown;
                e.RestoredAt = now;
            }
        });
        return new(ok ? ExecutionOutcome.Ok : reply.Status == TransportStatus.Replied ? ExecutionOutcome.Rejected
            : reply.Status == TransportStatus.NotSent ? ExecutionOutcome.NotSent : ExecutionOutcome.Unknown, reply.Text, error);
    }

    private async Task<string?> TryRecord(LaserDirtyState d, Session s, string action, string response, Action<Execution> change)
    {
        try
        {
            await lots.UpdateAsync(d.LotNo, lot =>
            {
                var e = lot.GetFrame(d.SplNo).Executions.First(x => x.Id == d.ExecutionId);
                change(e);
                lot.History.Add(HistoryEntry.Create(s, action, d.SplNo,
                    $"程序 {d.JobNo:0000}，跳过 {e.SkipCount}，返回 {response}" + (e.RepeatReason == "" ? "" : $"，重复原因：{e.RepeatReason}")));
                return true;
            });
            return null;
        }
        catch (UserFacingException e) { return e.Message; }
    }

    public static string OutcomeName(ExecutionOutcome o) => o switch
    {
        ExecutionOutcome.Ok => "发送成功",
        ExecutionOutcome.Rejected => "laser 拒绝",
        ExecutionOutcome.Unknown => "结果未知",
        ExecutionOutcome.NotSent => "未发送",
        _ => "已登记",
    };
}

/// <summary>
/// 完工信号：手册到位后在 yml 填写查询命令和正则即可启用。必须先看到“进行中”，再看到“完成”，
/// 避免在尚未开始打标时就误判为完成。
/// </summary>
public sealed class CompletionWatcher(ILaserClient laser, string query, string busyPattern, string donePattern, int intervalMs)
{
    public bool Enabled => query != "" && busyPattern != "" && donePattern != "";

    public async Task WaitAsync(CancellationToken ct)
    {
        var busy = false;
        while (true)
        {
            var r = await laser.SendAsync(query, ct);
            ct.ThrowIfCancellationRequested();
            if (r.Status == TransportStatus.Replied)
            {
                if (System.Text.RegularExpressions.Regex.IsMatch(r.Text, busyPattern)) busy = true;
                else if (busy && System.Text.RegularExpressions.Regex.IsMatch(r.Text, donePattern)) return;
            }
            await Task.Delay(intervalMs, ct);
        }
    }
}
