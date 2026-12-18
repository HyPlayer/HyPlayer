using System.Collections.Generic;

namespace HyPlayer.Domain.Lyrics;

public class HyLyricInfo
{
    public List<SongLyric> Lyrics { get; set; } = [];
    public List<LyricInfoMetadata> LyricMetadata { get; set; } = [];
    public List<LyricInfoMetadata> SongMetadata { get; set; } = [];
    public PureLyricInfo PureLyricInfo { get; set; }
}
