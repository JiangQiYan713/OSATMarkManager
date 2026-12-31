using System.Security.Cryptography;
using System.Text;

namespace OsatMark.Core.Model;

public sealed record Defect
{
    public int Unit { get; init; }
    public string Code { get; init; } = "";
    public string Process { get; init; } = "";
    public DateTimeOffset At { get; init; }
    public string By { get; init; } = "";
}

public sealed record Confirmation(string Process, DateTimeOffset At, string By);

public enum ExecutionOutcome
{
    /// <summary>已登记，尚未得到结果（程序中途退出时会停留在此）。</summary>
    Pending,
    Ok,
    Rejected,
    /// <summary>命令已发出但没有收到完整应答。</summary>
    Unknown,
    NotSent,
}

public sealed record Execution
{
    public string Id { get; init; } = "";
    public DateTimeOffset At { get; init; }
    public string Role { get; init; } = "";
    public string By { get; init; } = "";
    public string Station { get; init; } = "";
    public int JobNo { get; init; }
    public string Command { get; init; } = "";
    public string Response { get; set; } = "";
    public ExecutionOutcome Outcome { get; set; }
    public int SkipCount { get; init; }
    public string DefectSignature { get; init; } = "";
    public string RepeatReason { get; init; } = "";
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset? RestoredAt { get; set; }

    /// <summary>应答 OK，或结果未知/未回写但操作者确认已打标，才计入执行次数。</summary>
    public bool Counts => Outcome == ExecutionOutcome.Ok
        || (Outcome is ExecutionOutcome.Unknown or ExecutionOutcome.Pending && CompletedAt != null);
}

/// <summary>一条 LF。</summary>
public sealed record Frame
{
    public string SplNo { get; init; } = "";
    public List<Defect> Defects { get; init; } = [];
    public List<Confirmation> Confirmed { get; init; } = [];
    public List<Execution> Executions { get; init; } = [];

    public string CodeOf(int unit) => Defects.FirstOrDefault(d => d.Unit == unit)?.Code ?? Recipe.GoodCode;
    public int ExecutedCount => Executions.Count(e => e.Counts);

    public string Signature()
    {
        var s = string.Join(";", Defects.OrderBy(d => d.Unit).Select(d => $"{d.Unit}:{d.Code}"));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..16];
    }

    public bool ChangedAfterExecution =>
        Executions.LastOrDefault(e => e.Counts) is { } last && last.DefectSignature != Signature();
}

public sealed record UnitDelta(int Unit, string From, string To);

public sealed record HistoryEntry
{
    public DateTimeOffset At { get; init; }
    public string Role { get; init; } = "";
    public string Process { get; init; } = "";
    public string By { get; init; } = "";
    public string Station { get; init; } = "";
    public string Action { get; init; } = "";
    public string SplNo { get; init; } = "";
    public string Detail { get; init; } = "";
    public List<UnitDelta> Changes { get; init; } = [];

    public static HistoryEntry Create(Session s, string action, string spl = "", string detail = "", List<UnitDelta>? changes = null) => new()
    {
        At = DateTimeOffset.Now, Role = Session.RoleName(s.Role), Process = s.Process, By = s.OperatorId, Station = s.Station,
        Action = action, SplNo = spl, Detail = detail, Changes = changes ?? [],
    };
}

/// <summary>一个 lot 的完整数据。履历与数据同文件原子保存，两者不会脱节。</summary>
public sealed record LotMap
{
    public const int CurrentSchema = 1;
    public int Schema { get; init; } = CurrentSchema;
    public int Revision { get; set; }
    public string LotNo { get; init; } = "";
    public string KeyNo { get; init; } = "";
    public string Package { get; init; } = "";
    public int Pins { get; init; }
    public string RecipeId { get; init; } = "";
    public int RecipeVersion { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public List<Frame> Frames { get; init; } = [];
    public List<HistoryEntry> History { get; init; } = [];

    public Frame? FindFrame(string spl) =>
        Frames.FirstOrDefault(f => string.Equals(f.SplNo, spl, StringComparison.OrdinalIgnoreCase));
    public Frame GetFrame(string spl) => FindFrame(spl) ?? throw new UserFacingException($"批次 {LotNo} 中没有 SPL No {spl}");
}
