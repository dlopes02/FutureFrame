namespace FutureFrame.Core;

/// <summary>Modifier flags matching the Win32 RegisterHotKey MOD_* values.</summary>
[Flags]
public enum HotkeyModifiers : uint
{
    None = 0,
    Alt = 0x1,
    Ctrl = 0x2,
    Shift = 0x4,
    Win = 0x8,
}

/// <summary>A global keyboard shortcut (modifiers + Win32 virtual-key code).</summary>
public readonly record struct Hotkey(HotkeyModifiers Modifiers, uint VirtualKey)
{
    public const uint MOD_NOREPEAT = 0x4000;

    public static Hotkey Default => new(HotkeyModifiers.Ctrl | HotkeyModifiers.Alt, 'S');

    public bool IsValid => VirtualKey != 0 && !IsModifierKey(VirtualKey);

    public override string ToString()
    {
        if (VirtualKey == 0) return string.Empty;
        var parts = new List<string>(5);
        if (Modifiers.HasFlag(HotkeyModifiers.Ctrl)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(HotkeyModifiers.Win)) parts.Add("Win");
        parts.Add(KeyName(VirtualKey));
        return string.Join("+", parts);
    }

    public static bool TryParse(string? text, out Hotkey hotkey)
    {
        hotkey = default;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var mods = HotkeyModifiers.None;
        uint vk = 0;
        foreach (var raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToUpperInvariant())
            {
                case "CTRL" or "CONTROL": mods |= HotkeyModifiers.Ctrl; break;
                case "ALT": mods |= HotkeyModifiers.Alt; break;
                case "SHIFT": mods |= HotkeyModifiers.Shift; break;
                case "WIN" or "WINDOWS": mods |= HotkeyModifiers.Win; break;
                default:
                    if (vk != 0) return false; // two non-modifier keys
                    vk = ParseKey(raw);
                    if (vk == 0) return false;
                    break;
            }
        }

        hotkey = new Hotkey(mods, vk);
        return hotkey.IsValid;
    }

    private static bool IsModifierKey(uint vk) => vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5;

    private static string KeyName(uint vk) => vk switch
    {
        >= 'A' and <= 'Z' or >= '0' and <= '9' => ((char)vk).ToString(),
        >= 0x70 and <= 0x87 => "F" + (vk - 0x6F),
        0x20 => "Space",
        0x09 => "Tab",
        0x0D => "Enter",
        0x1B => "Esc",
        0x2D => "Insert",
        0x2E => "Delete",
        0x24 => "Home",
        0x23 => "End",
        0x21 => "PageUp",
        0x22 => "PageDown",
        0x13 => "Pause",
        0x91 => "ScrollLock",
        >= 0x60 and <= 0x69 => "Num" + (vk - 0x60),
        _ => $"VK{vk:X2}",
    };

    private static uint ParseKey(string name)
    {
        string n = name.ToUpperInvariant();
        if (n.Length == 1 && (char.IsAsciiLetterUpper(n[0]) || char.IsAsciiDigit(n[0]))) return n[0];
        if (n.Length >= 2 && n[0] == 'F' && int.TryParse(n.AsSpan(1), out int f) && f is >= 1 and <= 24) return (uint)(0x6F + f);
        if (n.StartsWith("NUM") && int.TryParse(n.AsSpan(3), out int d) && d is >= 0 and <= 9) return (uint)(0x60 + d);
        if (n.StartsWith("VK") && uint.TryParse(n.AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out uint v)) return v;
        return n switch
        {
            "SPACE" => 0x20,
            "TAB" => 0x09,
            "ENTER" => 0x0D,
            "ESC" or "ESCAPE" => 0x1B,
            "INSERT" or "INS" => 0x2D,
            "DELETE" or "DEL" => 0x2E,
            "HOME" => 0x24,
            "END" => 0x23,
            "PAGEUP" or "PGUP" => 0x21,
            "PAGEDOWN" or "PGDN" => 0x22,
            "PAUSE" => 0x13,
            "SCROLLLOCK" => 0x91,
            _ => 0,
        };
    }
}
