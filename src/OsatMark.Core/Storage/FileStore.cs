using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using OsatMark.Core.Model;

namespace OsatMark.Core.Storage;

public static class JsonFile
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    public static T? Read<T>(string path) where T : class
    {
        for (var i = 0; ; i++)
        {
            try
            {
                using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return JsonSerializer.Deserialize<T>(s, Options);
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            catch (JsonException e) { throw new UserFacingException($"数据文件损坏：{path}\n可用同目录的 .bak 文件恢复", e); }
            catch (IOException) when (i < 5) { Thread.Sleep(60 * (i + 1)); }
        }
    }

    /// <summary>先完整写入临时文件再替换；中途断电或断网不会留下半个文件。</summary>
    public static void Write<T>(string path, T value)
    {
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var s = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(s, value, Options);
                s.Flush(true);
            }
            if (File.Exists(path)) File.Copy(path, path + ".bak", true);
            for (var i = 0; ; i++)
            {
                try { File.Move(temp, path, true); return; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException && i < 8) { Thread.Sleep(50 * (i + 1)); }
            }
        }
        finally
        {
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>把任意编号转成安全文件名，不同编号绝不会得到同一文件名。</summary>
    public static string SafeName(string id)
    {
        var sb = new StringBuilder("_"); // 前缀避免 CON、NUL 等保留名
        foreach (var b in Encoding.UTF8.GetBytes(Normalize(id)))
            if (b is >= (byte)'0' and <= (byte)'9' or >= (byte)'A' and <= (byte)'Z' or (byte)'-' or (byte)'_') sb.Append((char)b);
            else sb.Append('%').Append(b.ToString("X2"));
        return sb.ToString();
    }

    public static string Normalize(string id) => id.Trim().ToUpperInvariant();
}

/// <summary>
/// 数据目录（本机或 NAS）：
///   lots/_LOT/map.json          批次数据 + 履历
///   index/key、index/spl         反查用的空标记文件
///   recipes/_ID/v0001.json      配方，每次发布一个新文件
/// </summary>
public sealed class FileStore : ILotRepository, IRecipeRepository, ILotResolver
{
    private readonly string _root;
    private readonly TimeSpan _lockTimeout;

    public FileStore(string root, TimeSpan? lockTimeout = null)
    {
        _root = root;
        _lockTimeout = lockTimeout ?? TimeSpan.FromSeconds(8);
    }

    public string Root => _root;

    private string LotDir(string lot) => Path.Combine(_root, "lots", JsonFile.SafeName(lot));
    private string LotFile(string lot) => Path.Combine(LotDir(lot), "map.json");
    private string KeyDir(string key) => Path.Combine(_root, "index", "key", JsonFile.SafeName(key));
    private string SplDir(string spl) => Path.Combine(_root, "index", "spl", JsonFile.SafeName(spl));
    private string RecipeDir(string id) => Path.Combine(_root, "recipes", JsonFile.SafeName(id));

    /// <summary>检查目录可读写。</summary>
    public static void Probe(string root)
    {
        if (!Directory.Exists(root)) throw new UserFacingException($"数据目录不存在或 NAS 未连接：{root}");
        var f = Path.Combine(root, $".probe-{Guid.NewGuid():N}");
        try { File.WriteAllText(f, "ok"); File.Delete(f); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new UserFacingException($"数据目录没有写入权限：{root}", e); }
    }

    private Task<T> Run<T>(Func<T> work) => Task.Run(() =>
    {
        // 必须先确认根目录在线，否则断网会被误判为“批次不存在”。
        if (!Directory.Exists(_root)) throw new UserFacingException($"数据目录不可用，请检查 NAS 或网络：{_root}");
        try { return work(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new UserFacingException($"数据读写失败，本次操作未完成：{e.Message}", e);
        }
    });

    /// <summary>以独占方式打开锁文件；程序或电脑异常退出时由系统/NAS 自动释放。</summary>
    private FileStream Lock(string name)
    {
        var dir = Path.Combine(_root, "locks");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name + ".lock");
        var until = DateTime.UtcNow + _lockTimeout;
        while (true)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (Exception e) when (e is IOException and not DirectoryNotFoundException or UnauthorizedAccessException)
            {
                if (DateTime.UtcNow > until) throw new UserFacingException("其他电脑正在保存同一数据，请稍后重试", e);
                Thread.Sleep(Random.Shared.Next(30, 90));
            }
        }
    }

    private LotMap? ReadLot(string lot)
    {
        var m = JsonFile.Read<LotMap>(LotFile(lot));
        if (m is { Schema: > LotMap.CurrentSchema }) throw new UserFacingException("该批次由更新版本的软件创建，请先升级本机程序");
        return m;
    }

    public Task<LotMap?> LoadAsync(string lotNo) => Run(() => ReadLot(lotNo));

    public Task<int> GetRevisionAsync(string lotNo) => Run(() => ReadLot(lotNo)?.Revision ?? 0);

    public Task CreateAsync(LotMap lot) => Run(() =>
    {
        using var _ = Lock("create");
        if (File.Exists(LotFile(lot.LotNo))) throw new UserFacingException($"批次 {lot.LotNo} 已存在，请直接打开");
        if (KeyOwner(lot.KeyNo) is { } owner) throw new UserFacingException($"Key No {lot.KeyNo} 已属于批次 {owner}");
        EnsureUniqueFrames(lot);
        Directory.CreateDirectory(LotDir(lot.LotNo));
        WriteIndex(lot);
        lot.Revision = 1;
        JsonFile.Write(LotFile(lot.LotNo), lot);
        return true;
    });

    public Task<LotMap> UpdateAsync(string lotNo, Func<LotMap, bool> change) => Run(() =>
    {
        using var _ = Lock("lot" + JsonFile.SafeName(lotNo));
        var lot = ReadLot(lotNo) ?? throw new UserFacingException($"批次 {lotNo} 不存在");
        if (!change(lot)) return lot;
        EnsureUniqueFrames(lot);
        WriteIndex(lot);
        lot.Revision++;
        JsonFile.Write(LotFile(lotNo), lot);
        return lot;
    });

    private static void EnsureUniqueFrames(LotMap lot)
    {
        var dup = lot.Frames.GroupBy(f => JsonFile.Normalize(f.SplNo)).FirstOrDefault(g => g.Count() > 1);
        if (dup != null) throw new UserFacingException($"SPL No {dup.Key} 重复");
    }

    // 索引先于数据写入：多余的索引在查询时会被核对掉，缺失的索引则会查不到数据。
    private void WriteIndex(LotMap lot)
    {
        Mark(KeyDir(lot.KeyNo), lot.LotNo);
        foreach (var f in lot.Frames) Mark(SplDir(f.SplNo), lot.LotNo);

        static void Mark(string dir, string lotNo)
        {
            var file = Path.Combine(dir, JsonFile.SafeName(lotNo));
            if (File.Exists(file)) return;
            Directory.CreateDirectory(dir);
            File.WriteAllText(file, lotNo);
        }
    }

    private static IEnumerable<string> Indexed(string dir) =>
        Directory.Exists(dir) ? Directory.EnumerateFiles(dir).Select(f => File.ReadAllText(f)).ToList() : [];

    private string? KeyOwner(string key) => Indexed(KeyDir(key)).FirstOrDefault(l =>
        ReadLot(l) is { } m && JsonFile.Normalize(m.KeyNo) == JsonFile.Normalize(key));

    public Task<string?> FindLotByKeyAsync(string keyNo) => Run(() => KeyOwner(keyNo));

    public Task<List<string>> ResolveAsync(string splNo, string? recipeId, CancellationToken ct = default) => Run(() =>
        Indexed(SplDir(splNo)).Where(l => ReadLot(l) is { } m && m.FindFrame(splNo) != null
            && (string.IsNullOrEmpty(recipeId) || string.Equals(m.RecipeId, recipeId, StringComparison.OrdinalIgnoreCase))).ToList());

    public Task<List<LotSummary>> ListAsync() => Run(() =>
    {
        var dir = Path.Combine(_root, "lots");
        if (!Directory.Exists(dir)) return new List<LotSummary>();
        // 只读取最近的 200 批，避免 NAS 上数据变多后列表越来越慢。
        return new DirectoryInfo(dir).EnumerateDirectories()
            .Select(d => new FileInfo(Path.Combine(d.FullName, "map.json"))).Where(f => f.Exists)
            .OrderByDescending(f => f.LastWriteTimeUtc).Take(200)
            .Select(f => (f, m: JsonFile.Read<LotMap>(f.FullName))).Where(x => x.m != null)
            .Select(x => new LotSummary(x.m!.LotNo, x.m.KeyNo, x.m.RecipeId, x.m.Frames.Count,
                x.m.Frames.Count(f => f.ExecutedCount > 0), x.m.Frames.Sum(f => f.Defects.Count), x.f.LastWriteTime))
            .ToList();
    });

    private static List<int> Versions(string dir) => !Directory.Exists(dir) ? [] :
        Directory.EnumerateFiles(dir, "v*.json").Select(f => int.TryParse(Path.GetFileNameWithoutExtension(f)[1..], out var v) ? v : 0)
            .Where(v => v > 0).Order().ToList();

    private static Recipe? ReadRecipe(string dir, int? version)
    {
        var v = version ?? Versions(dir).LastOrDefault();
        var r = v == 0 ? null : JsonFile.Read<Recipe>(Path.Combine(dir, $"v{v:0000}.json"));
        if (r is { Schema: > Recipe.CurrentSchema }) throw new UserFacingException("该配方由更新版本的软件创建，请先升级本机程序");
        return r?.Upgrade();
    }

    public Task<Recipe?> LoadAsync(string id, int? version = null) => Run(() => ReadRecipe(RecipeDir(id), version));

    public Task<List<Recipe>> ListLatestAsync() => Run(() =>
    {
        var dir = Path.Combine(_root, "recipes");
        return !Directory.Exists(dir) ? [] :
            Directory.EnumerateDirectories(dir).Select(d => ReadRecipe(d, null)).OfType<Recipe>().OrderBy(r => r.Id).ToList();
    });

    public Task<Recipe> PublishAsync(Recipe recipe, int expectedVersion, Session session) => Run(() =>
    {
        if (!session.CanEditRecipe) throw new UserFacingException("只有 Admin 可以发布配方");
        var dir = RecipeDir(recipe.Id);
        using var _ = Lock("recipe" + JsonFile.SafeName(recipe.Id));
        var latest = Versions(dir).LastOrDefault();
        if (latest != expectedVersion)
            throw new UserFacingException(expectedVersion == 0 ? $"品种 {recipe.Id} 已存在，请从列表打开后修改" : $"配方已被他人更新到 V{latest}，请重新打开");
        Directory.CreateDirectory(dir);
        var published = recipe with
        {
            Version = latest + 1, PublishedAt = DateTimeOffset.Now,
            PublishedBy = string.IsNullOrEmpty(session.OperatorId) ? $"Admin@{session.Station}" : session.OperatorId,
        };
        JsonFile.Write(Path.Combine(dir, $"v{published.Version:0000}.json"), published);
        return published;
    });
}
