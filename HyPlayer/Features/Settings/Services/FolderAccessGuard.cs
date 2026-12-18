#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using CommunityToolkit.Mvvm.DependencyInjection;
using HyPlayer.Application.Threading;
using HyPlayer.Domain.Navigation;
using HyPlayer.Domain.Settings;
using HyPlayer.Platform.Runtime.Background;
using HyPlayer.Platform.Storage;
using HyPlayer.Shell.Navigation.Services;

namespace HyPlayer.Features.Settings.Services;

public static class FolderAccessGuard
{
    private static readonly TimeSpan _dialogRetryDelay = TimeSpan.FromSeconds(3);
    private static int _watching;
    private static int _checking;

    public static void RefreshPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        Ioc.Default.GetRequiredService<IBackgroundTaskRunner>().Forget(RefreshPathAsync(path));
    }

    public static async Task RefreshPathAsync(string path)
    {
        await FolderAccess.ProbeAsync(path).ConfigureAwait(false);
        await Ioc.Default.GetRequiredService<IUIThreadDispatcher>().TryRunAsync(() =>
        {
            var download = Ioc.Default.GetRequiredService<DownloadSettings>();
            if (FolderAccess.IsSamePath(path, download.CustomDownloadDirectory))
            {
                download.NotifyDirectoryAccessChanged();
            }
        }).ConfigureAwait(false);
    }

    public static async Task<bool> EnsureWritableAsync(StorageFolder folder, string what)
    {
        if (await CanWriteAsync(folder)) return true;
        var dialog = new ContentDialog
        {
            Title = "无法写入所选文件夹",
            Content = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = $"HyPlayer 没有「{folder.Path}」的写入权限，{what}将无法保存到这里。\n\n" +
                       "可以换一个文件夹，或者在 Windows 设置里允许 HyPlayer 访问文件系统后再选一次。"
            },
            PrimaryButtonText = "打开权限设置",
            SecondaryButtonText = "重新选择",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Secondary
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await Launcher.LaunchUriAsync(new Uri("ms-settings:privacy-broadfilesystemaccess"));
        return false;
    }

    public static async Task CheckSavedFoldersAsync()
    {
        if (Interlocked.Exchange(ref _watching, 1) == 0)
            FolderAccess.AccessLost += OnAccessLost;
        if (Interlocked.Exchange(ref _checking, 1) == 1) return;
        try
        {
            await Ioc.Default.GetRequiredService<DownloadSettings>().EnsureDefaultDownloadDirectoryAsync();
            await PromptLostDownloadFolderAsync();
        }
        finally
        {
            Volatile.Write(ref _checking, 0);
        }
    }

    private static void OnAccessLost(string path)
    {
        Ioc.Default.GetRequiredService<IBackgroundTaskRunner>().Forget(
            Ioc.Default.GetRequiredService<IUIThreadDispatcher>().TryRunAsync(CheckSavedFoldersAsync),
            "check saved folder access");
    }

    private static async Task PromptLostDownloadFolderAsync()
    {
        var path = Ioc.Default.GetRequiredService<DownloadSettings>().CustomDownloadDirectory;
        if (path is null) return;
        await RefreshPathAsync(path);
        if (FolderAccess.IsUsable(path)) return;

        await Task.Delay(_dialogRetryDelay);
        var dialog = new ContentDialog
        {
            Title = "下载目录无法访问",
            Content = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = $"无法访问下载目录 {path}，暂时改用默认位置。\n\n请在「设置 → 存储设置」中重新选择下载目录。"
            },
            PrimaryButtonText = "去设置",
            CloseButtonText = "稍后",
            DefaultButton = ContentDialogButton.Primary
        };
        for (var attempt = 0; attempt < 40; attempt++)
        {
            ContentDialogResult result;
            try
            {
                result = await dialog.ShowAsync();
            }
            catch
            {
                await Task.Delay(_dialogRetryDelay);
                continue;
            }

            if (result == ContentDialogResult.Primary)
                await Ioc.Default.GetRequiredService<IAppNavigator>().NavigateAsync(new AppRoute.Settings());
            return;
        }
    }

    private static async Task<bool> CanWriteAsync(StorageFolder folder)
    {
        try
        {
            var probe = await folder.CreateFileAsync($".hyplayer_access_{Guid.NewGuid():N}.tmp",
                CreationCollisionOption.GenerateUniqueName);
            await probe.DeleteAsync(StorageDeleteOption.PermanentDelete);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
