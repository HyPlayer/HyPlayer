namespace HyPlayer.Features.ListenTogether;

public sealed record ListenTogetherPromptRequest(
    string Title,
    string Description,
    string ContinueText,
    string EndText,
    string IgnoreText);
