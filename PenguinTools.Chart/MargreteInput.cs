using System.Globalization;
using PenguinTools.Chart.Models;
using PenguinTools.Core.Diagnostic;
using U = PenguinTools.Chart.Models.umgr;

namespace PenguinTools.Chart;

/// <summary>Resolves input conventions from the document, independently of the exporting application's version.</summary>
internal static class MargreteInput
{
    internal const string DialectPrefix = "PenguinTools dialect:";
    internal const string ExtendedEditorMarker = "PenguinTools editor: extended";

    internal static bool IsEditorComment(string line)
    {
        var comment = line[1..].Trim();
        return comment == ExtendedEditorMarker ||
            (comment.StartsWith(DialectPrefix, StringComparison.Ordinal) &&
                comment[DialectPrefix.Length..].Trim() is "original" or "extended") ||
            line.StartsWith(SlideSegmentMetadata.CommentPrefix + "\t", StringComparison.Ordinal) ||
            line.StartsWith(LegacyCrashMetadata.Prefix + "\t", StringComparison.Ordinal);
    }

    // Versions, EXFIELD, AIR colors, note geometry and zero-origin timing
    // also occur in official files. Only positive format evidence opts in.
    internal static (EditorTarget Source, bool FixedBars) DetectUgc(IEnumerable<string> lines, int version)
    {
        bool? fixedBars = null;
        var marked = false;
        var originalCreator = false;
        var extendedCreator = false;
        var fixedExporter = false;
        foreach (var line in lines)
        {
            var text = line.Trim();
            if (!text.StartsWith('\''))
            {
                continue;
            }
            var comment = text[1..].Trim();
            marked |= comment == ExtendedEditorMarker ||
                text.StartsWith(SlideSegmentMetadata.CommentPrefix + "\t", StringComparison.Ordinal) ||
                text.StartsWith(LegacyCrashMetadata.Prefix + "\t", StringComparison.Ordinal);
            const string creator = "Created with Margrete v";
            if (comment.StartsWith(creator, StringComparison.Ordinal) &&
                Version.TryParse(comment[creator.Length..].Split(' ', '\t', '-', '+')[0], out var exporter))
            {
                originalCreator |= exporter.Major == 1;
                extendedCreator |= exporter.Major == 2 && exporter.Minor >= 3;
                fixedExporter |= exporter.Major == 2 && exporter.Minor == 3 && exporter.Build is >= 0 and <= 3;
            }
            else if (comment.StartsWith(DialectPrefix, StringComparison.Ordinal))
            {
                var value = comment[DialectPrefix.Length..].Trim();
                if (value is not ("original" or "extended"))
                {
                    continue;
                }
                var current = value == "extended";
                if (fixedBars.HasValue && fixedBars.Value != current)
                {
                    throw Invalid(MsgKeys.MgCrit_Ugc_bar_conflict);
                }
                fixedBars = current;
            }
        }
        if (originalCreator && extendedCreator)
        {
            throw Invalid(MsgKeys.MgCrit_Editor_conflict);
        }
        if (originalCreator || !(extendedCreator || marked || fixedBars == true))
        {
            return (version <= 8 ? EditorTarget.Legacy : EditorTarget.Standard, false);
        }
        if (version >= 9 && fixedBars == true)
        {
            throw Invalid(MsgKeys.MgCrit_Ugc_bar_conflict);
        }
        return (EditorTarget.Extended, version < 9 && (fixedBars ?? fixedExporter));
    }

    internal static bool IsFullyOutsidePlayableLanes(U.Note note) =>
        note.Lane >= 16 || note.Lane + (long)Math.Max(note.Width, 1) <= 0;

    internal static int? ClickCount(string? copyright)
    {
        int? result = null;
        foreach (var token in (copyright ?? "").Split(';').Select(t => t.Trim()))
        {
            const string prefix = "MGR_CLKCNT=";
            if (!token.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }
            if (!int.TryParse(token.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var count) ||
                (result.HasValue && result.Value != count))
            {
                throw Invalid(MsgKeys.MgCrit_Invalid_click_count);
            }
            result = count;
        }
        return result;
    }

    internal static int? LegacyLane(char value) => value switch
    {
        >= '\uE000' and <= '\uE0FF' => -(value - 0xE000 + 1),
        >= '\uE100' and <= '\uE1FF' => 36 + value - 0xE100,
        >= '\uE200' and <= '\uE8FF' => -(257 + value - 0xE200),
        >= '\uE900' and <= '\uF8FF' => 292 + value - 0xE900,
        _ => null
    };

    internal static DiagnosticException Invalid(string key) => new(Msg.Key(key));
}
