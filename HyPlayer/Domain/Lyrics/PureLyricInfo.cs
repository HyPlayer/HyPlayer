using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace HyPlayer.Domain.Lyrics;

[JsonDerivedType(typeof(HyALRCLyricInfo), "ALRC")]
[JsonDerivedType(typeof(KaraokLyricInfo), "Karaok")]
public class PureLyricInfo
{
    public string PureLyrics { get; set; }
    public string TrLyrics { get; set; }
    public string NeteaseRomaji { get; set; }
    public List<LyricInfoMetadata> SongMetadata { get; set; } = [];
    public List<LyricInfoMetadata> LyricMetadata { get; set; } = [];
}
