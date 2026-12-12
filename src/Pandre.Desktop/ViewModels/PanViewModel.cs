using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pandre.Core;
using Pandre.Desktop.Services;

namespace Pandre.Desktop.ViewModels;

/// <summary>文件列表的一行（PanFile + 展示辅助 + 缩略图懒加载）。</summary>
public partial class FileRowViewModel : ViewModelBase
{
    public FileRowViewModel(PanFile file)
    {
        File = file;
        SizeText = file.IsDirectory ? "—" : Fmt.Size(file.Size);
        ModifiedText = file.ModifiedAt?.ToString("yyyy-MM-dd HH:mm") ?? "";
        if (file.ThumbnailUrl != null) _ = LoadThumbAsync(file.ThumbnailUrl);
    }

    public PanFile File { get; }
    public string SizeText { get; }
    public string ModifiedText { get; }

    /// <summary>目录用 Folder、文件用 Document（Fluent System Icons）。</summary>
    public string Icon => File.IsDirectory ? AppIcons.Folder : AppIcons.Document;

    [ObservableProperty] private Avalonia.Media.Imaging.Bitmap? _thumb;

    private async Task LoadThumbAsync(string url)
    {
        try { Thumb = await ThumbCache.GetAsync(url); }
        catch { /* 缩略图失败不影响列表 */ }
    }
}

/// <summary>分享管理弹窗里的一行（一次分享记录）。</summary>
public partial class ShareRowViewModel : ViewModelBase
{
    private readonly Func<ShareRowViewModel, Task> _cancel;

    public ShareRowViewModel(PanShare share, Func<ShareRowViewModel, Task> cancel)
    {
        Share = share;
        _cancel = cancel;
    }

    public PanShare Share { get; }
    public string Title => Share.Title;
    public string UrlText => Share.ShareUrl;
    public string TimeText => Share.CreatedAt == DateTimeOffset.MinValue
        ? "—" : Share.CreatedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm");
    public string CancelText => IsConfirmingCancel ? "공유 해제 확인" : "공유 해제";

    /// <summary>两步防误点：第一次点「取消」变「确认取消？」，第二次才真正取消。</summary>
    [ObservableProperty] private bool _isConfirmingCancel;
    partial void OnIsConfirmingCancelChanged(bool value) => OnPropertyChanged(nameof(CancelText));

    [RelayCommand]
    private async Task CancelShare() => await _cancel(this);
}

/// <summary>单个网盘的浏览面板：导航 + 搜索 + 选择下载 + P2 管理/上传/分享/转存/离线。</summary>
public partial class PanViewModel : ViewModelBase
{
    private readonly DownloadsViewModel _downloads;

    private IReadOnlyList<PanFile?> _dirStack = [null];
    private bool _isSearchMode; // 当前列表是搜索结果（无父目录，Up 退回目录列表）
    private int _sessionRevision;

    public PanViewModel(DownloadsViewModel downloads)
    {
        _downloads = downloads;
        SelectedFiles.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(HasSingleSelection));
            OnPropertyChanged(nameof(CanDownloadSelection));
        };
        // 功能开关在设置页改动后，本页工具栏可见性要跟着变
        AppServices.FeatureFlagsChanged += OnFeatureFlagsChanged;
    }

    private void OnFeatureFlagsChanged()
    {
        OnPropertyChanged(nameof(ShowSaveShareButton));
        OnPropertyChanged(nameof(ShowOfflineDownloadButton));
        OnPropertyChanged(nameof(ShowShareManageButton));
    }

    /// <summary>「转存」按钮可见性（全局开关）。</summary>
    public bool ShowSaveShareButton => AppServices.ShowSaveShare;
    public bool ShowOfflineDownloadButton => AppServices.ShowOfflineDownload;
    /// <summary>「分享管理」按钮可见性（全局开关）。</summary>
    public bool ShowShareManageButton => AppServices.ShowShareManage;

    public bool HasSelection => SelectedFiles.Count > 0;
    public bool HasSingleSelection => SelectedFiles.Count == 1;
    public bool CanDownloadSelection => HasSelection && !IsQueuingDownload && !IsLoading;

    public ObservableCollection<FileRowViewModel> Files { get; } = new();
    public ObservableCollection<FileRowViewModel> SelectedFiles { get; } = new();

    [ObservableProperty] private string _pathText = "/";
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDownloadSelection))]
    private bool _isLoading;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDownloadSelection))]
    private bool _isQueuingDownload;
    [ObservableProperty] private string _statusMessage = "";
    [ObservableProperty] private bool _canGoUp;

    private bool IsLoggedIn => Client.IsAuthenticated;
    private IPanClient Client => AppServices.Baidu;

    /// <summary>进入此页面时（登录态可能刚变化）。</summary>
    public async Task ActivateAsync()
    {
        if (!IsLoggedIn)
        {
            StatusMessage = "오른쪽 위의 QR 로그인 버튼을 눌러 로그인하세요.";
            Files.Clear();
            return;
        }
        if (Files.Count == 0) await RefreshAsync();
    }

    public async Task ReloadAfterSessionChangeAsync()
    {
        _sessionRevision++;
        _dirStack = [null];
        _isSearchMode = false;
        PathText = "/";
        SearchText = "";
        CanGoUp = false;
        Files.Clear();
        SelectedFiles.Clear();
        DialogShares.Clear();
        DialogCancel();
        await ActivateAsync();
    }

    [RelayCommand]
    private async Task RefreshAsync() => await LoadCurrentAsync();

    [RelayCommand]
    private async Task UpAsync()
    {
        if (IsLoading) return;
        if (_isSearchMode)
        {
            await LoadDirectoryAsync(_dirStack);
            return;
        }
        if (_dirStack.Count > 1)
            await LoadDirectoryAsync(_dirStack.Take(_dirStack.Count - 1).ToArray());
    }

    [RelayCommand]
    private async Task OpenAsync(FileRowViewModel? row)
    {
        if (row == null || !row.File.IsDirectory || IsLoading) return;
        IReadOnlyList<PanFile?> destination = _isSearchMode ? [null, row.File] : [.. _dirStack, row.File];
        await LoadDirectoryAsync(destination);
    }

    [RelayCommand]
    private async Task SearchAsync()
    {
        if (IsLoading) return;
        var searchTerm = SearchText.Trim();
        if (searchTerm.Length == 0) { await LoadDirectoryAsync(_dirStack); return; }
        if (!IsLoggedIn) { StatusMessage = "로그인이 필요합니다."; return; }
        var revision = _sessionRevision;
        IsLoading = true;
        StatusMessage = $"‘{searchTerm}’ 검색 중…";
        try
        {
            var items = await Client.SearchAsync(searchTerm, CancellationToken.None);
            if (revision != _sessionRevision) return;
            RebuildRows(items);
            PathText = $"검색 결과: {searchTerm}";
            _isSearchMode = true;
            CanGoUp = true;
            StatusMessage = $"검색 결과 {items.Count}개";
        }
        catch (Exception ex) { StatusMessage = $"검색 실패: {PanException.Describe(ex)}"; }
        finally { IsLoading = false; }
    }

    [RelayCommand]
    private async Task DownloadSelectedAsync()
    {
        if (!CanDownloadSelection) return;
        var selection = SelectedFiles.Select(row => row.File).ToArray();
        if (!IsLoggedIn) { StatusMessage = "로그인이 필요합니다."; return; }

        if (selection.Any(item => item.IsDirectory))
        {
            OpenDialog(PanDialogKind.Confirm, "폴더 다운로드",
                text: "선택한 폴더의 파일과 하위 폴더도 다운로드합니다. 계속할까요?",
                action: (_, _) => EnqueueDownloadAsync(selection));
            return;
        }

        await EnqueueDownloadAsync(selection);
    }

    private async Task EnqueueDownloadAsync(IReadOnlyList<PanFile> selection)
    {
        IsQueuingDownload = true;
        StatusMessage = "다운로드 대기열에 추가하는 중…";
        try
        {
            var dir = AppServices.DownloadDir;
            var result = await AppServices.Downloads.EnqueueSelectionAsync(Client, selection, dir);
            var summary = $"다운로드 대기열에 파일 {result.QueuedFiles}개 추가";
            if (result.PreparedFolders > 0) summary += $", 폴더 {result.PreparedFolders}개 준비";
            if (result.FailedItems > 0) summary += $", 실패 {result.FailedItems}개 ({result.LastError})";
            StatusMessage = $"{summary} → {dir}";
        }
        catch (Exception ex) { StatusMessage = $"다운로드 추가 실패: {PanException.Describe(ex)}"; }
        finally
        {
            IsQueuingDownload = false;
            _downloads.Refresh();
        }
    }

    private Task LoadCurrentAsync()
    {
        return _isSearchMode && !string.IsNullOrWhiteSpace(SearchText)
            ? SearchAsync()
            : LoadDirectoryAsync(_dirStack);
    }

    private async Task LoadDirectoryAsync(IReadOnlyList<PanFile?> destination)
    {
        if (IsLoading) return;
        if (!IsLoggedIn) { StatusMessage = "로그인이 필요합니다."; return; }
        var revision = _sessionRevision;
        IsLoading = true;
        StatusMessage = "불러오는 중…";
        try
        {
            var items = await Client.ListAsync(destination[^1], CancellationToken.None);
            if (revision != _sessionRevision) return;
            _dirStack = destination;
            RebuildRows(items);
            PathText = _dirStack.Count <= 1 ? "/" : "/ " + string.Join(" / ", _dirStack.Skip(1).Select(d => d?.Name ?? "?"));
            _isSearchMode = false;
            CanGoUp = _dirStack.Count > 1;
            StatusMessage = $"항목 {items.Count}개";
        }
        catch (PanException ex) when (ex.IsAuthExpired)
        {
            StatusMessage = "로그인 세션이 만료되었습니다. QR 코드로 다시 로그인하세요.";
            Files.Clear();
        }
        catch (Exception ex) { StatusMessage = $"불러오기 실패: {PanException.Describe(ex)}"; }
        finally { IsLoading = false; }
    }

    private void RebuildRows(IReadOnlyList<PanFile> items)
    {
        SelectedFiles.Clear();
        Files.Clear();
        // 目录排前、文件名排序（服务端已排，但搜索/合并时保底）
        foreach (var f in items.OrderByDescending(f => f.IsDirectory).ThenBy(f => f.Name))
            Files.Add(new FileRowViewModel(f));
    }

    // ============ P2：上传 / 管理 / 分享 / 转存 / 离线 ============

    [ObservableProperty] private bool _isUploading;
    [ObservableProperty] private string _uploadProgressText = "";

    /// <summary>上传若干本地文件到当前目录（由视图文件选择器驱动，逐个上传并刷新）。</summary>
    public async Task UploadFilesAsync(IReadOnlyList<string> paths)
    {
        if (!IsLoggedIn) { StatusMessage = "로그인이 필요합니다."; return; }
        if (paths.Count == 0) return;
        if (IsUploading) { StatusMessage = "진행 중인 업로드가 완료될 때까지 기다려 주세요."; return; }   // 并发守卫
        var destination = _dirStack[^1];
        IsUploading = true;
        try
        {
            for (var i = 0; i < paths.Count; i++)
            {
                var name = System.IO.Path.GetFileName(paths[i]);
                var number = i + 1;
                var progress = new Progress<PanUploadProgress>(p =>
                    UploadProgressText = $"[{number}/{paths.Count}] {name}: {p.Phase} " +
                        (p.TotalBytes > 0 ? $"{p.DoneBytes * 100 / Math.Max(p.TotalBytes, 1)}%" : ""));
                var result = await Client.UploadAsync(paths[i], destination, progress);
                UploadProgressText = result.Rapid
                    ? $"[{i + 1}/{paths.Count}] {name}: 즉시 업로드 완료"
                    : $"[{i + 1}/{paths.Count}] {name}: 완료";
            }
            StatusMessage = $"파일 {paths.Count}개 업로드 완료";
            await LoadCurrentAsync();
        }
        catch (Exception ex) { StatusMessage = $"업로드 실패: {PanException.Describe(ex)}"; }
        finally { IsUploading = false; UploadProgressText = ""; }
    }

    // ---- 伪弹窗（输入/确认/展示/分享列表 四态复用） ----
    public enum PanDialogKind { Input, TwoInput, Confirm, Text, Shares }

    [ObservableProperty] private bool _isDialogOpen;
    [ObservableProperty] private PanDialogKind _dialogKind;
    [ObservableProperty] private string _dialogTitle = "";
    [ObservableProperty] private string _dialogInput = "";
    [ObservableProperty] private string _dialogInput2 = "";
    [ObservableProperty] private string _dialogText = "";
    [ObservableProperty] private string _dialogInputWatermark = "";
    [ObservableProperty] private string _dialogInput2Watermark = "";
    /// <summary>分享管理弹窗的行集合。</summary>
    public ObservableCollection<ShareRowViewModel> DialogShares { get; } = new();
    public bool DialogHasInput => DialogKind is PanDialogKind.Input or PanDialogKind.TwoInput;
    public bool DialogHasInput2 => DialogKind is PanDialogKind.TwoInput;
    public bool DialogHasText => DialogKind is PanDialogKind.Text;
    public bool DialogIsConfirm => DialogKind is PanDialogKind.Confirm;
    public bool DialogIsShares => DialogKind is PanDialogKind.Shares;
    /// <summary>Text 与 Confirm 两种弹窗都展示正文。</summary>
    public bool DialogShowText => DialogKind is PanDialogKind.Text or PanDialogKind.Confirm;
    /// <summary>「确定」按钮只在有提交动作的弹窗显示（列表型没有）。</summary>
    public bool DialogHasConfirm => DialogKind is not PanDialogKind.Shares;

    private Func<string, string, Task>? _dialogAction;

    partial void OnDialogKindChanged(PanDialogKind value)
    {
        OnPropertyChanged(nameof(DialogHasInput));
        OnPropertyChanged(nameof(DialogHasInput2));
        OnPropertyChanged(nameof(DialogHasText));
        OnPropertyChanged(nameof(DialogIsConfirm));
        OnPropertyChanged(nameof(DialogIsShares));
        OnPropertyChanged(nameof(DialogHasConfirm));
        OnPropertyChanged(nameof(DialogShowText));
    }

    private void OpenDialog(PanDialogKind kind, string title, string text = "",
        string wm1 = "", string wm2 = "", string input1 = "",
        Func<string, string, Task>? action = null)
    {
        DialogKind = kind; DialogTitle = title; DialogText = text;
        DialogInputWatermark = wm1; DialogInput2Watermark = wm2;
        DialogInput = input1; DialogInput2 = "";
        _dialogAction = action;
        IsDialogOpen = true;
    }

    [RelayCommand]
    private async Task DialogConfirmAsync()
    {
        var action = _dialogAction;
        var i1 = DialogInput; var i2 = DialogInput2;
        _dialogAction = null; IsDialogOpen = false;
        if (action == null) return;
        try { await action(i1, i2); }
        catch (Exception ex) { StatusMessage = $"작업 실패: {PanException.Describe(ex)}"; }
    }

    [RelayCommand]
    private void DialogCancel() { _dialogAction = null; IsDialogOpen = false; }

    // ---- 各操作入口 ----

    [RelayCommand]
    private void NewFolder()
    {
        var destination = _dirStack[^1];
        OpenDialog(PanDialogKind.Input, "새 폴더", wm1: "폴더 이름",
            action: async (name, _) =>
            {
                if (string.IsNullOrWhiteSpace(name)) return;
                await Client.CreateFolderAsync(destination, name.Trim());
                await LoadCurrentAsync();
                StatusMessage = $"‘{name.Trim()}’ 폴더를 만들었습니다.";
            });
    }

    [RelayCommand]
    private void RenameSelected()
    {
        var row = SelectedFiles.FirstOrDefault();
        if (row == null) return;
        var file = row.File;
        OpenDialog(PanDialogKind.Input, "이름 변경", wm1: "새 이름", input1: file.Name,
            action: async (name, _) =>
            {
                if (string.IsNullOrWhiteSpace(name) || name.Trim() == file.Name) return;
                await Client.RenameAsync(file, name.Trim());
                await LoadCurrentAsync();
                StatusMessage = $"이름을 ‘{name.Trim()}’(으)로 변경했습니다.";
            });
    }

    [RelayCommand]
    private void DeleteSelected()
    {
        var files = SelectedFiles.Select(r => r.File).ToArray();
        if (files.Length == 0) return;
        OpenDialog(PanDialogKind.Confirm, "삭제 확인",
            text: $"항목 {files.Length}개를 휴지통으로 이동할까요?\n" +
                  string.Join("\n", files.Take(5).Select(f => "· " + f.Name)) +
                  (files.Length > 5 ? $"\n… 외 {files.Length - 5}개" : ""),
            action: async (_, _) =>
            {
                await Client.DeleteAsync(files);
                await LoadCurrentAsync();
                StatusMessage = $"항목 {files.Length}개를 삭제했습니다.";
            });
    }

    [RelayCommand]
    private void ShareSelected()
    {
        var files = SelectedFiles.Select(r => r.File).ToArray();
        if (files.Length == 0) { StatusMessage = "공유할 항목을 선택하세요."; return; }
        if (!IsLoggedIn) { StatusMessage = "로그인이 필요합니다."; return; }
        var title = files[0].Name + (files.Length > 1 ? $" 외 {files.Length - 1}개" : "");
        OpenDialog(PanDialogKind.TwoInput, "공유 링크 만들기",
            wm1: "접근 코드 (영문·숫자 4자, 비우면 자동 생성)",
            wm2: "유효 기간 (0 또는 비워 두면 무제한, 1·7·30일)",
            action: async (pwd, expire) =>
            {
                var code = pwd.Trim();
                if (code.Length > 0)
                {
                    if (code.Length != 4 || !System.Text.RegularExpressions.Regex.IsMatch(code, "^[a-zA-Z0-9]{4}$"))
                    {
                        StatusMessage = "접근 코드를 영문 또는 숫자 4자로 입력하세요.";
                        return;
                    }
                    code = code.ToLowerInvariant();
                }
                var expireText = expire.Trim();
                var expireDays = expireText.Length == 0 ? 0 :
                    int.TryParse(expireText, out var d) ? d : -1;
                if (expireDays is not (0 or 1 or 7 or 30))
                {
                    StatusMessage = "유효 기간에 0(무제한), 1, 7, 30 중 하나를 입력하세요.";
                    return;
                }
                IsLoading = true; StatusMessage = "공유 링크를 만드는 중…";
                try
                {
                    var share = await Client.CreateShareAsync(
                        new PanShareOptions(files, title, expireDays, code.Length == 0 ? null : code));
                    var url = share.Passcode != null && !share.ShareUrl.Contains("?pwd=")
                        ? $"{share.ShareUrl}?pwd={share.Passcode}" : share.ShareUrl;
                    var period = expireDays == 0 ? "기한 없음" : $"유효 기간 {expireDays}일";
                    OpenDialog(PanDialogKind.Text, $"공유 링크 ({period})", text: url);
                    StatusMessage = "공유 링크를 만들었습니다.";
                }
                catch (Exception ex) { StatusMessage = $"공유 링크 만들기 실패: {PanException.Describe(ex)}"; }
                finally { IsLoading = false; }
            });
    }

    [RelayCommand]
    private async Task ShareManageAsync()
    {
        if (!IsLoggedIn) { StatusMessage = "로그인이 필요합니다."; return; }
        IsLoading = true; StatusMessage = "공유 목록을 불러오는 중…";
        try
        {
            var shares = await Client.ListSharesAsync();
            DialogShares.Clear();
            foreach (var s in shares) DialogShares.Add(new ShareRowViewModel(s, row => CancelShareAsync(row)));
            OpenDialog(PanDialogKind.Shares, "내 공유");
            StatusMessage = $"공유 링크 {shares.Count}개";
        }
        catch (Exception ex) { StatusMessage = $"공유 목록을 불러올 수 없습니다: {PanException.Describe(ex)}"; }
        finally { IsLoading = false; }
    }

    /// <summary>两步取消：第一次只把按钮变「确认取消？」，第二次真正调接口。由 ShareRowViewModel 回掉触发。</summary>
    private async Task CancelShareAsync(ShareRowViewModel row)
    {
        if (!row.IsConfirmingCancel) { row.IsConfirmingCancel = true; return; }
        try
        {
            await Client.DeleteSharesAsync([row.Share.ShareId]);
            DialogShares.Remove(row);
            StatusMessage = $"‘{row.Share.Title}’ 공유를 해제했습니다.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"공유 해제 실패: {PanException.Describe(ex)}";
            row.IsConfirmingCancel = false;
        }
    }

    [RelayCommand]
    private void SaveShare()
    {
        var destination = _dirStack[^1];
        OpenDialog(PanDialogKind.TwoInput, "공유받은 파일 저장",
            wm1: "바이두 넷디스크 공유 링크",
            wm2: "접근 코드 (링크에 포함되어 있으면 생략 가능)",
            action: async (url, pwd) =>
            {
                if (string.IsNullOrWhiteSpace(url)) return;
                var link = url.Trim();
                var code = pwd.Trim();
                // Baidu link formats may place pwd first or after surl.
                if (code.Length == 0)
                {
                    var mp = System.Text.RegularExpressions.Regex.Match(link, @"[?&]pwd=([^&\s]+)");
                    if (mp.Success) code = mp.Groups[1].Value;
                }
                var res = await Client.SaveShareAsync(link, code.Length == 0 ? null : code, destination);
                await LoadCurrentAsync();
                StatusMessage = res.SkippedInvalid > 0
                    ? $"항목 {res.SavedCount}개 저장, 유효하지 않은 항목 {res.SkippedInvalid}개 건너뜀 → {res.SavedToDirName}"
                    : $"항목 {res.SavedCount}개 저장 → {res.SavedToDirName}";
            });
    }

    [RelayCommand]
    private void OfflineDownload()
    {
        var destination = _dirStack[^1];
        OpenDialog(PanDialogKind.Input, "오프라인 다운로드", wm1: "마그넷 또는 eD2k 링크",
            action: async (url, _) =>
            {
                if (string.IsNullOrWhiteSpace(url)) return;
                var task = await Client.AddOfflineTaskAsync(url.Trim(), destination);
                StatusMessage = $"오프라인 다운로드 작업 {task.TaskId} 추가. 완료 후 저장 위치: {task.SavePath}";
            });
    }
}
