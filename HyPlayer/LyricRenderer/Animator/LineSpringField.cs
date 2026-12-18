namespace HyPlayer.LyricRenderer.Animator;

internal sealed class LineSpringField
{
    private Line[] _lines = [];

    public int Count { get; private set; }

    public void Reset(int count)
    {
        if (_lines.Length < count) _lines = new Line[count];
        Count = count;
        for (var index = 0; index < count; index++)
        {
            _lines[index] = default;
            _lines[index].Spring.Settled = true;
        }
    }

    public double Goal(int index) => _lines[index].Goal;

    public bool IsMoving(int index) => !_lines[index].Spring.Settled || _lines[index].HasPending;

    public void Snap(int index, double target)
    {
        ref var line = ref _lines[index];
        line.Spring.Snap(target);
        line.Goal = target;
        line.HasPending = false;
    }

    public void Shift(int index, double delta)
    {
        ref var line = ref _lines[index];
        line.Spring.Target += delta;
        line.Goal += delta;
    }

    public void Retarget(int index, double goal, long tick, long delayTicks, double responseSeconds,
        double dampingRatio)
    {
        ref var line = ref _lines[index];
        line.Goal = goal;
        if (delayTicks <= 0)
        {
            line.HasPending = false;
            line.Spring.Retarget(tick, goal, responseSeconds, dampingRatio);
            return;
        }

        line.HasPending = true;
        line.PendingTick = tick + delayTicks;
        line.PendingResponse = responseSeconds;
        line.PendingDamping = dampingRatio;
    }

    public double Advance(int index, long tick, out double velocity)
    {
        ref var line = ref _lines[index];
        if (line.HasPending && tick >= line.PendingTick)
        {
            line.HasPending = false;
            line.Spring.Retarget(line.PendingTick, line.Goal, line.PendingResponse, line.PendingDamping);
        }

        line.Spring.Evaluate(tick, out var position, out velocity);
        if (!line.HasPending) line.Spring.SettleIfAtRest(position, velocity);
        return position;
    }

    private struct Line
    {
        public SpringMotion Spring;
        public double Goal;
        public long PendingTick;
        public double PendingResponse;
        public double PendingDamping;
        public bool HasPending;
    }
}
