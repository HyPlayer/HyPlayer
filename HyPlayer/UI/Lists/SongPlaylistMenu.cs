using System;
using System.Globalization;
using HyPlayer.NeteaseProvider.Constants;
using HyPlayer.Platform.Playback.LocalProvider;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;
using HyPlayer.UI.Dialogs;
using Windows.UI.Xaml.Controls;

namespace HyPlayer.UI.Lists;

public static class SongPlaylistMenu
{
    internal static string? GetSongId(SingleSongBase? song)
    {
        var id = song switch
        {
            LocalSong local => local.NeteaseId,
            { ProviderId: "ncm", TypeId: NeteaseTypeIds.SingleSong } => song.ActualId,
            _ => null
        };
        return ValidId(id) ? id : null;
    }

    private static bool ValidId(string? id) =>
        long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0;

    public static MenuFlyout? ForSong(SingleSongBase? song) => ForId(GetSongId(song));

    public static MenuFlyout? ForId(string? id)
    {
        if (!ValidId(id)) return null;
        var add = new MenuFlyoutItem { Text = "添加到歌单", Icon = new SymbolIcon(Symbol.Add) };
        add.Click += async (_, _) => await new SongListSelect(id!).ShowAsync();
        return new MenuFlyout { Items = { add } };
    }
}
