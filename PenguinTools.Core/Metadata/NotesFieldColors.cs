using System.Globalization;

namespace PenguinTools.Core.Metadata;

/// <summary>The two 24-bit sRGB tint parameters of a generated notes field.</summary>
public sealed record NotesFieldColors(int A, int B)
{
    public static NotesFieldColors Neutral { get; } = new(0x1E1E1E, 0x505050);

    public static bool TryParseRgb(string text, out int rgb)
    {
        var digits = text.AsSpan();
        if (digits.StartsWith("#", StringComparison.Ordinal))
        {
            digits = digits[1..];
        }
        rgb = 0;
        return digits.Length == 6 &&
            int.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out rgb);
    }
}
