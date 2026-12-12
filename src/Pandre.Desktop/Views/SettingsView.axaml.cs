using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Pandre.Core;
using Pandre.Desktop.ViewModels;

namespace Pandre.Desktop.Views;

public partial class SettingsView : UserControl
{
    public SettingsView() { InitializeComponent(); }

    /// <summary>选下载目录：系统文件夹选择器，选中后写回视图模型（由它持久化）。</summary>
    private async void OnBrowseDownloadDir(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm) return;
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;

        try
        {
            var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "다운로드 폴더 선택",
                AllowMultiple = false,
            });
            var path = folders.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(path)) vm.DownloadDir = path;
        }
        catch (Exception ex)
        {
            ShowError($"폴더 선택 실패: {PanException.Describe(ex)}");
        }
    }

    /// <summary>用系统默认浏览器打开外部链接（按钮 Tag 决定目标：repo=仓库，author=开发者主页）。</summary>
    private async void OnOpenLinkClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { Tag: string target }) return;
        var url = target switch
        {
            "repo" => Services.AppServices.RepositoryUrl,
            "author" => Services.AppServices.AuthorUrl,
            _ => null,
        };
        if (url is null) return;
        if (TopLevel.GetTopLevel(this)?.Launcher is not { } launcher) return;
        try
        {
            if (!await launcher.LaunchUriAsync(new Uri(url)))
                ShowError("브라우저를 열 수 없습니다.");
        }
        catch (Exception ex)
        {
            ShowError($"브라우저를 열 수 없습니다: {PanException.Describe(ex)}");
        }
    }

    private void ShowError(string message)
    {
        if (TopLevel.GetTopLevel(this)?.DataContext is MainViewModel vm)
            vm.InitError = message;
    }
}
