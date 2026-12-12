using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pandre.Core;
using Pandre.Desktop.Services;

namespace Pandre.Desktop.ViewModels;

public sealed partial class NavItem : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    public required string Title { get; init; }
    public string? ShortTitle { get; init; }
    public string SidebarTitle => ShortTitle ?? Title;
    public required string Icon { get; init; }         // Regular（未选中）
    public string? IconFilled { get; init; }           // Filled（当前页）
    public required ViewModelBase Page { get; init; }

    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    [CommunityToolkit.Mvvm.ComponentModel.NotifyPropertyChangedFor(nameof(CurrentIcon))]
    private bool _isCurrent;

    /// <summary>当前页图标：Filled 优先，回落 Regular。</summary>
    public string CurrentIcon => IsCurrent ? (IconFilled ?? Icon) : Icon;
}

public partial class MainViewModel : ViewModelBase
{
    public LoginViewModel Login { get; }
    public PanViewModel Baidu { get; }
    public DownloadsViewModel Downloads { get; }
    public SettingsViewModel Settings { get; }

    /// <summary>功能开关面板（改一项立即写盘并广播）。在构造函数里创建：订阅设置失败事件必须先于它读设置。</summary>
    public FeaturePanelViewModel FeaturePanel { get; }

    public ObservableCollection<NavItem> NavItems { get; }

    [ObservableProperty] private NavItem? _selectedNav;
    [ObservableProperty] private ViewModelBase? _currentPage;
    [ObservableProperty] private bool _isNavBack;

    public bool IsBaiduPage => ReferenceEquals(CurrentPage, Baidu);

    /// <summary>登录伪弹窗是否打开。</summary>
    [ObservableProperty] private bool _isLoginPanelOpen;

    /// <summary>窗口底部状态条提示：启动初始化失败、设置读取/写盘失败都落到这里（这类失败此前只进调试输出，Release 构建里连输出都被剔除）。</summary>
    [ObservableProperty] private string? _initError;

    /// <summary>功能开关伪弹窗是否打开。</summary>
    [ObservableProperty] private bool _isFeaturePanelOpen;

    [RelayCommand] private void OpenFeaturePanel() => IsFeaturePanelOpen = true;
    [RelayCommand] private void CloseFeaturePanel() => IsFeaturePanelOpen = false;

    /// <summary>登录态是否已从磁盘恢复完成（恢复期间不触发刷新）。</summary>
    private bool _sessionRestored;

    /// <summary>构造与登录态恢复期间抑制页面激活（那时凭据还没挂上）。</summary>
    private bool _suppressPageActivation = true;

    public MainViewModel()
    {
        // 设置失败经事件送窗口底部状态条。订阅必须先于下面各页构造：页面构造会读设置
        // （DownloadDir、功能开关），首读失败不能漏报。事件可能在非 UI 线程触发，经 Post 切回
        AppServices.SettingsFailure += msg =>
            Avalonia.Threading.Dispatcher.UIThread.Post(() => InitError = msg);

        Downloads = new DownloadsViewModel();
        Login = new LoginViewModel();
        Baidu = new PanViewModel(Downloads);
        Settings = new SettingsViewModel();
        FeaturePanel = new FeaturePanelViewModel();

        NavItems = new ObservableCollection<NavItem>
        {
            new() { Title = Login.Title, ShortTitle = "넷디스크", Icon = AppIcons.BaiduNetdisk, Page = Baidu },
            new() { Title = "다운로드", Icon = AppIcons.ArrowDownload, IconFilled = AppIcons.ArrowDownloadFilled, Page = Downloads },
            new() { Title = "설정", Icon = AppIcons.Settings, IconFilled = AppIcons.SettingsFilled, Page = Settings },
        };
        SelectedNav = NavItems[0];

        Login.SessionChanged += OnSessionChanged;
        Login.LoginSucceeded += OnLoginSucceeded;
        Baidu.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PanViewModel.IsDialogOpen)) OnPropertyChanged(nameof(IsPanDialogOpen));
        };
    }

    /// <summary>当前页若是网盘页则返回其 VM（网盘弹窗遮罩要挂窗口级盖住侧栏），否则 null。</summary>
    public PanViewModel? CurrentPan => CurrentPage as PanViewModel;

    /// <summary>网盘弹窗可见性（null 安全，永远能算出真值——弹窗 Grid 的 IsVisible 直接绑它，别绑 CurrentPan.IsDialogOpen：后者在 CurrentPan=null 时是 UnsetValue，会让 IsVisible 回默认值 true）。</summary>
    public bool IsPanDialogOpen => CurrentPan is { IsDialogOpen: true };

    partial void OnCurrentPageChanged(ViewModelBase? value)
    {
        OnPropertyChanged(nameof(CurrentPan));
        OnPropertyChanged(nameof(IsBaiduPage));
        OnPropertyChanged(nameof(IsPanDialogOpen));
    }

    partial void OnSelectedNavChanged(NavItem? oldValue, NavItem? newValue)
    {
        if (newValue == null) return;
        Baidu.DialogCancelCommand.Execute(null);
        if (IsLoginPanelOpen) CloseLoginPanel();
        var oldIdx = oldValue != null ? NavItems.IndexOf(oldValue) : -1;
        var newIdx = NavItems.IndexOf(newValue);
        IsNavBack = newIdx < oldIdx;
        foreach (var n in NavItems) n.IsCurrent = n == newValue;
        CurrentPage = newValue.Page;
        if (_suppressPageActivation) return;
        if (newValue.Page is PanViewModel p) _ = p.ActivateAsync();
        else if (newValue.Page is DownloadsViewModel d) d.Refresh();
    }

    [RelayCommand]
    private void OpenLoginPanel()
    {
        if (IsBaiduPage) IsLoginPanelOpen = true;
    }

    [RelayCommand]
    private void CloseLoginPanel()
    {
        IsLoginPanelOpen = false;
        // 关弹窗必须同时停扫码轮询：只收弹窗会让轮询在看不见的弹窗外继续跑，
        // 二维码过期/登录成功都发生在无人在场的时候。Cancel 只发取消信号，
        // 状态与收尾统一由 StartLoginAsync 的 catch（「已取消」）/finally 处理
        Login.CancelCommand.Execute(null);
    }

    private void OnSessionChanged()
    {
        if (_sessionRestored) _ = Baidu.ReloadAfterSessionChangeAsync();
    }

    /// <summary>本次扫码登录成功 → 收起弹窗（启动时恢复登录态不走这里）。</summary>
    private void OnLoginSucceeded()
    {
        if (IsLoginPanelOpen) IsLoginPanelOpen = false;
    }

    /// <summary>启动时初始化：起下载引擎 + 恢复登录态。</summary>
    public async Task InitAsync()
    {
        try
        {
            // 引擎启动含同步等待 RPC 就绪，放线程池并行，不占 UI 线程
            _ = StartDownloadsAsync();
            await Login.RefreshAccountAsync();
            _sessionRestored = true;

            // 기존 자동 검증의 페이지 번호를 유지한다.
            SelectedNav = Environment.GetEnvironmentVariable("PANDRE_AUTOCHECK") switch
            {
                "2" => NavItems[1],
                "3" => NavItems[2],
                _ => NavItems[0],
            };

            if ((IsBaiduPage && !Login.IsLoggedIn) || Environment.GetEnvironmentVariable("PANDRE_LOGINPANEL") == "1")
                IsLoginPanelOpen = true;
        }
        finally
        {
            // 无论成败都复位抑制并激活当前页（异常时此前永不复位，页面激活会全空转）
            _suppressPageActivation = false;
            if (CurrentPage is PanViewModel current) await current.ActivateAsync();
            else if (CurrentPage is DownloadsViewModel downloads) downloads.Refresh();
        }
    }

    private async Task StartDownloadsAsync()
    {
        try { await Task.Run(AppServices.StartDownloads); }
        catch (Exception ex)
        {
            InitError = $"다운로드 엔진 시작 실패: {PanException.Describe(ex)}";
        }
    }
}
