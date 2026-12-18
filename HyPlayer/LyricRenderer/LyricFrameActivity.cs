using System;

namespace HyPlayer.LyricRenderer
{
    [Flags]
    public enum LyricFrameActivity
    {
        None = 0,
        LineChange = 1,
        Layout = 2,
        Seek = 4
    }
}
