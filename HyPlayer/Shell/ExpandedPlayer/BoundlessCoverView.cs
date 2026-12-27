using System.Numerics;
using Windows.UI;
using Windows.UI.Composition;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using CommunityToolkit.WinUI.Animations;
using HyPlayer.UI.Controls;
using HyPlayer.UI.Controls.Primitives;
using Microsoft.Graphics.Canvas.Effects;

namespace HyPlayer.Shell.ExpandedPlayer;

// Mask the live visual so static artwork and dynamic covers share the same fade.
public sealed partial class BoundlessCoverView : RedirectVisualView
{
    protected override void OnAttachVisuals()
    {
        base.OnAttachVisuals();
        // The child is redirected to a composition visual. Keep the entire cover tappable.
        LayoutRoot?.Background = new SolidColorBrush(Colors.Transparent);
    }

    public BoundlessCoverView()
    {
        var compositor = RootVisual.Compositor;
        var fade = compositor.CreateLinearGradientBrush();
        fade.StartPoint = Vector2.Zero;
        fade.EndPoint = Vector2.UnitX;
        fade.CreateColorStopsWithEasingFunction(EasingType.Sine, EasingMode.EaseInOut, 0.48f, 1f);

        var effect = new AlphaMaskEffect
        {
            Source = new CompositionEffectSourceParameter("Artwork"),
            AlphaMask = new CompositionEffectSourceParameter("Fade")
        };
        var brush = compositor.CreateEffectFactory(effect).CreateBrush();
        brush.SetSourceParameter("Artwork", ChildVisualBrush);
        brush.SetSourceParameter("Fade", fade);
        RootVisual.Brush = brush;
    }
}
