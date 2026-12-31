using System.Collections.Concurrent;
using System.IO.Ports;
using System.Text;
using Avalonia.Threading;
using OsatMark.App.ViewModels;
using OsatMark.Core.Laser;
using OsatMark.Core.Model;
using OsatMark.Core.Services;
using OsatMark.Core.Storage;

namespace OsatMark.App;

/// <summary>程序的组装点：读取配置并创建各服务。更换数据库或登录方式时只改这里。</summary>
public sealed class AppServices : IDisposable
{
    private SerialPort? _serial;

    public AppServices(string home)
    {
        Home = home;
        ConfigFile = Path.Combine(home, "config.yml");
        Config = AppConfig.Load(ConfigFile);
        Apply();
    }

    public static string DefaultHome =>
        Environment.GetEnvironmentVariable("OSATMARK_HOME") is { Length: > 0 } h ? h : Path.GetDirectoryName(Environment.ProcessPath)!;

    public string Home { get; }
    public string ConfigFile { get; }
    public AppConfig Config { get; private set; }
    public IAuthService Auth { get; } = new RoleSelectAuthService();
    public DialogViewModel Dialog { get; } = new();
    public LaserLog Log { get; private set; } = null!;
    public FileStore Store { get; private set; } = null!;
    public MapService Maps { get; private set; } = null!;
    public MarkService Marks { get; private set; } = null!;
    public ILaserClient Laser { get; private set; } = null!;
    public ILotResolver Resolver => Store;
    public LaserStateFile LaserState { get; private set; } = null!;
    public event Action<string>? Scanned;

    public string DataPath => ResolvePath(Config.Storage.Path);

    /// <summary>相对路径以 exe 目录为准。</summary>
    public string ResolvePath(string path) => Path.GetFullPath(path, Home);

    public static bool IsRelative(string path) => !Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\");

    public void Save(AppConfig c)
    {
        c.Save(ConfigFile);
        Config = c;
        Apply();
    }

    private void Apply()
    {
        // 只有默认的本地目录会自动建立；NAS 路径不存在时必须报错，不能悄悄生成空目录。
        if (IsRelative(Config.Storage.Path)) Directory.CreateDirectory(DataPath);
        Store = new FileStore(DataPath);
        Maps = new MapService(Store, Store);
        Log ??= new LaserLog(Path.Combine(Home, "logs"));
        LaserState = new LaserStateFile(Path.Combine(Home, "state", "laser.json"));
        var l = Config.Laser;
        Laser = new TcpLaserClient(l.Host, l.Port, l.TimeoutMs, Log.Add);
        Marks = new MarkService(Store, Store, Laser, LaserState, l.Host, l.Port, l.JobKeyword);
        OpenScanner();
    }

    public string? ScannerError { get; private set; }

    private void OpenScanner()
    {
        _serial?.Dispose();
        _serial = null;
        ScannerError = null;
        if (Config.Scanner.Mode != "serial") return;
        try
        {
            var port = new SerialPort(Config.Scanner.Port, Config.Scanner.BaudRate);
            var text = new StringBuilder();
            port.DataReceived += (_, _) =>
            {
                try
                {
                    foreach (var c in port.ReadExisting())
                    {
                        if (c is not ('\r' or '\n')) { text.Append(c); continue; }
                        var s = text.ToString().Trim();
                        text.Clear();
                        if (s != "") Dispatcher.UIThread.Post(() => RaiseScan(s));
                    }
                }
                catch (Exception e) when (e is IOException or InvalidOperationException) { }
            };
            port.Open();
            _serial = port;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or PlatformNotSupportedException)
        {
            ScannerError = $"扫码枪串口 {Config.Scanner.Port} 打开失败";
        }
    }

    public void RaiseScan(string text) => Scanned?.Invoke(text);

    public void Dispose() => _serial?.Dispose();
}

/// <summary>laser 收发日志：界面保留最近 300 行，同时按天写入本机文件。</summary>
public sealed class LaserLog(string dir)
{
    private readonly ConcurrentQueue<string> _lines = new();
    private readonly Lock _file = new();
    public event Action? Changed;
    public IEnumerable<string> Lines => _lines.Reverse();

    public void Add(string kind, string text)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff}  {kind,-3}  {text}";
        _lines.Enqueue(line);
        while (_lines.Count > 300) _lines.TryDequeue(out _);
        try
        {
            lock (_file)
            {
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, $"laser-{DateTime.Now:yyyyMMdd}.log"), line + Environment.NewLine);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // 日志失败不能影响打标
        Changed?.Invoke();
    }
}
