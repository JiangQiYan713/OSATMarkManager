using System.Net;
using System.Text;
using OsatMark.Core.Model;
using OsatMark.Core.Storage;

namespace OsatMark.Core.Services;

public sealed record LfBarcode(string SplNo, string RecipeId)
{
    public static string Format(string spl, string recipe, string sep)
    {
        if (spl.Contains(sep)) throw new UserFacingException($"SPL No {spl} 含有条码分隔符 {sep}，无法生成条码");
        if (spl.Any(c => c <= ' ' || c > '~')) throw new UserFacingException($"SPL No {spl} 含有条码不支持的字符");
        return spl + sep + recipe;
    }

    public static LfBarcode Parse(string text, string sep)
    {
        text = text.Trim();
        var i = text.IndexOf(sep, StringComparison.Ordinal);
        return i < 0 ? new(JsonFile.Normalize(text), "") : new(JsonFile.Normalize(text[..i]), text[(i + 1)..].Trim());
    }
}

public static class Code128
{
    private static readonly string[] Patterns = ("212222 222122 222221 121223 121322 131222 122213 122312 132212 221213 221312 231212 112232 122132 122231 113222 123122 123221 223211 221132 221231 " +
        "213212 223112 312131 311222 321122 321221 312212 322112 322211 212123 212321 232121 111323 131123 131321 112313 132113 132311 211313 231113 231311 112133 112331 132131 " +
        "113123 113321 133121 313121 211331 231131 213113 213311 213131 311123 311321 331121 312113 312311 332111 314111 221411 431111 111224 111422 121124 121421 141122 141221 " +
        "112214 112412 122114 122411 142112 142211 241211 221114 413111 241112 134111 111242 121142 121241 114212 124112 124211 411212 421112 421211 212141 214121 412121 111143 " +
        "111341 131141 114113 114311 411113 411311 113141 114131 311141 411131 211412 211214 211232 2331112").Split(' ');

    /// <summary>Code 128 B，返回条/空交替的模块宽度。</summary>
    public static int[] Encode(string text)
    {
        if (text.Any(c => c is < ' ' or > '~')) throw new UserFacingException("条码只能包含半角字符");
        var codes = new List<int> { 104 };
        codes.AddRange(text.Select(c => c - 32));
        codes.Add((104 + text.Select((c, i) => (c - 32) * (i + 1)).Sum()) % 103);
        codes.Add(106);
        return codes.SelectMany(c => Patterns[c].Select(d => d - '0')).ToArray();
    }

    public static string ToSvg(string text)
    {
        var widths = Encode(text);
        var x = 10;
        var sb = new StringBuilder();
        for (var i = 0; i < widths.Length; i++)
        {
            if (i % 2 == 0) sb.Append($"<rect x='{x}' width='{widths[i]}' height='40'/>");
            x += widths[i];
        }
        return $"<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 {x + 10} 40' preserveAspectRatio='none' shape-rendering='crispEdges'>{sb}</svg>";
    }
}

public static class LabelSheet
{
    /// <summary>生成可用浏览器打印的 A4 条码页。</summary>
    public static string Html(LotMap lot, string sep)
    {
        static string H(string s) => WebUtility.HtmlEncode(s);
        var labels = string.Concat(lot.Frames.Select(f =>
        {
            var t = LfBarcode.Format(f.SplNo, lot.RecipeId, sep);
            return $"<div class='l'><b>{H(f.SplNo)}</b><span>{H(lot.RecipeId)}</span>{Code128.ToSvg(t)}<small>{H(t)}　Lot {H(lot.LotNo)}</small></div>";
        }));
        return $$"""
            <!doctype html><html lang="zh"><meta charset="utf-8"><title>{{H(lot.LotNo)}} LF 条码</title>
            <style>
            @page{size:A4;margin:10mm} body{font-family:"Microsoft YaHei",sans-serif;margin:0;color:#000;background:#fff}
            main{display:grid;grid-template-columns:repeat(2,1fr);gap:5mm} .l{border:1px dashed #999;padding:3mm;break-inside:avoid;display:grid;grid-template-columns:1fr auto;gap:1mm 3mm}
            b{font-size:14pt} span{font-size:10pt;align-self:center} svg{grid-column:1/-1;width:100%;height:14mm} small{grid-column:1/-1;font-size:8pt;text-align:center}
            button{margin:4mm;padding:3mm 8mm;font-size:12pt} @media print{button{display:none} }
            </style><button onclick="print()">打印</button><main>{{labels}}</main></html>
            """;
    }
}

public static class HistoryCsv
{
    public static string Build(LotMap lot)
    {
        // 以 = + - @ 开头的内容会被 Excel 当作公式，前面补单引号。
        static string C(string s) => "\"" + (s.Length > 0 && "=+-@".Contains(s[0]) ? "'" : "") + s.Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder("\uFEFF时间,身份,工程,人员,电脑,动作,SPL No,说明,单元变化\r\n");
        foreach (var h in lot.History)
            sb.AppendJoin(',', new[] { h.At.ToString("yyyy-MM-dd HH:mm:ss"), h.Role, h.Process, h.By, h.Station, h.Action, h.SplNo, h.Detail,
                string.Join("; ", h.Changes.Select(c => $"{c.Unit}:{c.From}→{c.To}")) }.Select(C)).Append("\r\n");
        return sb.ToString();
    }
}
