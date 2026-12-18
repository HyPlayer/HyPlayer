using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using HyPlayer.PlayCore.Abstraction.Models;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;

namespace HyPlayer.Features.ListenTogether;

public interface IListenTogetherService : INotifyPropertyChanged
{
    ListenTogetherPhase Phase { get; }
    bool IsInRoom { get; }
    bool IsIdle { get; }
    bool IsDisconnected { get; }
    bool IsHost { get; }
    string RoomId { get; }
    string ShareLink { get; }
    string StatusMessage { get; }
    IReadOnlyList<ProviderListenTogetherUser> Users { get; }
    bool HasExistingRoom { get; }
    bool CanCreate { get; }
    string ExistingRoomText { get; }
    bool IsMulti { get; }
    bool IsDualRoom { get; }
    bool CanRequestSkip { get; }
    IReadOnlyList<ProviderMultiListenTogetherQueueItem> MultiQueue { get; }
    Task RefreshExistingRoomAsync();
    Task TakeOverAsync();
    Task EndExistingRoomAsync();
    Task CreateRoomAsync();
    Task CreateMultiRoomAsync();
    Task RecommendAsync(SingleSongBase song);
    Task RequestSkipAsync();
    Task JoinRoomAsync(ListenTogetherInvitation invitation);
    Task<ListenTogetherInvitation?> ResolveInvitationAsync(string text);
    Task ReconnectAsync();
    Task EndRoomAsync();
}
