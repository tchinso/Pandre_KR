using System;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pandre.Core;
using Pandre.Download;
using Pandre.Desktop.Services;

namespace Pandre.Desktop.ViewModels;

/// <summary>下载列表的一行。</summary>
public partial class DownloadRowViewModel : ViewModelBase
{
    private readonly DownloadsViewModel _owner;

    public DownloadRowViewModel(DownloadTask task, DownloadsViewModel owner) { Task = task; _owner = owner; Refresh(); }

    public DownloadTask Task { get; }
    public string Name => Task.FileName;
    public string Dir => Task.SaveDir;

    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _speedText = "";
    [ObservableProperty] private string _sizeText = "";
    [ObservableProperty] private bool _canPause;
    [ObservableProperty] private bool _canResume;
    [ObservableProperty] private bool _isSelected;

    /// <summary>已完成：删除按钮走「询问是否删本地文件」的菜单，而不是直接删。</summary>
    public bool IsComplete => Task.Status == DownloadStatus.Complete;

    public void Refresh()
    {
        var t = Task;
        Progress = t.TotalBytes > 0 ? t.Progress * 100.0 : 0;
        SpeedText = t.Status == DownloadStatus.Downloading && t.SpeedBps > 0
            ? Fmt.Size(t.SpeedBps) + "/s" : "";
        SizeText = t.TotalBytes > 0
            ? $"{Fmt.Size(t.CompletedBytes)} / {Fmt.Size(t.TotalBytes)}" : "";
        StatusText = t.Status switch
        {
            DownloadStatus.Queued => "대기 중",
            DownloadStatus.Downloading => "다운로드 중",
            DownloadStatus.Paused => "일시 중지",
            DownloadStatus.Complete => "완료",
            DownloadStatus.Error => t.ErrorMessage is { } message ? $"오류: {message}" : "오류",
            DownloadStatus.Removed => "제거됨",
            _ => "",
        };
        CanPause = t.Status is DownloadStatus.Downloading or DownloadStatus.Queued;
        CanResume = t.Status == DownloadStatus.Paused;
        OnPropertyChanged(nameof(IsComplete));
    }

    /// <summary>已完成任务的删除：仅移除记录。命令放行级，弹出的菜单绑定不到外层 DataContext。</summary>
    [RelayCommand] private System.Threading.Tasks.Task RemoveKeepAsync() => _owner.RemoveRowAsync(this, deleteLocalFiles: false);

    /// <summary>已完成任务的删除：连本地文件一起删。</summary>
    [RelayCommand] private System.Threading.Tasks.Task RemoveWithFilesAsync() => _owner.RemoveRowAsync(this, deleteLocalFiles: true);
}

/// <summary>云端离线下载任务的一行（只读展示）。</summary>
public sealed class OfflineTaskRowViewModel : ViewModelBase
{
    public OfflineTaskRowViewModel(PanOfflineTask task) { Task = task; }

    public PanOfflineTask Task { get; }
    public string Name => Task.Name;
    public string SavePath => Task.SavePath;
    public string SizeText => Task.SizeBytes > 0
        ? $"{Fmt.Size(Task.FinishedBytes)} / {Fmt.Size(Task.SizeBytes)}" : "";
    public string StatusText => Task.Status switch
    {
        0 => "완료",
        1 => "다운로드 중",
        2 => "시스템 오류",
        3 => "파일을 찾을 수 없음",
        4 => "다운로드 시간 초과",
        5 => "실패",
        6 => "저장 공간 부족",
        7 => "취소됨",
        _ => $"알 수 없는 상태 ({Task.Status})",
    };
}

/// <summary>下载面板：刷新、暂停/继续、移除；目录设置；云端离线任务只读列表。</summary>
public partial class DownloadsViewModel : ViewModelBase
{
    public DownloadsViewModel()
    {
        AppServices.Downloads.TaskUpdated += OnTaskUpdated;
        AppServices.FeatureFlagsChanged += OnFeatureFlagsChanged;
    }

    private void OnFeatureFlagsChanged() => OnPropertyChanged(nameof(ShowOfflineSection));

    /// <summary>下载页的「云端离线下载」整块可见性，跟随设置页的功能开关。</summary>
    public bool ShowOfflineSection => AppServices.ShowOfflineDownload;

    public ObservableCollection<DownloadRowViewModel> Rows { get; } = new();
    /// <summary>云端离线下载任务（百度）。</summary>
    public ObservableCollection<OfflineTaskRowViewModel> OfflineRows { get; } = new();

    [ObservableProperty] private string _downloadDir = AppServices.DownloadDir;
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private bool _offlineLoaded;
    [ObservableProperty] private bool _isMultiSelect;

    /// <summary>批量条上的「已选 N 项」。</summary>
    public string SelectedCountText => $"{Rows.Count(r => r.IsSelected)}개 선택";

    partial void OnDownloadDirChanged(string value) => AppServices.DownloadDir = value;

    private int _statusStamp;

    /// <summary>
    /// 写下载页状态条。操作反馈默认 10 秒后自动清除（此前会一直挂着）；sticky=true 用于错误，保留到下次写入。
    /// 计时带版本号：期间若又写了新状态，旧计时作废，不会把新提示提前抹掉。
    /// </summary>
    private void SetStatus(string text, bool sticky = false)
    {
        StatusText = text;
        var stamp = ++_statusStamp;
        if (sticky) return;
        _ = ClearStatusLaterAsync(stamp);
    }

    private async System.Threading.Tasks.Task ClearStatusLaterAsync(int stamp)
    {
        await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(10));
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (stamp == _statusStamp) StatusText = "";
        });
    }

    partial void OnIsMultiSelectChanged(bool value)
    {
        // 退出多选时顺手清掉勾选，免得下次进来还挂着旧状态
        if (!value) foreach (var r in Rows) r.IsSelected = false;
        OnPropertyChanged(nameof(SelectedCountText));
    }

    /// <summary>从 DownloadManager 的快照重建行（线程→UI）。</summary>
    public void Refresh()
    {
        // 「保存到」实时跟设置页走：入队实际读 AppServices.DownloadDir，标签冻结启动值会误导
        DownloadDir = AppServices.DownloadDir;
        var tasks = AppServices.Downloads.Tasks;
        // 简单整体重建（P1 规模足够）
        Rows.Clear();
        foreach (var t in tasks) AddRow(t);
        OnPropertyChanged(nameof(SelectedCountText));
    }

    private void AddRow(DownloadTask t)
    {
        var row = new DownloadRowViewModel(t, this);
        // 勾选数变化要刷新批量条上的计数
        row.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DownloadRowViewModel.IsSelected)) OnPropertyChanged(nameof(SelectedCountText));
        };
        Rows.Add(row);
    }

    /// <summary>拉取云端离线下载任务（目前只百度支持）。</summary>
    [RelayCommand]
    private async System.Threading.Tasks.Task RefreshOfflineAsync()
    {
        SetStatus("클라우드 작업을 불러오는 중…");
        try
        {
            var tasks = await AppServices.Baidu.ListOfflineTasksAsync();
            OfflineRows.Clear();
            foreach (var t in tasks) OfflineRows.Add(new OfflineTaskRowViewModel(t));
            OfflineLoaded = true;
            SetStatus(tasks.Count == 0 ? "클라우드에 오프라인 다운로드 작업이 없습니다." : $"클라우드 작업 {tasks.Count}개");
        }
        catch (Exception ex) { SetStatus($"클라우드 작업을 불러올 수 없습니다: {PanException.Describe(ex)}", sticky: true); }
    }

    private void OnTaskUpdated(DownloadTask t)
    {
        // 轮询线程上触发，切到 UI 线程
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            // Post 回调可能晚于 Rows.Remove 才执行：按任务 id 重查当前任务表，查无即本次更新作废，
            // 不把已删除的任务加回成僵尸行（Tasks 是锁内快照，无需新锁）
            if (!AppServices.Downloads.Tasks.Any(x => x.Id == t.Id)) return;
            var row = Rows.FirstOrDefault(r => r.Task == t);
            if (row == null)
            {
                AddRow(t);
            }
            else
            {
                row.Refresh();
            }
        });
    }

    [RelayCommand] private async System.Threading.Tasks.Task PauseAsync(DownloadRowViewModel? row)
    {
        if (row == null) return;
        try { await AppServices.Downloads.PauseAsync(row.Task); row.Refresh(); }
        catch (Exception ex) { SetStatus($"일시 중지 실패: {PanException.Describe(ex)}", sticky: true); }
    }

    [RelayCommand] private async System.Threading.Tasks.Task ResumeAsync(DownloadRowViewModel? row)
    {
        if (row == null) return;
        try { await AppServices.Downloads.ResumeAsync(row.Task); row.Refresh(); }
        catch (Exception ex) { SetStatus($"다시 시작 실패: {PanException.Describe(ex)}", sticky: true); }
    }

    [RelayCommand] private async System.Threading.Tasks.Task RemoveAsync(DownloadRowViewModel? row)
    {
        // 未完成任务的删除入口：直接删，引擎会连过程文件一起清；已完成任务的删除走行内菜单（RemoveKeep/RemoveWithFiles）
        if (row == null || row.IsComplete) return;
        await RemoveRowAsync(row, deleteLocalFiles: false);
    }

    /// <summary>删除一行任务。未完成 → 连过程文件一起删；已完成 → 按 deleteLocalFiles 决定是否删成品文件。</summary>
    public async System.Threading.Tasks.Task RemoveRowAsync(DownloadRowViewModel row, bool deleteLocalFiles)
    {
        try
        {
            await AppServices.Downloads.RemoveAsync(row.Task, deleteLocalFiles);
            Rows.Remove(row);
            OnPropertyChanged(nameof(SelectedCountText));
            SetStatus(row.IsComplete
                ? (deleteLocalFiles ? "작업을 제거하고 로컬 파일을 삭제했습니다." : "목록에서 제거했습니다.")
                : "작업과 미완료 파일을 삭제했습니다.");
        }
        catch (Exception ex) { SetStatus($"제거 실패: {PanException.Describe(ex)}", sticky: true); }
    }

    [RelayCommand] private void SelectAll() { foreach (var r in Rows) r.IsSelected = true; }

    [RelayCommand] private void ClearSelection() { foreach (var r in Rows) r.IsSelected = false; }

    /// <summary>批量删除：保留已完成任务的本地文件。</summary>
    [RelayCommand] private System.Threading.Tasks.Task RemoveSelectedKeepFilesAsync() => RemoveSelectedAsync(deleteLocalFiles: false);

    /// <summary>批量删除：已完成任务的本地文件也一起删。</summary>
    [RelayCommand] private System.Threading.Tasks.Task RemoveSelectedWithFilesAsync() => RemoveSelectedAsync(deleteLocalFiles: true);

    private async System.Threading.Tasks.Task RemoveSelectedAsync(bool deleteLocalFiles)
    {
        var selected = Rows.Where(r => r.IsSelected).ToList();
        if (selected.Count == 0) { SetStatus("선택한 작업이 없습니다."); return; }
        var done = 0; var failed = 0;
        foreach (var row in selected)
        {
            try
            {
                await AppServices.Downloads.RemoveAsync(row.Task, deleteLocalFiles);
                Rows.Remove(row);
                done++;
            }
            catch { failed++; }
        }
        IsMultiSelect = false;   // 批量操作完退出多选，顺带清空勾选
        SetStatus(failed == 0 ? $"{done}개 삭제" : $"{done}개 삭제, {failed}개 실패");
    }

    [RelayCommand] private void OpenDir()
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AppServices.DownloadDir) { UseShellExecute = true }); }
        catch (Exception ex) { SetStatus($"다운로드 폴더를 열 수 없습니다: {PanException.Describe(ex)}", sticky: true); }
    }
}
