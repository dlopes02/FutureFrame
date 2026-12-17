using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FutureFrame.Core;

/// <summary>Per-game configuration matched by executable process name (without .exe).</summary>
public sealed class GameProfile : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public const string DefaultId = "default";

    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = string.Empty;
    /// <summary>Process name without extension, e.g. "eldenring" or "cs2". Empty for the Default profile.</summary>
    public string ProcessName { get; set; } = string.Empty;
    public bool AutoScale { get; set; } = true;
    public RenderSettings Render { get; set; } = new();

    [JsonIgnore]
    public bool IsDefault => string.Equals(Id, DefaultId, StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public string DisplayLabel => IsDefault
        ? Localization.Get("ProfileDefault")
        : (AutoScale ? $"{Name} ({ProcessName}) • Auto" : $"{Name} ({ProcessName})");

    public void NotifyDisplayChanged()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayLabel)));
    }

    public static string NormalizeProcessName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string trimmed = raw.Trim();
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^4];
        return Path.GetFileName(trimmed).Trim();
    }

    public GameProfile Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N")[..8];
        ProcessName = NormalizeProcessName(ProcessName);
        if (string.IsNullOrWhiteSpace(Name))
            Name = IsDefault ? Localization.Get("ProfileDefault") : (string.IsNullOrEmpty(ProcessName) ? Localization.Get("ProfileFallbackName") : ProcessName);
        Render = AppSettings.NormalizeRender(Render);
        return this;
    }

    public override string ToString() => DisplayLabel;
}

/// <summary>Persisted user preferences (default profile, per-game profiles, tray & hotkey).</summary>
public sealed class AppSettings
{
    public RenderSettings Render { get; set; } = new();
    public List<GameProfile> Profiles { get; set; } = [];
    public string Hotkey { get; set; } = Core.Hotkey.Default.ToString();
    /// <summary>Seconds to wait before grabbing the foreground window when no window is selected.</summary>
    public int StartDelaySeconds { get; set; } = 5;
    /// <summary>When true, clicking the window close button (X) hides FutureFrame to the System Tray.</summary>
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool StartMinimized { get; set; } = false;
    public bool AutoScaleEnabled { get; set; } = true;
    public string Language { get; set; } = Localization.Portuguese;

    internal static RenderSettings NormalizeRender(RenderSettings? render)
    {
        render ??= new RenderSettings();
        return render with
        {
            CustomFactor = double.IsFinite(render.CustomFactor)
                ? Math.Clamp(render.CustomFactor, ScalingMath.MinCustomFactor, ScalingMath.MaxCustomFactor) : 2.0,
            Sharpness = double.IsFinite(render.Sharpness) ? Math.Clamp(render.Sharpness, 0, 1) : 0.5,
            ScalingType = Enum.IsDefined(render.ScalingType) ? render.ScalingType : ScalingType.Fsr,
            ScaleMode = Enum.IsDefined(render.ScaleMode) ? render.ScaleMode : ScaleMode.Fit,
            FrameGen = Enum.IsDefined(render.FrameGen) ? render.FrameGen : FrameGenMode.Off,
            AdaptiveTargetFps = Math.Clamp(render.AdaptiveTargetFps, RenderSettings.MinAdaptiveTargetFps, RenderSettings.MaxAdaptiveTargetFps),
            FrameGenEngine = Enum.IsDefined(render.FrameGenEngine) ? render.FrameGenEngine : FrameGenEngine.Auto,
            HudPosition = Enum.IsDefined(render.HudPosition) ? render.HudPosition : HudPosition.TopLeft,
        };
    }

    public AppSettings Normalize()
    {
        Render = NormalizeRender(Render);
        Profiles ??= [];
        Profiles = Profiles
            .Where(p => p != null && !p.IsDefault)
            .Select(p => p.Normalize())
            .Where(p => !string.IsNullOrWhiteSpace(p.ProcessName))
            .ToList();
        if (!Core.Hotkey.TryParse(Hotkey, out _)) Hotkey = Core.Hotkey.Default.ToString();
        StartDelaySeconds = Math.Clamp(StartDelaySeconds, 0, 30);
        Language = Localization.Normalize(Language);
        return this;
    }
}

/// <summary>Pure helper for matching a running window's process name against configured auto-scale profiles.</summary>
public static class ProfileMatcher
{
    public static GameProfile? FindAutoScaleProfile(IEnumerable<GameProfile> profiles, string? processName)
    {
        string normalized = GameProfile.NormalizeProcessName(processName);
        if (string.IsNullOrEmpty(normalized)) return null;

        return profiles.FirstOrDefault(p =>
            !p.IsDefault &&
            p.AutoScale &&
            string.Equals(p.ProcessName, normalized, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>Loads/saves <see cref="AppSettings"/> as JSON. Never throws on corrupt files.</summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public string FilePath { get; }

    public SettingsStore(string? filePath = null)
    {
        FilePath = filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FutureFrame", "settings.json");
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Options);
                if (loaded != null) return loaded.Normalize();
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // fall through to defaults
        }
        return new AppSettings().Normalize();
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        string tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, Options));
        File.Move(tmp, FilePath, overwrite: true);
    }
}
