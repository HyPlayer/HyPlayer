using ALRC.Abstraction;

namespace HyPlayer.Domain.Lyrics;

public class HyALRCLyricInfo : PureLyricInfo
{
    public ALRCFile ALRC { get; set; }
}
