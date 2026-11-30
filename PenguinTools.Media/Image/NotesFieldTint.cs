using System.Globalization;

namespace PenguinTools.Media;

internal static class NotesFieldTint
{
    // RGB payloads in the embedded nf_dummy template. Preserve both alpha bytes.
    internal const int ColorAOffset = 0x44C;
    internal const int ColorBOffset = 0xB94;

    public static void Apply(byte[] template, NotesFieldColors colors)
    {
        WriteRgb(template.AsSpan(ColorAOffset, 3), colors.A);
        WriteRgb(template.AsSpan(ColorBOffset, 3), colors.B);
    }

    private static void WriteRgb(Span<byte> destination, int rgb)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(rgb);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(rgb, 0xFFFFFF);
        destination[0] = (byte)(rgb >> 16);
        destination[1] = (byte)(rgb >> 8);
        destination[2] = (byte)rgb;
    }

    public static NotesFieldColors FromPalette(string output)
    {
        var lines = output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length is < 1 or > 4)
        {
            throw new InvalidDataException("Expected one to four stage palette colors.");
        }

        var palette = new List<(int Red, int Green, int Blue, int Count)>(lines.Length);
        foreach (var line in lines)
        {
            if (line.Split(' ') is not [var hex, var countText] || !NotesFieldColors.TryParseRgb(hex, out var rgb) ||
                !int.TryParse(countText, NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count <= 0)
            {
                throw new InvalidDataException("Invalid image-tools stage palette.");
            }
            palette.Add((rgb >> 16, (rgb >> 8) & 255, rgb & 255, count));
        }

        var total = palette.Sum(color => (long)color.Count);
        long bestScore = 0;
        var result = NotesFieldColors.Neutral;
        foreach (var (red, green, blue, count) in palette)
        {
            var chroma = Math.Max(red, Math.Max(green, blue)) - Math.Min(red, Math.Min(green, blue));
            // Small accents and near-neutral pixels should not set the tint for an entire lane.
            var score = (long)count * Math.Min(chroma, 96);
            if (count * 5L < total || chroma < 20 || score <= bestScore)
            {
                continue;
            }
            bestScore = score;
            var luma = 0.2126 * red + 0.7152 * green + 0.0722 * blue;
            int Tint(int level)
            {
                int Channel(int value) => (int)Math.Round(level * (1 + (value - luma) / 255));
                return (Channel(red) << 16) | (Channel(green) << 8) | Channel(blue);
            }
            result = new NotesFieldColors(Tint(30), Tint(80));
        }
        return result;
    }
}
