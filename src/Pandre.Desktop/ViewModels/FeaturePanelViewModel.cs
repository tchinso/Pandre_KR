using System;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Pandre.Desktop.Services;

namespace Pandre.Desktop.ViewModels;

/// <summary>功能开关面板里的一项（标题 + 说明 + 开关）。</summary>
public partial class FeatureToggleViewModel : ViewModelBase
{
    private readonly Action<bool> _apply;

    public FeatureToggleViewModel(string title, string description, bool initial, Action<bool> apply)
    {
        Title = title;
        Description = description;
        _apply = apply;
        _isOn = initial;
    }

    public string Title { get; }
    public string Description { get; }

    [ObservableProperty] private bool _isOn;

    partial void OnIsOnChanged(bool value) => _apply(value);
}

/// <summary>
/// 界面功能开关面板：列出可显示/隐藏的功能，改动立即写盘并经
/// AppServices.FeatureFlagsChanged 广播各页面刷新工具栏可见性。
/// </summary>
public sealed class FeaturePanelViewModel : ViewModelBase
{
    public FeaturePanelViewModel()
    {
        Toggles = new ObservableCollection<FeatureToggleViewModel>
        {
            new("공유 저장", "공유받은 파일을 현재 폴더에 저장",
                AppServices.ShowSaveShare, v => AppServices.ShowSaveShare = v),
            new("오프라인 다운로드", "마그넷 또는 eD2k 링크를 클라우드에서 다운로드",
                AppServices.ShowOfflineDownload, v => AppServices.ShowOfflineDownload = v),
            new("공유 관리", "내 공유 링크 확인, 복사 및 해제",
                AppServices.ShowShareManage, v => AppServices.ShowShareManage = v),
        };
    }

    public ObservableCollection<FeatureToggleViewModel> Toggles { get; }
}
