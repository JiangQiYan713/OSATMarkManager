using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OsatMark.Core.Model;

namespace OsatMark.App.ViewModels;

public partial class NavItem(PageViewModel page) : ObservableObject
{
    public PageViewModel Page { get; } = page;
    public string Title => Page.Title;
    [ObservableProperty] private bool _active;
}

public sealed record RoleCard(Role Role, string Name, string Description, bool NeedsProcess);

public partial class ShellViewModel : ObservableObject
{
    public AppServices App { get; }
    public DialogViewModel Dialog => App.Dialog;
    public RoleCard[] Roles { get; } =
    [
        new(Role.FrontOp, "前工程 OP", "录入和修改本工程的不良单元", true),
        new(Role.FrontEng, "前工程 ENG", "可修改全部工程数据，并设置数据位置", true),
        new(Role.MarkOp, "Mark OP", "核对程序、发送跳过命令、完工恢复", false),
        new(Role.MarkEng, "Mark ENG", "可多次重复执行，并设置 laser 地址", false),
        new(Role.Admin, "Admin", "全部权限，管理品种配方", true),
    ];
    public string[] ProcessNames { get; } = ProcessKeys.Front;
    public ObservableCollection<NavItem> Nav { get; } = [];

    [ObservableProperty] private RoleCard? _selectedRole;
    [ObservableProperty] private string _selectedProcess = ProcessKeys.Db;
    [ObservableProperty] private string _operatorId = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SignedIn), nameof(IdentityText))] private Session? _session;
    [ObservableProperty] private PageViewModel? _page;
    [ObservableProperty] private bool _keyboardOpen;
    public bool SignedIn => Session != null;
    public string IdentityText => Session is null ? "" :
        Session.RoleName(Session.Role) + (Session.CanMark && Session.Role != Role.Admin ? "" : $" · {Session.Process}") + (Session.OperatorId == "" ? "" : $" · {Session.OperatorId}");
    public string Version { get; } = "V" + typeof(ShellViewModel).Assembly.GetName().Version!.ToString(3);
    public string StationText => $"{Environment.MachineName}　数据：{App.DataPath}";

    public ShellViewModel(AppServices app)
    {
        App = app;
        SelectedRole = Roles[0];
        app.Scanned += t =>
        {
            if (Dialog.IsOpen) return; // 对话框等待确认时忽略扫码，避免误操作背后的页面
            if (Page is { } p) p.OnScan(t);
            else OperatorId = t.Trim();
        };
    }

    [RelayCommand] private void PickRole(RoleCard r) => SelectedRole = r;
    [RelayCommand] private void ToggleKeyboard() => KeyboardOpen = !KeyboardOpen;

    [RelayCommand]
    private async Task SignIn()
    {
        if (SelectedRole is not { } r) return;
        var s = await App.Auth.SignInAsync(r.Role, SelectedProcess, OperatorId);
        Session = s;
        List<PageViewModel> pages = [];
        if (s.CanEditMap) pages.Add(new MapPageViewModel(App, s));
        if (s.CanMark) pages.Add(new MarkPageViewModel(App, s));
        pages.Add(new HistoryPageViewModel(App, s));
        if (s.CanEditRecipe) pages.Add(new RecipePageViewModel(App, s));
        if (s.CanSetStorage) pages.Add(new StoragePageViewModel(App, s));
        if (s.CanSetLaser) pages.Add(new LaserPageViewModel(App, s));
        Nav.Clear();
        foreach (var p in pages) Nav.Add(new(p));
        KeyboardOpen = false;
        await Go(Nav[0]);
        if (App.ScannerError is { } e) await Dialog.ShowAsync("扫码枪", e + "，请检查设置。");
    }

    [RelayCommand]
    private async Task Go(NavItem item)
    {
        if (Page == item.Page || Page != null && !await Page.CanLeaveAsync()) return;
        foreach (var n in Nav) n.Active = n == item;
        Page = item.Page;
        await item.Page.ActivateAsync();
        OnPropertyChanged(nameof(StationText));
    }

    [RelayCommand]
    private async Task SwitchIdentity()
    {
        if (!await CanCloseAsync()) return;
        foreach (var n in Nav) n.Page.Close();
        Page = null;
        Session = null;
        OperatorId = "";
        Nav.Clear();
        OnPropertyChanged(nameof(StationText));
    }

    public async Task<bool> CanCloseAsync()
    {
        if (Page != null && !await Page.CanLeaveAsync()) return false;
        if (Session is { CanMark: true } && App.LaserState.Load() is { } p)
            return await Dialog.ConfirmAsync("laser 尚未恢复", $"{p.SplNo} 的跳过设置还留在 laser 程序 {p.JobNo:0000} 中。\n现在离开后，请务必有人回来恢复。", "仍然离开", "留下处理");
        return true;
    }
}
