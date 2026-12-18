#region

using System;
using System.Net.Http;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using System.IO;
using Windows.Graphics.Imaging;
using HyPlayer.Application.Notifications;
using HyPlayer.Features.Playback.Services;
using HyPlayer.PlayCore.Abstraction;
using HyPlayer.UI.Dialogs;

#endregion

namespace HyPlayer.Shell.Playback;

/// <summary>
///     Extracted controller for share/save clipboard and file-save operations
///     originally housed in ExpandedPlayer code-behind.
///     Delegates are used for UI-framework concerns (e.g., obtaining the current
///     song-title string from a named XAML element).
/// </summary>
public sealed class ExpandedPlayerShareSaveController
{
    private readonly Func<string> _getSongTitle;
    private readonly HttpClient _httpClient;
    private readonly INotificationService _notification;
    private readonly PlayCoreBase _playCore;
    private readonly PlaybackStateService _state;

    public ExpandedPlayerShareSaveController(
        PlaybackStateService state,
        HttpClient httpClient,
        PlayCoreBase playCore,
        INotificationService notification,
        Func<string> getSongTitle)
    {
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _playCore = playCore ?? throw new ArgumentNullException(nameof(playCore));
        _notification = notification ?? throw new ArgumentNullException(nameof(notification));
        _getSongTitle = getSongTitle ?? throw new ArgumentNullException(nameof(getSongTitle));
    }

    /// <summary>Copy the current song name to the system clipboard.</summary>
    public void CopySongName()
    {
        var dataPackage = new DataPackage();
        dataPackage.SetText(_getSongTitle());
        Clipboard.SetContent(dataPackage);
    }

    /// <summary>Save the current album cover image to a user-chosen file.</summary>
    public async Task SaveAlbumImageAsync()
    {
        try
        {
            if (_state.CoverUri is not { } uri) return;
            var filepicker = new FileSavePicker
            {
                SuggestedFileName = (_playCore.CurrentSong?.Name ?? _state.NowPlayingSnapshot?.Name ?? "Cover") +
                                    "-Cover.jpg"
            };
            filepicker.FileTypeChoices.Add("图片文件", [".png", ".jpg"]);
            var file = await filepicker.PickSaveFileAsync();
            if (file is null) return;
            var bytes = await _httpClient.GetByteArrayAsync(uri);
            using var input = new System.IO.MemoryStream(bytes).AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(input);
            using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
            using var transaction = await file.OpenTransactedWriteAsync();
            transaction.Stream.Size = 0;
            var format = file.FileType.Equals(".png", StringComparison.OrdinalIgnoreCase)
                ? BitmapEncoder.PngEncoderId : BitmapEncoder.JpegEncoderId;
            var encoder = await BitmapEncoder.CreateAsync(format, transaction.Stream);
            encoder.SetSoftwareBitmap(bitmap);
            await encoder.FlushAsync();
            await transaction.CommitAsync();
        }
        catch (Exception ex)
        {
            _notification.ShowMessage("专辑封面保存失败", ex.Message);
        }
    }

}
