using System.Text.Json;
using System.Text.Json.Serialization;

namespace FutureFrame.Core;

/// <summary>Persisted user preferences (everything shown in the main window).</summary>
public sealed class AppSettings
{
    public RenderSettings Render { get; set; } = new();
    public string Hotkey { get; set; } = Core.Hotkey.Default.ToString();
    /// <summary>Seconds to wait before grabbing the foreground window when no window is selected.</summary>
    public int StartDelaySeconds { get; set; } = 5;

    public AppSettings Normalize()
    {
        Render ??= new RenderSettings();
        Render = Render with
        {
            CustomFactor = double.IsFinite(Render.CustomFactor)
                ? Math.Clamp(Render.CustomFactor, ScalingMath.MinCustomFactor, ScalingMath.MaxCustomFactor) : 2.0,
            Sharpness = double.IsFinite(Render.Sharpness) ? Math.Clamp(Render.Sharpness, 0, 1) : 0.5,
            ScalingType = Enum.IsDefined(Render.ScalingType) ? Render.ScalingType : ScalingType.Fsr,
            ScaleMode = Enum.IsDefined(Render.ScaleMode) ? Render.ScaleMode : ScaleMode.Fit,
            FrameGen = Enum.IsDefined(Render.FrameGen) ? Render.FrameGen : FrameGenMode.Off,
        };
        if (!Core.Hotkey.TryParse(Hotkey, out _)) Hotkey = Core.Hotkey.Default.ToString();
        StartDelaySeconds = Math.Clamp(StartDelaySeconds, 0, 30);
        return this;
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
