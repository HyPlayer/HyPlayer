using System;

namespace HyPlayer.Domain.Settings;

// The settings page still uses the historical Setting facade.  These aliases
// keep that page source-compatible with the split settings objects.
public partial class PlaybackSettings
{
    public string audioRate { get => AudioRate; set => AudioRate = value; }

    private bool _abRepeatStatus;
    private TimeSpan _abStartPoint;
    private TimeSpan _abEndPoint;
    public bool ABRepeatStatus { get => _abRepeatStatus; set => _abRepeatStatus = value; }
    public TimeSpan ABStartPoint { get => _abStartPoint; set => _abStartPoint = value; }
    public string ABStartPointFriendlyValue => _abStartPoint.ToString();
    public TimeSpan ABEndPoint { get => _abEndPoint; set => _abEndPoint = value; }
    public string ABEndPointFriendlyValue => _abEndPoint.ToString();
}
