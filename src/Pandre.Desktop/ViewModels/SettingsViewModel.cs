using System;
using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using Pandre.Desktop.Services;

namespace Pandre.Desktop.ViewModels;

public sealed class ThemeOption
{
    public required string Key { get; init; }     // system/light/dark
    public required string Label { get; init; }   // 显示名
    public override string ToString() => Label;
}

public sealed class MaterialOption
{
    public required string Key { get; init; }     // Mica/Acrylic/Aero/None
    public required string Label { get; init; }
    public override string ToString() => Label;
}

public sealed class CloseBehaviorOption
{
    public required string Key { get; init; }     // exit/tray
    public required string Label { get; init; }
    public override string ToString() => Label;
}

public partial class SettingsViewModel : ViewModelBase
{
    public List<ThemeOption> ThemeOptions { get; } = new()
    {
        new() { Key = "system", Label = "시스템 설정 사용" },
        new() { Key = "light", Label = "라이트" },
        new() { Key = "dark", Label = "다크" },
    };

    public List<MaterialOption> MaterialOptions { get; } = new()
    {
        new() { Key = "Mica", Label = "마이카" },
        new() { Key = "Acrylic", Label = "아크릴" },
        new() { Key = "Aero", Label = "에어로" },
        new() { Key = "None", Label = "없음" },
    };

    public List<CloseBehaviorOption> CloseBehaviorOptions { get; } = new()
    {
        new() { Key = "exit", Label = "앱 종료" },
        new() { Key = "tray", Label = "트레이로 최소화" },
    };

    [ObservableProperty] private ThemeOption? _selectedTheme;
    [ObservableProperty] private MaterialOption? _selectedMaterial;
    [ObservableProperty] private CloseBehaviorOption? _selectedCloseBehavior;
    [ObservableProperty] private string _downloadDir = "";
    [ObservableProperty] private string _aria2Connections = "16";
    [ObservableProperty] private string _aria2MaxConcurrent = "5";

    /// <summary>两条数字输入各自独立的校验提示（此前共享一条互相抹除）。</summary>
    [ObservableProperty] private string? _aria2ConnectionsHint;
    [ObservableProperty] private string? _aria2MaxConcurrentHint;

    // 功能开关已挪到独立的「界面功能开关」面板（FeaturePanelViewModel），
    // 设置页只留一个入口按钮，避免两处各持一份状态。

    public SettingsViewModel()
    {
        // 从持久化读当前值
        var theme = AppServices.Theme;
        SelectedTheme = ThemeOptions.Find(o => o.Key == theme) ?? ThemeOptions[0];
        var material = AppServices.Material;
        SelectedMaterial = MaterialOptions.Find(o => o.Key == material) ?? MaterialOptions[0];
        var closeBehavior = AppServices.CloseBehavior;
        SelectedCloseBehavior = CloseBehaviorOptions.Find(o => o.Key == closeBehavior) ?? CloseBehaviorOptions[1];
        DownloadDir = AppServices.DownloadDir;
        Aria2Connections = AppServices.Aria2Connections.ToString();
        Aria2MaxConcurrent = AppServices.Aria2MaxConcurrent.ToString();
    }

    partial void OnSelectedThemeChanged(ThemeOption? value)
    {
        if (value != null && value.Key != AppServices.Theme) AppServices.Theme = value.Key;
    }

    partial void OnSelectedMaterialChanged(MaterialOption? value)
    {
        if (value != null && value.Key != AppServices.Material) AppServices.Material = value.Key;
    }

    partial void OnSelectedCloseBehaviorChanged(CloseBehaviorOption? value)
    {
        if (value != null && value.Key != AppServices.CloseBehavior) AppServices.CloseBehavior = value.Key;
    }

    partial void OnDownloadDirChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value) && value != AppServices.DownloadDir)
            AppServices.DownloadDir = value;
    }

    partial void OnAria2ConnectionsChanged(string value)
    {
        // 解析失败不静默：给出可见提示（此前静默不保存，用户不知道改动没生效）
        if (int.TryParse(value, out var n))
        {
            // aria2 的 max-connection-per-server 硬上限 16，超限 aria2c 直接拒绝启动（exit 28），故此处同步钳制
            Aria2ConnectionsHint = n is > 0 and <= 16 ? null : "연결 수는 1~16 사이여야 합니다.";
            if (n is > 0 and <= 16 && n != AppServices.Aria2Connections)
            {
                // 引擎只在应用启动时按当时配置拉起，运行期改动只落设置、不热生效，不提示会被当成已生效
                AppServices.Aria2Connections = n;
                Aria2ConnectionsHint = "앱을 다시 시작하면 적용됩니다.";
            }
        }
        else Aria2ConnectionsHint = "연결 수를 정수로 입력하세요.";
    }

    partial void OnAria2MaxConcurrentChanged(string value)
    {
        if (int.TryParse(value, out var n))
        {
            Aria2MaxConcurrentHint = n is > 0 and <= 20 ? null : "동시 다운로드 수는 1~20 사이여야 합니다.";
            if (n != AppServices.Aria2MaxConcurrent && n is > 0 and <= 20)
                AppServices.Aria2MaxConcurrent = n;
        }
        else Aria2MaxConcurrentHint = "동시 다운로드 수를 정수로 입력하세요.";
    }
}
