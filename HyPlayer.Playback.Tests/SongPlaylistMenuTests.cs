using HyPlayer.NeteaseProvider.Models;
using HyPlayer.Platform.Playback.LocalProvider;
using HyPlayer.UI.Lists;
using TUnit.Core;

namespace HyPlayer.Playback.Tests;

public sealed class SongPlaylistMenuTests
{
    [Test]
    public async Task Uses_the_clicked_song_id_for_online_cloud_and_mapped_local_songs()
    {
        await Assert.That(SongPlaylistMenu.GetSongId(new NeteaseSong { Artists = [], ActualId = "123" })).IsEqualTo("123");
        await Assert.That(SongPlaylistMenu.GetSongId(new NeteaseCloudLibraryItem { ActualId = "456" })).IsEqualTo("456");
        await Assert.That(SongPlaylistMenu.GetSongId(new LocalSong { ActualId = "track.flac", NeteaseId = "789" })).IsEqualTo("789");
    }

    [Test]
    public async Task Rejects_programs_even_with_a_main_song_and_never_submits_local_paths()
    {
        var program = new NeteaseRadioProgram { ActualId = "12", MainSong = new NeteaseSong { Artists = [], ActualId = "34" } };
        await Assert.That(SongPlaylistMenu.GetSongId(program)).IsNull();
        await Assert.That(SongPlaylistMenu.GetSongId(new LocalSong { ActualId = "track.flac" })).IsNull();
        await Assert.That(SongPlaylistMenu.GetSongId(new NeteaseSong { Artists = [], ActualId = "0" })).IsNull();
    }
}
