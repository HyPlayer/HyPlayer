using HyPlayer.LyricRenderer.Abstraction;
using HyPlayer.LyricRenderer.Abstraction.Render;
using System;

// Copyright WXRIW, in Lyricify

namespace HyPlayer.LyricRenderer.RollingCalculators
{
    internal class LyricifyRollingCalculator : LineRollingCalculator
    {
        private const float DurationMs = 620;

        private const double TransitionPoint = 0.882;
        private const double TransitionValue = 0.836;
        private const double StartExponent = 3.08;
        private const double EndExponent = 3.14;

        protected static double f(double x)
        {
            if (x >= 0 && x <= TransitionPoint)
            {
                return Math.Pow(x / TransitionPoint, StartExponent) * TransitionValue / g(1);
            }
            else
            {
                return g(x) / g(1);
            }
        }

        protected static double g(double x)
        {
            return 1 - Math.Pow((1 - x) * 3 / 4 / (1 - TransitionPoint) + 1.0 / 4, EndExponent) * (1 - TransitionValue);
        }


        public override float CalculateCurrentY(float fromY, float targetY, RenderingLyricLine currentLine, RenderContext context)
        {
            var progress = 1.0f;
            var gap = currentLine.RuntimeIndex - context.CurrentLyricLineIndex;
            if (!(fromY < targetY) && gap >= 0)
            {
                progress = Math.Clamp((float)(context.PreciseLyricTime - context.CurrentKeyframe) / DurationMs, 0, 1);
                progress = 1 - progress;
                progress = (float)f(progress);
                progress = 1 - progress;
            }
            else
            {
                progress = Math.Clamp((float)(context.PreciseLyricTime - context.CurrentKeyframe) * 1.0f / 300, 0, 1);
            }
            return fromY + (targetY - fromY) * progress;
        }
    }
}
