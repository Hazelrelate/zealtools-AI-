using System.Globalization;

namespace SelectionAssistant.Infrastructure.Triggering;

[Flags]
public enum HotKeyModifiers : uint
{
    None = 0,
    Alt = 0x0001,
    Control = 0x0002,
    Shift = 0x0004,
    Windows = 0x0008
}

public readonly record struct HotKeyGesture(HotKeyModifiers Modifiers, uint VirtualKey)
{
    public static HotKeyGesture Parse(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw InvalidGesture();
        }

        var modifiers = HotKeyModifiers.None;
        uint? virtualKey = null;
        foreach (var rawPart in value.Split('+'))
        {
            var part = rawPart.Trim();
            if (part.Length == 0)
            {
                throw InvalidGesture();
            }

            if (TryParseModifier(part, out var modifier))
            {
                if ((modifiers & modifier) != 0)
                {
                    throw InvalidGesture();
                }

                modifiers |= modifier;
                continue;
            }

            if (virtualKey is not null || !TryParseKey(part, out var parsedKey))
            {
                throw InvalidGesture();
            }

            virtualKey = parsedKey;
        }

        return virtualKey is null
            ? throw InvalidGesture()
            : new HotKeyGesture(modifiers, virtualKey.Value);
    }

    private static bool TryParseModifier(string value, out HotKeyModifiers modifier)
    {
        modifier = value.ToUpperInvariant() switch
        {
            "CTRL" or "CONTROL" => HotKeyModifiers.Control,
            "ALT" => HotKeyModifiers.Alt,
            "SHIFT" => HotKeyModifiers.Shift,
            "WIN" or "WINDOWS" => HotKeyModifiers.Windows,
            _ => HotKeyModifiers.None
        };
        return modifier != HotKeyModifiers.None;
    }

    private static bool TryParseKey(string value, out uint virtualKey)
    {
        var upper = value.ToUpperInvariant();
        if (upper.Length == 1 && (upper[0] is >= 'A' and <= 'Z' or >= '0' and <= '9'))
        {
            virtualKey = upper[0];
            return true;
        }

        if (upper.Length is 2 or 3 && upper[0] == 'F' &&
            int.TryParse(upper.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var function) &&
            function is >= 1 and <= 24)
        {
            virtualKey = (uint)(0x70 + function - 1);
            return true;
        }

        virtualKey = 0;
        return false;
    }

    private static FormatException InvalidGesture() =>
        new("快捷键格式无效");
}
