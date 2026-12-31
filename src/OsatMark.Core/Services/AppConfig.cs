using System.Text;
using OsatMark.Core.Model;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace OsatMark.Core.Services;

public sealed class StorageConfig { public string Type { get; set; } = "file"; public string Path { get; set; } = "./data"; }
public sealed class CompletionConfig
{
    public string Query { get; set; } = "";
    public string BusyPattern { get; set; } = "";
    public string DonePattern { get; set; } = "";
    public int IntervalMs { get; set; } = 500;
}
public sealed class LaserConfig
{
    public string Host { get; set; } = "192.168.1.20";
    public int Port { get; set; } = 50001;
    public int TimeoutMs { get; set; } = 3000;
    public string JobKeyword { get; set; } = "JOB";
    public CompletionConfig Completion { get; set; } = new();
}
public sealed class ScannerConfig { public string Mode { get; set; } = "keyboard"; public string Port { get; set; } = "COM3"; public int BaudRate { get; set; } = 9600; }

/// <summary>exe 同目录的 config.yml，只保存本机设置。</summary>
public sealed class AppConfig
{
    public int Schema { get; set; } = 1;
    public StorageConfig Storage { get; set; } = new();
    public LaserConfig Laser { get; set; } = new();
    public ScannerConfig Scanner { get; set; } = new();
    public string BarcodeSeparator { get; set; } = "+";

    public static AppConfig Load(string file)
    {
        if (!File.Exists(file)) { var c = new AppConfig(); c.Save(file); return c; }
        try
        {
            var c = new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).IgnoreUnmatchedProperties().Build()
                .Deserialize<AppConfig>(File.ReadAllText(file)) ?? new AppConfig();
            c.Validate();
            return c;
        }
        catch (YamlException e) { throw new UserFacingException($"config.yml 第 {e.Start.Line} 行格式错误，请修正后重新启动", e); }
    }

    public void Validate()
    {
        if (Schema > 1) throw new UserFacingException("config.yml 由更新版本的软件创建，请升级程序");
        if (Storage.Type != "file") throw new UserFacingException($"暂不支持的数据类型：{Storage.Type}（当前仅支持 file）");
        if (string.IsNullOrWhiteSpace(Storage.Path)) throw new UserFacingException("数据目录不能为空");
        if (string.IsNullOrWhiteSpace(Laser.Host) || Uri.CheckHostName(Laser.Host) == UriHostNameType.Unknown
            || Laser.Host.All(c => char.IsDigit(c) || c == '.') && !(Laser.Host.Split('.').Length == 4 && System.Net.IPAddress.TryParse(Laser.Host, out _)))
            throw new UserFacingException($"laser 地址无效：{Laser.Host}");
        if (Laser.Port is < 1 or > 65535) throw new UserFacingException("laser 端口必须在 1～65535 之间");
        if (Laser.TimeoutMs is < 200 or > 60000) throw new UserFacingException("超时时间必须在 200～60000 毫秒之间");
        if (Laser.JobKeyword is not ("JOB" or "JobNo")) throw new UserFacingException("jobKeyword 只能是 JOB 或 JobNo");
        if (Laser.Completion.IntervalMs < 100) throw new UserFacingException("完工查询间隔不能小于 100 毫秒");
        if (Scanner.Mode is not ("keyboard" or "serial")) throw new UserFacingException("scanner.mode 只能是 keyboard 或 serial");
        if (BarcodeSeparator.Length != 1 || BarcodeSeparator[0] is <= ' ' or > '~') throw new UserFacingException("条码分隔符必须是一个半角符号");
    }

    public void Save(string file)
    {
        Validate();
        static string Q(string s) => "'" + s.Replace("'", "''") + "'";
        var yml = $"""
            # OSAT Mark 管理程序 - 本机设置（品种配方在数据目录中，多台电脑共用）
            schema: {Schema}

            storage:
              type: file              # 目前仅支持 file；mariadb 为预留
              path: {Q(Storage.Path)}  # 相对路径以 exe 所在目录为准；NAS 示例 '\\nas\markmap'

            laser:
              host: {Q(Laser.Host)}
              port: {Laser.Port}
              timeoutMs: {Laser.TimeoutMs}
              jobKeyword: {Laser.JobKeyword}         # 手册写法为 JOB
              completion:             # 完工信号，三项都填写才启用，否则由 OP 手动确认
                query: {Q(Laser.Completion.Query)}
                busyPattern: {Q(Laser.Completion.BusyPattern)}
                donePattern: {Q(Laser.Completion.DonePattern)}
                intervalMs: {Laser.Completion.IntervalMs}

            scanner:
              mode: {Scanner.Mode}          # keyboard=键盘模式  serial=虚拟串口
              port: {Q(Scanner.Port)}
              baudRate: {Scanner.BaudRate}

            barcodeSeparator: {Q(BarcodeSeparator)}   # LF 条码：SPL No + 分隔符 + 品种
            """;
        var temp = file + ".tmp";
        File.WriteAllText(temp, yml + "\n", new UTF8Encoding(false));
        File.Move(temp, file, true);
    }
}
