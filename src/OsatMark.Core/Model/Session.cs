namespace OsatMark.Core.Model;

public enum Role { FrontOp, FrontEng, MarkOp, MarkEng, Admin }

public static class ProcessKeys
{
    public const string Db = "DB", Wb = "WB", Mold = "MOLD", Plating = "PLATING", Mark = "MARK";
    public static readonly string[] Front = [Db, Wb, Mold, Plating];
}

/// <summary>当前操作者。履历中的身份信息全部取自这里。</summary>
public sealed record Session(Role Role, string Process, string OperatorId, string Station)
{
    public bool CanEditMap => Role is Role.FrontOp or Role.FrontEng or Role.Admin;
    public bool CanEditAnyProcess => Role is Role.FrontEng or Role.Admin;
    public bool CanSetStorage => Role is Role.FrontEng or Role.Admin;
    public bool CanMark => Role is Role.MarkOp or Role.MarkEng or Role.Admin;
    public bool CanSetLaser => Role is Role.MarkEng or Role.Admin;
    public bool CanEditRecipe => Role is Role.Admin;
    public bool IsMarkEngineer => Role is Role.MarkEng or Role.Admin;

    public static string RoleName(Role r) => r switch
    {
        Role.FrontOp => "前工程 OP",
        Role.FrontEng => "前工程 ENG",
        Role.MarkOp => "Mark OP",
        Role.MarkEng => "Mark ENG",
        _ => "Admin",
    };
}

/// <summary>身份认证接口。目前仅选择身份；以后接工牌或账号时替换实现即可。</summary>
public interface IAuthService
{
    Task<Session> SignInAsync(Role role, string process, string operatorId, CancellationToken ct = default);
}

public sealed class RoleSelectAuthService : IAuthService
{
    public Task<Session> SignInAsync(Role role, string process, string operatorId, CancellationToken ct = default)
    {
        var p = role is Role.MarkOp or Role.MarkEng ? ProcessKeys.Mark : process;
        return Task.FromResult(new Session(role, p, operatorId.Trim(), Environment.MachineName));
    }
}

/// <summary>可以直接显示给操作者的业务错误。</summary>
public class UserFacingException(string message, Exception? inner = null) : Exception(message, inner);
