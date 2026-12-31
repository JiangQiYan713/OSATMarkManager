using OsatMark.Core.Model;

namespace OsatMark.Core.Storage;

public sealed record LotSummary(string LotNo, string KeyNo, string RecipeId, int Frames, int Executed, int Defects, DateTimeOffset UpdatedAt);

/// <summary>批次数据存取。当前为文件实现；接 MariaDB 时新增一个实现。</summary>
public interface ILotRepository
{
    Task<LotMap?> LoadAsync(string lotNo);
    Task CreateAsync(LotMap lot);
    /// <summary>独占读取最新数据并修改；委托返回 false 表示不保存。</summary>
    Task<LotMap> UpdateAsync(string lotNo, Func<LotMap, bool> change);
    Task<int> GetRevisionAsync(string lotNo);
    Task<string?> FindLotByKeyAsync(string keyNo);
    Task<List<LotSummary>> ListAsync();
}

public interface IRecipeRepository
{
    Task<List<Recipe>> ListLatestAsync();
    Task<Recipe?> LoadAsync(string id, int? version = null);
    /// <summary>发布为新版本。expectedVersion 是编辑开始时的版本，不符说明他人已先发布。</summary>
    Task<Recipe> PublishAsync(Recipe recipe, int expectedVersion, Session session);
}

/// <summary>由 SPL No 查批次。以后对接外部数据库时增加实现。</summary>
public interface ILotResolver
{
    Task<List<string>> ResolveAsync(string splNo, string? recipeId, CancellationToken ct = default);
}
