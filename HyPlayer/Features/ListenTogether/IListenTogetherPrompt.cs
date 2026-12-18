using System.Threading.Tasks;

namespace HyPlayer.Features.ListenTogether;

public interface IListenTogetherPrompt
{
    Task<ListenTogetherTakeoverChoice> AskAsync(ListenTogetherPromptRequest request);
}
