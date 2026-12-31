namespace OsatMark.Core.Model;

public enum NotchSide { Left, Right }
public enum PorousSide { Top, Bottom }
/// <summary>从上方俯视 LF 时，树脂面在顶部还是底部。</summary>
public enum ResinFace { Up, Down }
/// <summary>不良单元的显示形状，只影响画面。</summary>
public enum MarkShape { Fill, Triangle, Cross, Circle, Square }
public enum Corner { TopLeft, TopRight, BottomLeft, BottomRight }

/// <summary>LF 在某工程中的摆放方向（俯视）。</summary>
public sealed record Orientation(NotchSide Notch, PorousSide Porous)
{
    /// <summary>程序内部换算坐标用的固定方向，与配方设置无关。</summary>
    public static readonly Orientation Reference = new(NotchSide.Left, PorousSide.Top);

    /// <summary>
    /// 旋转 180° 时缺口边与多孔边同时反向，树脂面不变；翻面时只有一条边反向。
    /// 因此两条边已经决定了树脂面，人工填写的树脂面用于核对。
    /// </summary>
    public bool IsTurnedOver => (Notch == NotchSide.Right) != (Porous == PorousSide.Bottom);
}

/// <summary>编号规则：从哪个角开始、先沿行还是先沿列、是否蛇形。</summary>
public sealed record NumberingRule(Corner Start = Corner.TopLeft, bool AlongRowFirst = true, bool Serpentine = false, int StartNo = 1);

public sealed record LeadframeLayout
{
    public int Rows { get; init; } = 9;
    public int Cols { get; init; } = 33;
    public int RoundHoles { get; init; } = 5;
    public int SquareHoles { get; init; } = 3;
    public int Notches { get; init; } = 2;
    public int UnitCount => Rows * Cols;
}

public sealed record ProcessView
{
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public Orientation Orientation { get; init; } = Orientation.Reference;
    /// <summary>未填写时按 Mark 的树脂面推算。</summary>
    public ResinFace? Face { get; init; }
    /// <summary>该工程坐标 (X1,Y1) 所在的角，只影响坐标标注。</summary>
    public Corner AxisOrigin { get; init; } = Corner.TopLeft;
    /// <summary>打标前是否要求该工程点过“确认完成”。</summary>
    public bool Required { get; init; } = true;
}

public sealed record UnitCode
{
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>所属工程，空表示通用。</summary>
    public string Process { get; init; } = "";
    public bool IsGood { get; init; }
    public string Color { get; init; } = "#9AA3AF";
    public MarkShape Shape { get; init; } = MarkShape.Fill;
}

public sealed record Recipe
{
    /// <summary>2：编号规则改为按 Mark 视图定义。旧版程序会拒绝读取，避免按旧基准算错位置。</summary>
    public const int CurrentSchema = 2;
    public const string GoodCode = "001";

    public int Schema { get; init; } = CurrentSchema;
    public string Id { get; init; } = "";
    public int Version { get; init; }
    public string Package { get; init; } = "";
    public int Pins { get; init; }
    /// <summary>允许使用的 laser 任务编号，可多个。</summary>
    public List<int> JobNos { get; init; } = [];
    public LeadframeLayout Layout { get; init; } = new();
    /// <summary>不良单元编号，以 Mark 入料俯视图为准。</summary>
    public NumberingRule Numbering { get; init; } = new();
    public List<ProcessView> Processes { get; init; } = [];
    /// <summary>laser 单元格 No.1 起的排列，以 MARK 视图为准。</summary>
    public NumberingRule LaserOrder { get; init; } = new();
    public List<UnitCode> Codes { get; init; } = [];
    public DateTimeOffset PublishedAt { get; init; }
    public string PublishedBy { get; init; } = "";

    public ProcessView View(string process) =>
        Processes.FirstOrDefault(p => p.Key == process)
        ?? throw new UserFacingException($"配方 {Id} 未定义工程 {process} 的视图");

    private static ResinFace Opposite(ResinFace f) => f == ResinFace.Up ? ResinFace.Down : ResinFace.Up;

    /// <summary>由 Mark 的摆放推算另一方向应有的树脂面。</summary>
    public static ResinFace ExpectedFace(ProcessView mark, Orientation o)
    {
        var face = mark.Face ?? ResinFace.Up;
        return o.IsTurnedOver == mark.Orientation.IsTurnedOver ? face : Opposite(face);
    }

    public ResinFace FaceOf(ProcessView v) => v.Face ?? ExpectedFace(View(ProcessKeys.Mark), v.Orientation);

    /// <summary>
    /// 把旧格式换算为当前格式。旧编号以“缺口左、多孔边上”为准；改为以 Mark 视图为准时，
    /// 只需按同样的反向换起始角，每个实物单元的编号保持不变。
    /// </summary>
    public Recipe Upgrade()
    {
        if (Schema >= 2) return this;
        var o = View(ProcessKeys.Mark).Orientation;
        var bottom = (Numbering.Start is Corner.BottomLeft or Corner.BottomRight) ^ o.Porous == PorousSide.Bottom;
        var right = (Numbering.Start is Corner.TopRight or Corner.BottomRight) ^ o.Notch == NotchSide.Right;
        return this with
        {
            Schema = 2,
            Numbering = Numbering with { Start = bottom ? (right ? Corner.BottomRight : Corner.BottomLeft) : right ? Corner.TopRight : Corner.TopLeft },
            // 没有树脂面的更早配方，按“缺口左、多孔边上时朝上”补全。
            Processes = Processes.Select(p => p with { Face = p.Face ?? (p.Orientation.IsTurnedOver ? ResinFace.Down : ResinFace.Up) }).ToList(),
        };
    }

    /// <summary>方向与树脂面矛盾时返回说明，否则为 null。</summary>
    public string? FaceProblem(ProcessView v)
    {
        var expected = ExpectedFace(View(ProcessKeys.Mark), v.Orientation);
        return FaceOf(v) == expected ? null
            : $"与 Mark 的摆放矛盾：缺口{(v.Orientation.Notch == NotchSide.Left ? "左" : "右")}、多孔边{(v.Orientation.Porous == PorousSide.Top ? "上" : "下")}时，树脂面应朝{(expected == ResinFace.Up ? "上" : "下")}";
    }

    public UnitCode? FindCode(string code) => Codes.FirstOrDefault(c => c.Code == code);

    public static Recipe CreateDefault() => new()
    {
        Processes =
        [
            new() { Key = ProcessKeys.Db, Name = "DB" },
            new() { Key = ProcessKeys.Wb, Name = "WB" },
            new() { Key = ProcessKeys.Mold, Name = "Mold" },
            new() { Key = ProcessKeys.Plating, Name = "Plating" },
            new() { Key = ProcessKeys.Mark, Name = "Mark", Required = false },
        ],
        Codes =
        [
            new() { Code = GoodCode, Name = "良品", IsGood = true, Color = "#E8F3EC" },
            new() { Code = "011", Name = "DB 工程不良", Process = ProcessKeys.Db, Color = "#D64545" },
            new() { Code = "012", Name = "WB 工程不良", Process = ProcessKeys.Wb, Color = "#D9822B" },
            new() { Code = "013", Name = "Mold 工程不良", Process = ProcessKeys.Mold, Color = "#7E57C2" },
            new() { Code = "014", Name = "Plating 工程不良", Process = ProcessKeys.Plating, Color = "#2A78C2" },
        ],
    };

    /// <summary>返回所有配置问题；空列表表示可发布。</summary>
    public List<string> Validate(string barcodeSeparator = "+")
    {
        var e = new List<string>();
        if (string.IsNullOrWhiteSpace(Id)) e.Add("请填写品种名");
        else if (Id.Any(c => c <= ' ' || c > '~')) e.Add("品种名会印入条形码，只能使用英文、数字和半角符号，不能有空格");
        else if (Id.Contains(barcodeSeparator)) e.Add($"品种名不能包含条码分隔符 {barcodeSeparator}");
        if (string.IsNullOrWhiteSpace(Package)) e.Add("请填写外围器");
        if (Pins <= 0) e.Add("引脚数必须大于 0");
        if (Layout.Rows is < 1 or > 255 || Layout.Cols is < 1 or > 255) e.Add("行数和列数必须在 1～255 之间");
        if (JobNos.Count == 0) e.Add("请至少填写一个 laser 程序编号");
        if (JobNos.Any(j => j is < 0 or > 1999)) e.Add("laser 程序编号必须在 0～1999 之间");
        if (JobNos.Distinct().Count() != JobNos.Count) e.Add("laser 程序编号重复");
        if (Numbering.StartNo < 0) e.Add("起始编号不能为负数");
        foreach (var k in ProcessKeys.Front.Append(ProcessKeys.Mark))
            if (Processes.Count(p => p.Key == k) != 1) e.Add($"工程 {k} 必须且只能定义一次");
        if (Processes.Any(p => p.Key == ProcessKeys.Mark))
            foreach (var v in Processes) if (FaceProblem(v) is { } p) e.Add($"{v.Name}：{p}");
        if (Codes.Any(c => string.IsNullOrWhiteSpace(c.Code) || string.IsNullOrWhiteSpace(c.Name))) e.Add("代码和名称不能为空");
        if (Codes.GroupBy(c => c.Code).Any(g => g.Count() > 1)) e.Add("单元格代码重复");
        if (Codes.Count(c => c.IsGood) != 1 || FindCode(GoodCode) is not { IsGood: true }) e.Add("必须保留 001=良品，且只能有一个良品代码");
        return e;
    }
}
