using System.Net.Sockets;
using System.Text;
using OsatMark.Core.Model;

namespace OsatMark.Core.Laser;

public enum TransportStatus { Replied, NotSent, NoReply }
public sealed record LaserReply(TransportStatus Status, string Text);

public interface ILaserClient
{
    Task<LaserReply> SendAsync(string command, CancellationToken ct = default);
}

/// <summary>
/// 每条命令使用独立连接，因此上一条命令迟到的应答不会被误认为本次应答。
/// </summary>
public sealed class TcpLaserClient(string host, int port, int timeoutMs, Action<string, string>? log = null) : ILaserClient
{
    public async Task<LaserReply> SendAsync(string command, CancellationToken ct = default)
    {
        using var tcp = new TcpClient { NoDelay = true };
        try
        {
            using var c = CancellationTokenSource.CreateLinkedTokenSource(ct);
            c.CancelAfter(timeoutMs);
            await tcp.ConnectAsync(host, port, c.Token);
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException or ArgumentException)
        {
            log?.Invoke("ERR", $"无法连接 {host}:{port}");
            return new(TransportStatus.NotSent, $"无法连接 laser {host}:{port}");
        }

        // 从这里起即使失败，命令也可能已经到达 laser。
        try
        {
            using var c = CancellationTokenSource.CreateLinkedTokenSource(ct);
            c.CancelAfter(timeoutMs);
            var stream = tcp.GetStream();
            log?.Invoke("TX", command);
            await stream.WriteAsync(Encoding.ASCII.GetBytes(command + "\r"), c.Token);
            var buffer = new byte[1024];
            var text = new StringBuilder();
            while (true)
            {
                var n = await stream.ReadAsync(buffer, c.Token);
                if (n == 0) break;
                text.Append(Encoding.ASCII.GetString(buffer, 0, n));
                var s = text.ToString();
                var end = s.IndexOf('\r');
                if (end < 0) continue;
                var line = s[..end].Trim();
                log?.Invoke("RX", line);
                return new(TransportStatus.Replied, line);
            }
            log?.Invoke("ERR", $"连接被关闭，应答不完整：{text}");
            return new(TransportStatus.NoReply, "连接被关闭，未收到完整应答");
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException)
        {
            log?.Invoke("ERR", "等待应答超时或连接中断");
            return new(TransportStatus.NoReply, "等待应答超时或连接中断");
        }
    }
}

public static class LaserClientExtensions
{
    public static async Task<int> ReadJobAsync(this ILaserClient client, CancellationToken ct = default)
    {
        var r = await client.SendAsync(LaserCommand.ReadJob, ct);
        return r.Status == TransportStatus.Replied ? LaserCommand.ParseJob(r.Text) : throw new UserFacingException(r.Text);
    }
}
