#nullable enable
using HyPlayer.LyricRenderer.Abstraction;
using System;
using System.Threading.Tasks;

namespace HyPlayer.Features.Lyrics.Effects;

/// <summary>Persists numeric lyric settings independently of legacy hylfx files.</summary>
public interface ILyricRenderSettingsService
{
    event EventHandler<LyricRenderSettingsChangedEventArgs>? SettingsChanged;
    LyricRenderSettings Current { get; }
    Task InitializeAsync();
    void Commit(LyricRenderSettings settings);
}
