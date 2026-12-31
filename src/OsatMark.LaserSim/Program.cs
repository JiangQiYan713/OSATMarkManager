using OsatMark.LaserSim;

// LaserSim [端口=50001] [程序号=401] [单元数=297]
var port = args.Length > 0 ? int.Parse(args[0]) : 50001;
var job = args.Length > 1 ? int.Parse(args[1]) : 401;
var cells = args.Length > 2 ? int.Parse(args[2]) : 297;
Console.OutputEncoding = System.Text.Encoding.UTF8;
using var sim = new LaserSimulator(port, job, cells) { Log = Console.WriteLine };
Console.WriteLine($"laser 模拟器：127.0.0.1:{port}，程序 {job:0000}，{cells} 单元");
Console.WriteLine("输入 n=正常  e=报错  t=超时  d=断线  s=查看跳过单元  j 数字=切换程序  q=退出");
while (Console.ReadLine() is { } line && line != "q")
{
    if (line.StartsWith("j ") && int.TryParse(line[2..], out var j))
    {
        sim.JobNo = j;
        sim.Jobs.TryAdd(j, Enumerable.Repeat(true, cells).ToArray());
    }
    else if (line == "s") Console.WriteLine("跳过：" + string.Join(",", sim.Jobs[sim.JobNo].Select((on, i) => (on, i)).Where(x => !x.on).Select(x => x.i + 1)));
    else sim.Mode = line switch { "e" => SimMode.Error, "t" => SimMode.Timeout, "d" => SimMode.Drop, _ => SimMode.Normal };
    Console.WriteLine($"程序 {sim.JobNo:0000}，模式 {sim.Mode}");
}
