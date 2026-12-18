using System;

namespace HyPlayer.LyricRenderer.Animator;

internal struct SpringMotion
{
    private const double RestDistance = 0.02;
    private const double RestSpeed = 0.5;

    public double Target;
    public double StartOffset;
    public double StartVelocity;
    public long StartTick;
    public double AngularFrequency;
    public double DampingRatio;
    public bool Settled;

    public static double FrequencyFor(double responseSeconds) =>
        2 * Math.PI / Math.Max(0.01, responseSeconds);

    public static double SettleSeconds(double responseSeconds) => 0.94 * responseSeconds;

    public readonly void Evaluate(long tick, out double position, out double velocity)
    {
        if (Settled)
        {
            position = Target;
            velocity = 0;
            return;
        }

        var time = Math.Max(0, (tick - StartTick) / (double)TimeSpan.TicksPerSecond);
        var frequency = AngularFrequency;
        var damping = DampingRatio;
        if (damping >= 0.999999)
        {
            var slope = StartVelocity + frequency * StartOffset;
            var envelope = Math.Exp(-frequency * time);
            position = Target + (StartOffset + slope * time) * envelope;
            velocity = (StartVelocity - frequency * slope * time) * envelope;
            return;
        }

        var decay = damping * frequency;
        var damped = frequency * Math.Sqrt(1 - damping * damping);
        var quadrature = (StartVelocity + decay * StartOffset) / damped;
        var decayed = Math.Exp(-decay * time);
        var (sine, cosine) = Math.SinCos(damped * time);
        position = Target + decayed * (StartOffset * cosine + quadrature * sine);
        velocity = decayed * ((quadrature * damped - decay * StartOffset) * cosine -
                              (StartOffset * damped + decay * quadrature) * sine);
    }

    public void Retarget(long tick, double target, double responseSeconds, double dampingRatio)
    {
        Evaluate(tick, out var position, out var velocity);
        Target = target;
        StartOffset = position - target;
        StartVelocity = velocity;
        StartTick = tick;
        AngularFrequency = FrequencyFor(responseSeconds);
        DampingRatio = Math.Clamp(dampingRatio, 0.05, 1);
        Settled = false;
    }

    public void Snap(double target)
    {
        Target = target;
        StartOffset = 0;
        StartVelocity = 0;
        Settled = true;
    }

    public void SettleIfAtRest(double position, double velocity)
    {
        if (Settled || Math.Abs(position - Target) > RestDistance || Math.Abs(velocity) > RestSpeed) return;
        StartOffset = 0;
        StartVelocity = 0;
        Settled = true;
    }
}
