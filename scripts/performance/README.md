# Lyric performance probes

## Lyric layout and layer residency

Use `Measure-LyricResources.ps1 -BaselineAssembly <previous-managed-HyPlayer.dll>` in PowerShell 7
from the repository root. Preserve the old managed assembly before rebuilding HyPlayer.slnx
with Visual Studio MSBuild in Release x64. The default current path is the Release x64
HyPlayer.Playback.Tests output. Both builds must have matching dependencies. The standalone
probe uses the tests' Win2D host and needs Windows x64 and the .NET 10 SDK.

The script runs five pairs of fresh processes in alternating order. Wait for builds and other
GPU-heavy activity to finish first. Each process runs command lists and bitmap caching with
both auxiliary layers on, then off. Each case warms 12 lines, then loads 120 synthetic lines
at 800 × 600 DIP and 96 DPI by default. Use `-Dpi 144` to check 150% scaling. Half the lines
have explicit word times. A large layout budget forces all
lines through the first draw to measure total layout work. The app normally spreads that
work over several frames.

Each CSV records total layout submission time, thread allocations, the live managed heap
delta after forced collections, and the byte size of the glyph draw struct. The timing
blocks sample 120 steady frames, 40 seeks in 17-line strides, and 40 ordinary transitions.
Each transition is sampled 20 ms after a boundary with an additional three untimed draws
around it. Compare medians and tails across process pairs. Readback occurs outside the
timed blocks. CPU submission time does not measure display latency.

The image counts include only standalone text, translation and transliteration images.
They exclude combined idle command lists. The pixel total sums only text layer render targets
after the seek block. It excludes blur targets, other Win2D surfaces, and driver allocations.
Neither this total nor the managed heap delta is a VRAM measurement.
Raw outputs and environment data go under `artifacts/performance/lyric-resources` unless
`-OutputDirectory` is supplied.

## Lyric playback and glyph submission

Use a saved managed assembly from the previous revision. Build the solution with
Visual Studio MSBuild for Release x64, then run the playback probes in PowerShell 7.

```powershell
./scripts/performance/Measure-LyricResources.ps1 -BaselineAssembly $previousDll -Scenario Playback -Rounds 3
./scripts/performance/Measure-LyricResources.ps1 -BaselineAssembly $previousDll -Scenario Paced -Rounds 3
```

Both cases use the built-in layouter with 600 synthetic lines, translation,
transliteration, wrapping, mixed writing directions and default elastic scrolling.
Playback warms 80 frames and measures six blocks of 240 frames without waiting.
Paced warms 360 frames and measures three blocks of 240, sleeping for the remainder
of each 16 ms interval. The clock advances by 16 ms per frame in both cases.
The CSV includes managed bytes on the drawing thread, CPU submission percentiles,
layout frame counts and a pixel digest for the last frame of each block. The script
checks paired digests. Sleep and readback stay outside the measurement.

The optional HyPlayer.LyricDrawing.dll is built from the app's Win2D headers
when the corresponding x64 or ARM64 Visual C++ tools are installed. The script
copies the current dependencies to both variants and records the DLL hash when
present. A baseline that predates native submission ignores the DLL. To check
fallback, run LyricSubmissionTests from a clean output directory built with
`/p:EnableNativeLyricDrawing=false` or from a separate copy without the DLL.
An old DLL in an incremental output directory can still be loaded.

## Expanded player memory

Start HyPlayer Dev in compact mode with a track playing. Keep the window visible,
use the same track, window size and background settings across builds, and run
`./scripts/performance/Measure-LyricMemory.ps1 -Rounds 10` in PowerShell on Windows.
The probe invokes the Dev window's expand and collapse buttons through UI Automation.
It writes a CSV under `artifacts/performance/lyrics-memory` and leaves playback running.

Compare the median and range for each stage. Expanded and Closed are sampled three
seconds after the corresponding action. Settled is sampled another three seconds
later. Compare dedicated GPU memory against Start within each run and check whether
thread and handle counts return to their compact levels. GPU memory and process
private bytes are separate metrics and should not be added together. For native
snapshots, run a separate pass with matching NativeAOT symbols to avoid changing
the timing of this probe.

## Direct drawing

`Measure-DirectLyricDrawing.ps1 -BaselineDirectory <managed-b649fb4c-output>` builds isolated
before/after Win2D probes against already-built app assemblies. Build the product with
VS/MSBuild first. Preserve the baseline app DLL and dependencies before rebuilding the checkout.
The output directory is `artifacts/performance/lyrics-direct`.

It measures actual Win2D command submission for timed words, long wrapped text, multiple
lines, scrolling, and the retained line presets. Five fresh process pairs alternate order;
each process warms 300 frames then measures 200 frames. The two appearances are SoftDepth
and SoftLift in the default cases. Readback drains the GPU after measurement.

`median_us` and `p95_us` are CPU submission times, not end-to-end compositor frame times.
`bytes_per_frame` is thread-local managed allocation, `cpu_ms` is process CPU time, and
`private_bytes` is process private memory, not VRAM. GPU/compositor pacing and VRAM require
an application trace and are not inferred from these probes. See `DirectLyricDrawingResults.md`.

## Historical glyph-layout probe

The following results predate the removal of the expression pipeline. Its pruning probe
has been removed along with that pipeline.

# Lyric CPU component probe

Run from a fresh PowerShell 7 process on Windows:

```powershell
pwsh -NoProfile -File scripts/performance/Measure-LyricCpu.ps1 > artifacts/performance/lyrics-cpu/results.csv
```

Create the output directory before shell redirection on a fresh checkout:

```powershell
New-Item -ItemType Directory -Force artifacts/performance/lyrics-cpu
```

The probe extracts the actual glyph-boundary method from the baseline commit and
working tree, compiles both with optimization enabled, and compares 10,000 seeded
maps before measuring. Repeated/nonmonotone maps cover cluster boundary semantics;
the timed inputs model 24, 80, and 256 adjacent CJK glyphs. Each variant receives
5,000 warmup layouts and nine alternating rounds of 20,000 layouts. Input setup is
outside the measurement; results are consumed and allocation is measured on the
current thread. Record median, minimum, and maximum across rounds, rather than a
single fastest result. `probe.cs` and `environment.txt` preserve the source and host
metadata. Keep the generated artifacts out of Git.

This is an optimized JIT CPU component measurement, not a UWP/NativeAOT/Win2D or
GPU benchmark. Do not translate the speedup into a frame-rate claim. Stop builds
and other heavy workloads before collecting comparable measurements.

## Changes under investigation

- Glyph boundary collection used to scan the entire remaining run even after
  finding the next adjacent glyph index. No closer integer index can exist, so
  terminating here preserves the result for unordered maps as well. A contiguous
  run now needs N-1 map reads rather than N(N-1)/2. This affects layout creation,
  font changes, and resizing, not every warmed rendering frame.
- Focused rendering never consumed its `TextRenderFrame` argument. Removing its
  construction eliminates the resolver's token scans and one frame object per
  active focused line per frame. The legacy rendering branch still resolves its
  frame normally. No GPU resources, reveal math, or effect order are changed.

`LyricGlyphBoundaryTests` checks both the exact read-count budget and equivalence
against a full-scan oracle. Existing focused reveal/timeline tests cover rendering
math. The old expression-profile JSON context has since been removed. Numeric settings now use the app source-generated context.

Remaining candidates require separate measurement: wheel-event `IndexOf` scans,
per-glyph profile dispatch, native glyph resource creation, feathered masks, and
GPU/compositor frame pacing. No dominant whole-application bottleneck has been
established by this component probe.
