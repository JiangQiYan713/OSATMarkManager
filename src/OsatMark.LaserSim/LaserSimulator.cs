using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace OsatMark.LaserSim;

public enum SimMode { Normal, Error, Timeout, Drop }

/// <summary>按现有资料模拟 MD-X 的 JobNo 和 MatrixCellEnable，用于离线测试。</summary>
public sealed class LaserSimulator : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    public int JobNo { get; set; }
    public SimMode Mode { get; set; }
    /// <summary>只影响写命令，读程序号照常应答。</summary>
    public bool FaultWritesOnly { get; set; } = true;
    public Dictionary<int, bool[]> Jobs { get; } = [];
    public List<string> Received { get; } = [];
    public Action<string>? Log { get; set; }
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public LaserSimulator(int port, int job, int cells, bool loopbackOnly = true)
    {
        JobNo = job;
        Jobs[job] = Enumerable.Repeat(true, cells).ToArray();
        _listener = new(loopbackOnly ? IPAddress.Loopback : IPAddress.Any, port);
        _listener.Start();
        _ = AcceptAsync();
    }

    private async Task AcceptAsync()
    {
        try { while (true) _ = ServeAsync(await _listener.AcceptTcpClientAsync(_cts.Token)); }
        catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using var _ = client;
        try
        {
            var stream = client.GetStream();
            var buffer = new byte[4096];
            var text = "";
            while (await stream.ReadAsync(buffer, _cts.Token) is var n and > 0)
            {
                text += Encoding.ASCII.GetString(buffer, 0, n);
                for (int i; (i = text.IndexOf('\r')) >= 0; text = text[(i + 1)..])
                {
                    var cmd = text[..i].Trim();
                    lock (Received) Received.Add(cmd);
                    Log?.Invoke("<- " + cmd);
                    var fault = Mode != SimMode.Normal && (!FaultWritesOnly || cmd.StartsWith("WX"));
                    var reply = fault && Mode == SimMode.Error ? "WX,NG,S999" : Handle(cmd);
                    if (fault && Mode == SimMode.Drop) return;
                    if (fault && Mode == SimMode.Timeout) continue;
                    Log?.Invoke("-> " + reply);
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(reply + "\r"), _cts.Token);
                }
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException) { }
    }

    private string Handle(string cmd)
    {
        if (cmd == "RX,JobNo") return $"RX,OK,{JobNo:0000}";
        var m = Regex.Match(cmd, @"^WX,JOB=(\d+),CEL=(\d+),MatrixCellEnable=([012]),([01]+)$");
        if (!m.Success) return "WX,NG,S001"; // 错误码为模拟值，真实格式以说明书为准
        if (!Jobs.TryGetValue(int.Parse(m.Groups[1].Value), out var cells)) return "WX,NG,S021";
        var start = int.Parse(m.Groups[2].Value) - 1;
        var mask = m.Groups[4].Value;
        if (start < 0 || start + mask.Length > cells.Length) return "WX,NG,S002";
        if (m.Groups[3].Value != "2") Array.Fill(cells, m.Groups[3].Value == "1");
        for (var i = 0; i < mask.Length; i++) cells[start + i] = mask[i] == '1';
        return "WX,OK";
    }

    public void Dispose() { _cts.Cancel(); _listener.Stop(); }
}
