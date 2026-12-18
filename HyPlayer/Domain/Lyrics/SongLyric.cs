using System;
using HyPlayer.Domain.Lyrics.LyricParser.Abstraction;

namespace HyPlayer.Domain.Lyrics;

public class SongLyric
{
    public static SongLyric PureSong { get; } = new()
        { LyricLine = new LrcLyricsLine("纯音乐 请欣赏", TimeSpan.Zero) };

    public static SongLyric NoLyric { get; } = new()
        { LyricLine = new LrcLyricsLine("无歌词 请欣赏", TimeSpan.Zero) };

    public static SongLyric LoadingLyric { get; } = new()
        { LyricLine = new LrcLyricsLine("加载歌词中...", TimeSpan.Zero) };

    public LyricLine LyricLine { get; set; }
    public string Translation { get; set; }
    public string Romaji { get; set; }

    public bool HaveTranslation => !string.IsNullOrEmpty(Translation);
    public bool HaveRomaji => !string.IsNullOrEmpty(Romaji);
}
