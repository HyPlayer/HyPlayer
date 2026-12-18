using System.Collections.Generic;

namespace HyPlayer.UI.TeachingTips;

public interface ITeachingTipService
{
    Queue<TeachingTipItem> Items { get; }
    object? Tip { get; set; }
    void Roll(bool passiveRoll = true);
    void Clear();
    void InvokeAction();
}
