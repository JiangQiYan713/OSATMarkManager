using Avalonia;
using Avalonia.Media;

namespace OsatMark.App;

/// <summary>
/// 启动时从已安装字体中选定一个。不使用“字体 A, 字体 B……”的回退列表：
/// 列表前面的字体不存在时，字体匹配可能长时间占满 CPU，导致窗口迟迟不出现。
/// </summary>
internal static class Fonts
{
    public static void Apply(Application app)
    {
        var installed = FontManager.Current.SystemFonts.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        app.Resources["UiFont"] = Pick(installed, "Microsoft YaHei UI", "Microsoft YaHei", "Noto Sans CJK SC", "WenQuanYi Zen Hei");
        app.Resources["MonoFont"] = Pick(installed, "Consolas", "DejaVu Sans Mono", "Courier New");
    }

    private static FontFamily Pick(HashSet<string> installed, params string[] names) =>
        names.FirstOrDefault(installed.Contains) is { } n ? new FontFamily(n) : FontFamily.Default;
}
