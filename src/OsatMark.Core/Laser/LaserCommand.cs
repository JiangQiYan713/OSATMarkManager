using System.Text.RegularExpressions;
using OsatMark.Core.Mapping;
using OsatMark.Core.Model;

namespace OsatMark.Core.Laser;

public sealed record CommandCheck(string Name, bool Passed, string Detail);

/// <summary>
/// 基恩士 MD-X 命令。MatrixCellEnable=A,BBB…：A=0 先全部关闭，A=1 先全部打开，再按 B 逐格设置（1=刻印，0=不刻印）。
/// 始终从单元 No.1 开始并写满全部单元，便于核对长度。
/// </summary>
public static partial class LaserCommand
{
    public const string ReadJob = "RX,JobNo";

    public static string BuildMask(Recipe recipe, Frame frame)
    {
        var map = new UnitMap(recipe);
        var codes = new Dictionary<int, string>();
        foreach (var d in frame.Defects)
        {
            if (!map.Contains(d.Unit)) throw new UserFacingException($"不良单元 {d.Unit} 超出配方范围，禁止发送");
            if (recipe.FindCode(d.Code) is null) throw new UserFacingException($"单元 {d.Unit} 的代码 {d.Code} 未知，请工程师确认后再发送");
            if (!codes.TryAdd(d.Unit, d.Code)) throw new UserFacingException($"单元 {d.Unit} 存在重复记录，禁止发送");
        }
        return string.Concat(map.UnitsInLaserOrder().Select(u =>
            codes.TryGetValue(u, out var c) && !recipe.FindCode(c)!.IsGood ? '0' : '1'));
    }

    public static string Skip(int job, string mask, string jobKeyword = "JOB") => Build(job, 0, mask, jobKeyword);

    public static string RestoreAll(int job, int cells, string jobKeyword = "JOB") => Build(job, 1, new string('1', cells), jobKeyword);

    private static string Build(int job, int reset, string mask, string keyword) =>
        $"WX,{keyword}={job:0000},CEL=00001,MatrixCellEnable={reset},{mask}";

    /// <summary>对最终要发送的文本重新解析核对，不信任生成过程。</summary>
    public static List<CommandCheck> Check(string command, int job, int cells, int skips)
    {
        var m = SkipRegex().Match(command);
        if (!m.Success) return [new("命令格式", false, "无法识别")];
        var mask = m.Groups["mask"].Value;
        var zeros = mask.Count(c => c == '0');
        return
        [
            new("命令格式", true, "MatrixCellEnable"),
            new("程序编号", int.Parse(m.Groups["job"].Value) == job, m.Groups["job"].Value),
            new("起始单元", m.Groups["cel"].Value == "00001", "CEL=" + m.Groups["cel"].Value),
            new("数字个数 = 单元数", mask.Length == cells, $"{mask.Length} / {cells}"),
            new("0 的个数 = 不良数", zeros == skips, $"{zeros} / {skips}"),
        ];
    }

    public static bool IsWriteOk(string response) => response.Trim() == "WX,OK";

    public static int ParseJob(string response)
    {
        var m = JobRegex().Match(response.Trim());
        return m.Success ? int.Parse(m.Groups[1].Value)
            : throw new UserFacingException($"laser 返回了无法识别的程序编号应答：{response.Trim()}");
    }

    public static string Explain(string response) =>
        response.Contains("S021") ? "S021：任务编号未登记" : "laser 返回错误，请查看设备画面与说明书";

    [GeneratedRegex(@"^WX,(?:JOB|JobNo)=(?<job>\d{4}),CEL=(?<cel>\d{5}),MatrixCellEnable=[01],(?<mask>[01]+)$")]
    private static partial Regex SkipRegex();
    [GeneratedRegex(@"^RX,OK,(\d{1,4})$")]
    private static partial Regex JobRegex();
}
