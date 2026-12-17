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
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
