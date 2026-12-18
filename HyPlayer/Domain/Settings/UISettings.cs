using System;
using Windows.Storage;
using CommunityToolkit.Mvvm.DependencyInjection;
using HyPlayer.UI.Playback.PlayBar;

namespace HyPlayer.Domain.Settings;

/// <summary>
///     Settings related to UI appearance, themes, animations, and visual effects.
/// </summary>
public partial class UISettings : SettingsBase
{
    protected override string SectionName => "ui";

    /// <summary>
    ///     Theme request (Auto, Light, Dark).
    /// </summary>
    public ThemeRequest ThemeRequest
    {
        get => GetSettings(nameof(ThemeRequest), ThemeRequest.Auto);
        set => SetSettings(nameof(ThemeRequest), (int)value);
    }

    /// <summary>
    ///     Whether expand animation is enabled.
    /// </summary>
    public bool ExpandAnimation
    {
        get => GetSettings(nameof(ExpandAnimation), true);
        set => SetSettings(nameof(ExpandAnimation), value ? "true" : "false");
    }

    /// <summary>
    ///     Lyric alignment setting.
    /// </summary>
    public LyricAlignment LyricAlignment
    {
        get => GetSettings(nameof(LyricAlignment), LyricAlignment.Left);
        set => SetSettings(nameof(LyricAlignment), (int)value);
    }

    /// <summary>
    ///     Lyric font size override (0 = default).
    /// </summary>
    public int LyricSize
    {
        get => GetSettings(nameof(LyricSize), 0);
        set => SetSettings(nameof(LyricSize), value);
    }

    /// <summary>
    ///     Color generator type for theming.
    /// </summary>
    public ColorGeneratorType ColorGeneratorType
    {
        get => GetSettings(nameof(ColorGeneratorType), ColorGeneratorType.Auto);
        set => SetSettings(nameof(ColorGeneratorType), (int)value);
    }

    /// <summary>
    ///     Expanded player background type.
    /// </summary>
    public BackgroundType ExpandedPlayerBackgroundType
    {
        get
        {
            var value = GetSettings(nameof(ExpandedPlayerBackgroundType), (int)BackgroundType.Isolation);
            return Enum.IsDefined(typeof(BackgroundType), value)
                ? (BackgroundType)value
                : BackgroundType.Isolation;
        }
        set
        {
            if (SetSettings(nameof(ExpandedPlayerBackgroundType), (int)value))
            {
                OnPropertyChanged(nameof(BackgroundIndex));
                OnPropertyChanged(nameof(UseCoverBlur));
            }
        }
    }

    public bool UseCoverBlur => ExpandedPlayerBackgroundType == BackgroundType.CoverBlur;

    private static readonly BackgroundType[] _backgrounds = Enum.GetValues<BackgroundType>();

    public int BackgroundIndex
    {
        get => Array.IndexOf(_backgrounds, ExpandedPlayerBackgroundType);
        set
        {
            if (value >= 0 && value < _backgrounds.Length)
                ExpandedPlayerBackgroundType = _backgrounds[value];
        }
    }

    /// <summary>
    ///     Whether expanded player uses acrylic.
    /// </summary>
    public bool ExpandedUseAcrylic
    {
        get => GetSettings(nameof(ExpandedUseAcrylic), true);
        set => SetSettings(nameof(ExpandedUseAcrylic), value);
    }

    /// <summary>
    ///     Whether the expanded player displays Win2D rendering diagnostics.
    /// </summary>
    public bool ExpandedPlayerDebugMode
    {
        get => GetSettings(nameof(ExpandedPlayerDebugMode), false);
        set => SetSettings(nameof(ExpandedPlayerDebugMode), value);
    }

    /// <summary>
    ///     Whether playbar auto-hides.
    /// </summary>
    public bool AutoHidePlaybar
    {
        get => GetSettings(nameof(AutoHidePlaybar), false);
        set => SetSettings(nameof(AutoHidePlaybar), value);
    }

    /// <summary>
    ///     Auto-hide playbar timeout in seconds.
    /// </summary>
    public int AutoHidePlaybarTime
    {
        get => GetSettings(nameof(AutoHidePlaybarTime), 3);
        set
        {
            if (SetSettings(nameof(AutoHidePlaybarTime), value))
                Ioc.Default.GetRequiredService<IPlayBarAutoHideService>().SecondCounter = 0;
        }
    }

    /// <summary>
    ///     Whether playbar has margin.
    /// </summary>
    public bool PlayBarMargin
    {
        get => GetSettings(nameof(PlayBarMargin), true);
        set => SetSettings(nameof(PlayBarMargin), value);
    }

    /// <summary>
    ///     Whether to display shuffled list.
    /// </summary>
    public bool DisplayShuffledList
    {
        get => GetSettings(nameof(DisplayShuffledList), true);
        set => SetSettings(nameof(DisplayShuffledList), value);
    }

    /// <summary>
    ///     Whether to display maintenance info.
    /// </summary>
    public bool DisplayMaintain
    {
        get => GetSettings(nameof(DisplayMaintain), false);
        set => SetSettings(nameof(DisplayMaintain), value);
    }

    /// <summary>
    ///     Whether popup notifications are disabled.
    /// </summary>
    public bool DisablePopUp
    {
        get => GetSettings(nameof(DisablePopUp), false);
        set => SetSettings(nameof(DisablePopUp), value);
    }

    /// <summary>
    ///     Whether canary channel is available.
    /// </summary>
    public bool CanaryChannelAvailability
    {
        get => GetSettings(nameof(CanaryChannelAvailability), false);
        set => SetSettings(nameof(CanaryChannelAvailability), value);
    }

    /// <summary>
    ///     Update source channel.
    /// </summary>
    public UpdateSource UpdateSource
    {
        get => GetSettings(nameof(UpdateSource), UpdateSource.Release);
        set => SetSettings(nameof(UpdateSource), (int)value);
    }

    public bool ExpandedAutoCollapsePlaybar
    {
        get => GetSettings(nameof(ExpandedAutoCollapsePlaybar), true);
        set => SetSettings(nameof(ExpandedAutoCollapsePlaybar), value);
    }

    public static bool AcrylicAvailability =>
        new Windows.UI.ViewManagement.UISettings().AdvancedEffectsEnabled &&
        Windows.UI.Composition.CompositionCapabilities.GetForCurrentView().AreEffectsFast();
}
