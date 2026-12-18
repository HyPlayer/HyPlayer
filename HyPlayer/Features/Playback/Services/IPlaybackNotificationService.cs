using System.Threading.Tasks;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;

namespace HyPlayer.Features.Playback.Services;

public interface IPlaybackNotificationService
{
    /// <summary>
    ///     曲目切换时调用（更新 SMTC 和封面）
    /// </summary>
    Task OnTrackChangedAsync(SingleSongBase providerItem);
}
