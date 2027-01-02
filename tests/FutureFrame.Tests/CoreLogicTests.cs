using System.IO;
using FutureFrame.Core;
using Xunit;

namespace FutureFrame.Tests;

public class CoreLogicTests
{
    [Theory]
    [InlineData("Ctrl+Alt+S", HotkeyModifiers.Ctrl | HotkeyModifiers.Alt, (uint)'S')]
    [InlineData("Ctrl+Shift+F11", HotkeyModifiers.Ctrl | HotkeyModifiers.Shift, 0x7Au)]
    [InlineData("Alt+Enter", HotkeyModifiers.Alt, 0x0Du)]
    public void Hotkey_ParseAndFormat_RoundTrips(string text, HotkeyModifiers expectedMods, uint expectedVk)
    {
        Assert.True(Hotkey.TryParse(text, out var hk));
        Assert.True(hk.IsValid);
        Assert.Equal(expectedMods, hk.Modifiers);
        Assert.Equal(expectedVk, hk.VirtualKey);
        Assert.Equal(text, hk.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("Ctrl+Alt")]
    [InlineData("Ctrl+A+B")]
    [InlineData("UnknownKey")]
    public void Hotkey_RejectsInvalidInput(string invalid)
    {
        Assert.False(Hotkey.TryParse(invalid, out _));
    }

    [Fact]
    public void SettingsStore_RoundTripsAndNormalizesCorruptValues()
    {
        string dir = Path.Combine(Path.GetTempPath(), "FutureFrameTests_" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "settings.json");
        try
        {
            var store = new SettingsStore(path);
            var original = new AppSettings
            {
                Hotkey = "Ctrl+Shift+F9",
                StartDelaySeconds = 3,
                Render = new RenderSettings
                {
                    ScalingType = ScalingType.Fsr,
                    ScaleMode = ScaleMode.Custom,
                    CustomFactor = 99.0, // out of range -> clamped to 8.0
                    Sharpness = -2.0,    // out of range -> clamped to 0.0
                    FrameGen = FrameGenMode.X2,
                    VSync = false,
                },
            };

            store.Save(original);
            var loaded = store.Load();

            Assert.Equal("Ctrl+Shift+F9", loaded.Hotkey);
            Assert.Equal(3, loaded.StartDelaySeconds);
            Assert.Equal(ScalingType.Fsr, loaded.Render.ScalingType);
            Assert.Equal(FrameGenMode.X2, loaded.Render.FrameGen);
            Assert.Equal(ScalingMath.MaxCustomFactor, loaded.Render.CustomFactor);
            Assert.Equal(0.0, loaded.Render.Sharpness);
            Assert.False(loaded.Render.VSync);

            // Corrupt file falls back cleanly to defaults without throwing.
            File.WriteAllText(path, "{ broken json !!!");
            var fallback = store.Load();
            Assert.Equal(Hotkey.Default.ToString(), fallback.Hotkey);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void FpsCounter_ComputesExpectedRate()
    {
        const long freq = 1_000_000; // 1 tick = 1 us
        var fps = new FpsCounter(windowSeconds: 1.0, frequency: freq);

        // 61 ticks spaced 16_666.67 us apart -> ~60 FPS
        for (int i = 0; i <= 60; i++)
            fps.Tick((long)(i * (freq / 60.0)));

        double measured = fps.GetFps(freq);
        Assert.InRange(measured, 59.5, 60.5);
    }

    [Fact]
    public void FrameIntervalEstimator_IgnoresLongPauses()
    {
        var est = new FrameIntervalEstimator(alpha: 0.5);
        est.AddFrame(TimeSpan.FromMilliseconds(0));
        est.AddFrame(TimeSpan.FromMilliseconds(16.6));
        est.AddFrame(TimeSpan.FromMilliseconds(33.2));
        Assert.True(est.HasEstimate);
        Assert.InRange(est.IntervalMs, 16.0, 17.2);

        // A 500ms stall should be ignored rather than corrupting the half-frame pacing.
        est.AddFrame(TimeSpan.FromMilliseconds(533.2));
        Assert.InRange(est.IntervalMs, 16.0, 17.2);

        // Verify 24 FPS movie/series cadence (~41.67 ms) and 120 FPS game (~8.33 ms) are tracked dynamically.
        var movieEst = new FrameIntervalEstimator();
        Assert.False(movieEst.HasEstimate);
        movieEst.AddFrame(TimeSpan.FromMilliseconds(0));
        movieEst.AddFrame(TimeSpan.FromMilliseconds(41.67));
        movieEst.AddFrame(TimeSpan.FromMilliseconds(83.33));
        Assert.True(movieEst.HasEstimate);
        Assert.InRange(movieEst.IntervalMs, 41.0, 42.3);
    }

    [Fact]
    public void GameProfile_NormalizesProcessName_And_MatchesCaseInsensitively()
    {
        var profiles = new[]
        {
            new GameProfile { Name = "Elden Ring", ProcessName = "  EldenRing.EXE ", AutoScale = true }.Normalize(),
            new GameProfile { Name = "Manual Game", ProcessName = "manualgame.exe", AutoScale = false }.Normalize(),
        };

        Assert.Equal("EldenRing", profiles[0].ProcessName);

        var matched = ProfileMatcher.FindAutoScaleProfile(profiles, "eldenring");
        Assert.NotNull(matched);
        Assert.Equal("Elden Ring", matched!.Name);

        Assert.Null(ProfileMatcher.FindAutoScaleProfile(profiles, "manualgame"));
        Assert.Null(ProfileMatcher.FindAutoScaleProfile(profiles, "notepad"));
    }

    [Fact]
    public void SettingsStore_PersistsGameProfilesAndTrayOptions()
    {
        string dir = Path.Combine(Path.GetTempPath(), "FutureFrameProfiles_" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "settings.json");
        try
        {
            var store = new SettingsStore(path);
            var settings = new AppSettings
            {
                MinimizeToTrayOnClose = true,
                StartMinimized = true,
                AutoScaleEnabled = true,
                Profiles =
                [
                    new GameProfile
                    {
                        Name = "Hollow Knight",
                        ProcessName = "hollow_knight.exe",
                        AutoScale = true,
                        Render = new RenderSettings { ScalingType = ScalingType.Integer, FrameGen = FrameGenMode.X3 },
                    }
                ],
            };

            store.Save(settings);
            var loaded = store.Load();

            Assert.True(loaded.MinimizeToTrayOnClose);
            Assert.True(loaded.StartMinimized);
            Assert.Single(loaded.Profiles);
            Assert.Equal("hollow_knight", loaded.Profiles[0].ProcessName);
            Assert.Equal(ScalingType.Integer, loaded.Profiles[0].Render.ScalingType);
            Assert.Equal(FrameGenMode.X3, loaded.Profiles[0].Render.FrameGen);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Localization_AllKeysMatchBetweenPortugueseAndEnglish()
    {
        var ptKeys = Localization.PtStrings.Keys.OrderBy(k => k).ToList();
        var enKeys = Localization.EnStrings.Keys.OrderBy(k => k).ToList();

        Assert.Equal(ptKeys, enKeys);
        Assert.All(Localization.PtStrings.Values, v => Assert.False(string.IsNullOrWhiteSpace(v)));
        Assert.All(Localization.EnStrings.Values, v => Assert.False(string.IsNullOrWhiteSpace(v)));
    }

    [Fact]
    public void SettingsStore_PersistsAndNormalizesLanguage()
    {
        string dir = Path.Combine(Path.GetTempPath(), "FutureFrameLang_" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "settings.json");
        try
        {
            var store = new SettingsStore(path);

            store.Save(new AppSettings { Language = "EN" });
            Assert.Equal("en", store.Load().Language);

            store.Save(new AppSettings { Language = "fr" });
            Assert.Equal("pt", store.Load().Language);

            store.Save(new AppSettings
            {
                Render = new RenderSettings
                {
                    FrameGen = FrameGenMode.Adaptive,
                    AdaptiveTargetFps = 999,
                },
            });
            var clampedHigh = store.Load();
            Assert.Equal(FrameGenMode.Adaptive, clampedHigh.Render.FrameGen);
            Assert.Equal(RenderSettings.MaxAdaptiveTargetFps, clampedHigh.Render.AdaptiveTargetFps);

            store.Save(new AppSettings
            {
                Render = new RenderSettings
                {
                    FrameGen = FrameGenMode.Adaptive,
                    AdaptiveTargetFps = 5,
                },
            });
            Assert.Equal(RenderSettings.MinAdaptiveTargetFps, store.Load().Render.AdaptiveTargetFps);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void AdaptiveFramePacer_MaintainsSteadyCadence_AcrossFluctuatingGameFps()
    {
        const long freq = 10_000_000; // 10 MHz (100 ns ticks)
        var pacer = new AdaptiveFramePacer();
        var slots = new List<(long DueTicks, float Time)>();
        var allIntermediateTimes = new List<long>();

        // Fluctuating game intervals: 55 FPS (18.18ms), 72 FPS (13.89ms), 60 FPS (16.67ms), 83 FPS (12.05ms) targeting 180 FPS.
        double[] intervalsMs = [18.18, 13.89, 16.67, 12.05];
        long arrival = 1_000_000;
        long expectedStep = (long)((1000.0 / 180.0) * freq / 1000.0);

        foreach (double intervalMs in intervalsMs)
        {
            slots.Clear();
            bool scheduled = pacer.Schedule(arrival, intervalMs, 180, freq, slots, out long stepTicks);
            Assert.True(scheduled);
            Assert.Equal(expectedStep, stepTicks);
            Assert.True(slots.Count >= 2);
            Assert.Equal(1.0f, slots[^1].Time); // always ends with real-frame fallback

            for (int i = 0; i < slots.Count - 1; i++)
            {
                Assert.InRange(slots[i].Time, 0.0f, 1.0f);
                allIntermediateTimes.Add(slots[i].DueTicks);
            }

            arrival += (long)(intervalMs * freq / 1000.0);
        }

        // Verify consecutive scheduled slots are spaced by ~1/180s (within rounding/boundary tolerance).
        for (int i = 1; i < allIntermediateTimes.Count; i++)
        {
            long delta = allIntermediateTimes[i] - allIntermediateTimes[i - 1];
            Assert.InRange(delta, expectedStep - 2, expectedStep * 2 + 2);
        }
    }

    [Fact]
    public void AdaptiveFramePacer_PassesThrough_WhenSourceMeetsOrExceedsTarget()
    {
        const long freq = 10_000_000;
        var pacer = new AdaptiveFramePacer();
        var slots = new List<(long DueTicks, float Time)>();

        // Source at ~180 FPS (5.55ms) with target 180 FPS -> should pass through without interpolation.
        bool scheduled = pacer.Schedule(1_000_000, 5.55, 180, freq, slots, out _);
        Assert.False(scheduled);
        Assert.Empty(slots);
    }

    [Fact]
    public void AdaptiveFramePacer_Movie24To120_EndsWithRealFrameFallback()
    {
        const long freq = 10_000_000;
        var pacer = new AdaptiveFramePacer();
        var slots = new List<(long DueTicks, float Time)>();

        bool scheduled = pacer.Schedule(1_000_000, 1000.0 / 24.0, 120, freq, slots, out _);
        Assert.True(scheduled);
        Assert.True(slots.Count >= 5);
        Assert.True(slots[^1].Time >= 0.99f);
    }

    [Fact]
    public void AdaptiveFramePacer_24To560_ReachesTheTarget()
    {
        var pacer = new AdaptiveFramePacer();
        var slots = new List<(long DueTicks, float Time)>();
        pacer.Schedule(1_000_000, 1000.0 / 24.0, 560, 10_000_000, slots, out _);
        Assert.InRange(slots.Count, 23, 25);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    public void FixedFramePacer_KeepsEvenCadence_WhenRealFramesArriveUnevenly(int multiplier)
    {
        const long freq = 10_000_000;
        const double intervalMs = 1000.0 / 60.0;
        var pacer = new FixedFramePacer();
        var slots = new List<(long DueTicks, float Time)>();
        var shown = new List<long>();
        var random = new Random(7);
        double step = intervalMs / multiplier * freq / 1000.0;
        var arrivals = Enumerable.Range(1, 300)
            .Select(n => (long)((n * intervalMs + (random.NextDouble() - 0.5) * 2.0) * freq / 1000.0)).ToArray();

        for (int n = 0; n < arrivals.Length - 1; n++)
        {
            slots.Clear();
            pacer.Schedule(arrivals[n], intervalMs, multiplier, freq, slots, out _);
            Assert.Equal(1f, slots[^1].Time);
            // Whatever is still waiting when the next frame arrives is replaced, as in the render loop.
            shown.AddRange(slots.Where(s => s.DueTicks < arrivals[n + 1]).Select(s => Math.Max(s.DueTicks, arrivals[n])));
        }

        var gaps = shown.Skip(20).Zip(shown.Skip(21), (a, b) => (double)(b - a)).ToArray();
        double fps = gaps.Length * (double)freq / gaps.Sum();
        Assert.InRange(fps, 60 * multiplier * 0.99, 60 * multiplier * 1.01);
        double deviation = Math.Sqrt(gaps.Average(g => (g - step) * (g - step)));
        Assert.True(deviation < 0.06 * intervalMs * freq / 1000.0, $"Uneven output: {deviation / freq * 1000:0.00} ms");
    }

    /// <summary>Accepted frames per second for a video of the given rate mixed with extra captures.</summary>
    private static double AcceptedFps(double videoFps, double extraFps, long extraChange, long videoChange = 20_000)
    {
        var detector = new RepeatedFrameDetector();
        var events = new List<(double Time, long Change)>();
        for (double t = 0; t < 4000; t += 1000 / videoFps) events.Add((t, videoChange));
        if (extraFps > 0)
            for (double t = 1.5; t < 4000; t += 1000 / extraFps) events.Add((t, extraChange));
        return events.OrderBy(e => e.Time).Count(e => !detector.ShouldSkip(e.Change, e.Time) && e.Time >= 1000) / 3.0;
    }

    [Theory]
    [InlineData(24, 0, 0)]
    [InlineData(60, 0, 0)]
    [InlineData(24, 180, 0)]  // moving the mouse over a film
    [InlineData(30, 180, 0)]
    [InlineData(60, 180, 0)]
    [InlineData(24, 60, 300)] // animated progress bar or captions
    [InlineData(30, 60, 300)]
    public void RepeatedFrameDetector_KeepsOnlyTheFramesOfTheVideo(double videoFps, double extraFps, long extraChange)
        => Assert.InRange(AcceptedFps(videoFps, extraFps, extraChange), videoFps * 0.97, videoFps * 1.03);

    [Fact]
    public void RepeatedFrameDetector_KeepsQuietScenesAndStillImages()
    {
        var detector = new RepeatedFrameDetector();
        int accepted = 0;
        // Busy scene followed by one where only a mouth moves: no frame of the video may be lost.
        for (int n = 0; n < 48; n++)
            accepted += detector.ShouldSkip(n < 24 ? 20_000 : 150, n * 1000 / 24.0) ? 0 : 1;
        Assert.Equal(48, accepted);

        // Paused: after a moment every capture counts, so the cursor moves smoothly.
        accepted = 0;
        for (int n = 1; n <= 180; n++)
            accepted += detector.ShouldSkip(0, 2000 + n * 1000 / 180.0) ? 0 : 1;
        Assert.InRange(accepted, 155, 180);
    }

    [Fact]
    public void FixedFramePacer_StartsOver_AfterAPause()
    {
        const long freq = 10_000_000;
        var pacer = new FixedFramePacer();
        var slots = new List<(long DueTicks, float Time)>();
        pacer.Schedule(1_000_000, 16.67, 2, freq, slots, out _);
        slots.Clear();
        pacer.Schedule(90_000_000, 16.67, 2, freq, slots, out long step);
        Assert.Equal(2, slots.Count);
        Assert.InRange(slots[0].DueTicks, 90_000_000, 90_000_000 + step);
        Assert.Equal(0.5f, slots[0].Time);
    }

    [Fact]
    public void AdaptiveFramePacer_SupportsHighRefresh560Fps()
    {
        const long freq = 10_000_000;
        var pacer = new AdaptiveFramePacer();
        var slots = new List<(long DueTicks, float Time)>();
        long expectedStep = (long)((1000.0 / 560.0) * freq / 1000.0);

        // 120 FPS -> 560 FPS (~4.67x)
        bool scheduled120 = pacer.Schedule(1_000_000, 1000.0 / 120.0, 560, freq, slots, out long stepTicks120);
        Assert.True(scheduled120);
        Assert.Equal(expectedStep, stepTicks120);
        Assert.InRange(slots.Count, 4, 6);
        Assert.True(slots[^1].Time >= 0.99f);

        // 60 FPS -> 560 FPS (~9.33x)
        pacer.Reset();
        slots.Clear();
        bool scheduled60 = pacer.Schedule(2_000_000, 1000.0 / 60.0, 560, freq, slots, out long stepTicks60);
        Assert.True(scheduled60);
        Assert.Equal(expectedStep, stepTicks60);
        Assert.InRange(slots.Count, 9, 11);
        Assert.True(slots[^1].Time >= 0.99f);
    }
}
