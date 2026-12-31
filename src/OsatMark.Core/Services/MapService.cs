using OsatMark.Core.Mapping;
using OsatMark.Core.Model;
using OsatMark.Core.Storage;

namespace OsatMark.Core.Services;

/// <summary>一次未保存的修改。From 是操作者看到的原值，用来判断是否与他人冲突。</summary>
public sealed record UnitEdit(string SplNo, int Unit, string From, string To);
public sealed record ConfirmEdit(string SplNo, bool Confirmed);
public sealed record EditConflict(string SplNo, int Unit, string Mine, string Theirs);
public sealed record SaveResult(LotMap Lot, List<EditConflict> Conflicts)
{
    public bool Saved => Conflicts.Count == 0;
}

public sealed class MapService(ILotRepository lots, IRecipeRepository recipes)
{
    public async Task<LotMap> CreateAsync(string lotNo, string keyNo, Recipe recipe, IEnumerable<string> spls, Session s)
    {
        RequireEdit(s);
        lotNo = JsonFile.Normalize(lotNo);
        keyNo = JsonFile.Normalize(keyNo);
        if (lotNo == "" || keyNo == "") throw new UserFacingException("请填写 Lot No 和 Key No");
        var frames = spls.Select(JsonFile.Normalize).Where(x => x != "").Select(x => new Frame { SplNo = x }).ToList();
        if (frames.Count == 0) throw new UserFacingException("请至少添加一条 LF 的 SPL No");
        var lot = new LotMap
        {
            LotNo = lotNo, KeyNo = keyNo, Package = recipe.Package, Pins = recipe.Pins,
            RecipeId = recipe.Id, RecipeVersion = recipe.Version, CreatedAt = DateTimeOffset.Now, Frames = frames,
        };
        lot.History.Add(HistoryEntry.Create(s, "创建批次", detail: $"{recipe.Id} V{recipe.Version}，{frames.Count} 条 LF"));
        await lots.CreateAsync(lot);
        return lot;
    }

    public Task<LotMap> AddFramesAsync(string lotNo, IEnumerable<string> spls, Session s)
    {
        RequireEdit(s);
        var list = spls.Select(JsonFile.Normalize).Where(x => x != "").ToList();
        if (list.Count == 0) throw new UserFacingException("请填写 SPL No");
        return lots.UpdateAsync(lotNo, lot =>
        {
            foreach (var spl in list)
            {
                if (lot.FindFrame(spl) != null) throw new UserFacingException($"SPL No {spl} 已在本批次中");
                lot.Frames.Add(new Frame { SplNo = spl });
                lot.History.Add(HistoryEntry.Create(s, "添加 LF", spl));
            }
            return true;
        });
    }

    /// <summary>
    /// 在锁内与最新数据逐单元合并：不同单元的修改自动合并；同一单元被改成不同结果时整体不保存，并返回冲突清单。
    /// </summary>
    public async Task<SaveResult> SaveAsync(string lotNo, IReadOnlyCollection<UnitEdit> edits, IReadOnlyCollection<ConfirmEdit> confirms, Session s)
    {
        RequireEdit(s);
        var head = await lots.LoadAsync(lotNo) ?? throw new UserFacingException($"批次 {lotNo} 不存在");
        var recipe = await recipes.LoadAsync(head.RecipeId, head.RecipeVersion)
            ?? throw new UserFacingException($"找不到配方 {head.RecipeId} V{head.RecipeVersion}");
        var units = new UnitMap(recipe);
        var conflicts = new List<EditConflict>();
        var by = Who(s);

        var lot = await lots.UpdateAsync(lotNo, lot =>
        {
            conflicts.Clear();
            var pending = new List<UnitEdit>();
            foreach (var e in edits)
            {
                var current = lot.GetFrame(e.SplNo).CodeOf(e.Unit);
                if (current == e.To) continue;
                if (current != e.From) { conflicts.Add(new(e.SplNo, e.Unit, e.To, current)); continue; }
                CheckAllowed(recipe, units, e, s);
                pending.Add(e);
            }
            if (conflicts.Count > 0) return false;

            foreach (var g in pending.GroupBy(e => e.SplNo))
            {
                var frame = lot.GetFrame(g.Key);
                foreach (var e in g)
                {
                    frame.Defects.RemoveAll(d => d.Unit == e.Unit);
                    var code = recipe.FindCode(e.To)!;
                    if (!code.IsGood)
                        frame.Defects.Add(new Defect { Unit = e.Unit, Code = e.To, Process = code.Process == "" ? s.Process : code.Process, At = DateTimeOffset.Now, By = by });
                }
                frame.Defects.Sort((a, b) => a.Unit.CompareTo(b.Unit));
                lot.History.Add(HistoryEntry.Create(s, "修改不良", g.Key, $"{g.Count()} 个单元",
                    g.OrderBy(e => e.Unit).Select(e => new UnitDelta(e.Unit, e.From, e.To)).ToList()));
            }

            var changed = pending.Count > 0;
            foreach (var c in confirms)
            {
                var frame = lot.GetFrame(c.SplNo);
                var has = frame.Confirmed.Any(x => x.Process == s.Process);
                if (has == c.Confirmed) continue;
                if (c.Confirmed) frame.Confirmed.Add(new(s.Process, DateTimeOffset.Now, by));
                else frame.Confirmed.RemoveAll(x => x.Process == s.Process);
                lot.History.Add(HistoryEntry.Create(s, c.Confirmed ? "确认完成" : "撤销确认", c.SplNo, $"不良 {frame.Defects.Count} 个"));
                changed = true;
            }
            return changed;
        });
        return new(lot, conflicts);
    }

    /// <summary>编辑前的权限判断，与保存时使用同一规则。返回 null 表示允许。</summary>
    public static string? DenyReason(Recipe recipe, string from, string to, Session s)
    {
        if (!s.CanEditMap) return "当前身份不能编辑不良数据";
        if (recipe.FindCode(to) is not { } target) return $"未知代码 {to}";
        if (s.CanEditAnyProcess) return null;
        if (target.Process != "" && target.Process != s.Process) return $"{to} 不属于 {s.Process} 工程";
        var source = recipe.FindCode(from);
        if (source is { IsGood: true }) return null;
        return source is null || source.Process != "" && source.Process != s.Process ? "该单元由其他工程标记，需要 ENG 权限才能修改" : null;
    }

    private static void CheckAllowed(Recipe recipe, UnitMap units, UnitEdit e, Session s)
    {
        if (!units.Contains(e.Unit)) throw new UserFacingException($"单元 {e.Unit} 超出配方范围");
        if (DenyReason(recipe, e.From, e.To, s) is { } why) throw new UserFacingException($"单元 {e.Unit}：{why}");
    }

    private static void RequireEdit(Session s)
    {
        if (!s.CanEditMap) throw new UserFacingException("当前身份不能编辑不良数据");
    }

    public static string Who(Session s) => s.OperatorId != "" ? s.OperatorId : $"{Session.RoleName(s.Role)}@{s.Station}";
}
