using PenguinTools.Chart.Models;
using PenguinTools.Core.Diagnostic;
using U = PenguinTools.Chart.Models.umgr;

namespace PenguinTools.Chart;

/// <summary>Output capabilities, independent of automatic input interpretation.</summary>
public enum EditorTarget
{
    // Preserve the original v4/v9 writer and its documented approximations.
    Auto,
    Legacy,
    Standard,
    Extended
}

internal static class EditorTargetRules
{
    internal static int Version(EditorTarget target, bool ugc) =>
        target == EditorTarget.Legacy ? (ugc ? 8 : 2) : (ugc ? 9 : 4);

    internal static void Prepare(U.Chart chart, EditorTarget target, bool ugc, DiagnosticCollector diagnostics)
    {
        if (!Enum.IsDefined(target))
        {
            throw new DiagnosticException(Msg.Key(MsgKeys.Error_Editor_target_invalid));
        }
        if (target == EditorTarget.Extended)
        {
            return;
        }

        void Require(bool condition, string messageKey, int tick = 0)
        {
            if (!condition)
            {
                throw new TimedDiagnosticException(Msg.Create(messageKey,
                    target == EditorTarget.Legacy ? "Margrete 1.8" : "Margrete 1.9"), tick);
            }
        }

        // Auto uses the established official projection. Never opt into a fork
        // or write its note encodings just because the input used them.
        if (target == EditorTarget.Auto && chart.Extras.SourceEditorTarget != EditorTarget.Extended &&
            !chart.Extras.SegmentSlideLines && !chart.Notes.Children.OfType<U.AirCrash>().Any(n => n.HasExplicitJudgements))
        {
            return;
        }
        foreach (var beat in chart.Events.Children.OfType<U.BeatEvent>())
        {
            Require(beat.Numerator > 0, MsgKeys.MgCrit_Editor_target_meter, beat.Tick.Original);
        }
        foreach (var slide in chart.Notes.Children.OfType<U.Slide>())
        {
            Require(!chart.Extras.SegmentSlideLines || !SlideSegmentMetadata.IsMixed(SlideSegmentMetadata.Bits(slide)),
                MsgKeys.MgCrit_Editor_target_slide_lines, slide.Tick.Original);
        }
        if (!ugc)
        {
            Require(!chart.Extras.ClickEnabled || chart.Extras.Count(chart.Meta.BgmInitialNumerator) == chart.Meta.BgmInitialNumerator,
                MsgKeys.MgCrit_Editor_target_click);
        }
        var hasCurves = chart.Notes.Children.SelectMany(n => n.Children).Any(CurveExpansion.IsControl);
        if (hasCurves)
        {
            var before = chart.Notes.Children.Sum(n => n.Children.Count(CurveExpansion.IsControl));
            CurveExpansion.Expand(chart, preserveLegacy: target == EditorTarget.Legacy && !ugc);
            if (before != chart.Notes.Children.Sum(n => n.Children.Count(CurveExpansion.IsControl)))
            {
                diagnostics.Report(new Diagnostic(Severity.Warning, Msg.Key(MsgKeys.Warn_Editor_curves_sampled)));
            }
        }
        if (ugc)
        {
            foreach (var path in chart.Notes.Children.Where(n => n is U.Slide or U.AirSlide))
            {
                var previousTick = path.Tick.Original;
                foreach (var point in path.Children)
                {
                    // Original UGC readers discard coincident path nodes even
                    // when their lane, width or AIR height differs.
                    Require(point.Tick.Original > previousTick,
                        MsgKeys.MgCrit_Editor_target_coincident, point.Tick.Original);
                    previousTick = point.Tick.Original;
                }
            }
        }
        foreach (var note in chart.Notes.Children.SelectMany(n => new[] { n }.Concat(n.Children)))
        {
            Require(note.Tick.Original >= 0, MsgKeys.MgCrit_Editor_target_negative_tick, note.Tick.Original);
            var pathPoint = ugc && target != EditorTarget.Legacy && NoteWidthRules.IsClippedControl(note);
            Require(note.Lane >= -16 && note.Width >= (pathPoint ? 0 : 1) && note.Width <= 16 &&
                note.Lane + (long)note.Width <= 32,
                MsgKeys.MgCrit_Editor_target_geometry, note.Tick.Original);
            Require((note is not U.Air air || air.Color == Color.DEF || air.Color == AirInversion.InvertedColor(air.Direction))
                && note is not U.AirHold { Color: not (Color.DEF or Color.PNK) }
                and not U.AirSlide { Color: not (Color.DEF or Color.PNK) },
                MsgKeys.MgCrit_Editor_target_air_color, note.Tick.Original);
            Require(!ugc || note is not U.AirHold { Direction: not AirDirection.IR }
                and not U.AirSlide { Direction: not AirDirection.IR },
                MsgKeys.MgCrit_Editor_target_air_direction, note.Tick.Original);
            Require(!ugc || note is not U.AirHoldJoint { Joint: Joint.C, NextSibling: not null },
                MsgKeys.MgCrit_Editor_target_air_control, note.Tick.Original);
            Require(!ugc || note is not U.SlideJoint { Joint: Joint.C, NextSibling: null },
                MsgKeys.MgCrit_Editor_target_slide_end, note.Tick.Original);
            if (target == EditorTarget.Legacy)
            {
                Require(note.Lane >= 0 && note.Width > 0 && note.Lane + (long)note.Width <= 16,
                    MsgKeys.MgCrit_Editor_target_lane, note.Tick.Original);
                Require(note is not U.Slide { NoLine: true } and not U.SlideJoint { NoLine: true },
                    MsgKeys.MgCrit_Editor_target_no_line, note.Tick.Original);
                // Margrete 1.8 neither displays nor exports AIR-CRUSH rotation axes.
                Require(note is not U.AirCrash { Attr: AirLadderAttr.AxisY or AirLadderAttr.AxisZ },
                    MsgKeys.MgCrit_Editor_target_rotation, note.Tick.Original);
            }

            Require(note is not U.AirCrash { HasExplicitJudgements: true },
                MsgKeys.MgCrit_Editor_target_crush_points, note.Tick.Original);
        }
        if (target != EditorTarget.Legacy &&
            chart.Notes.Children.FirstOrDefault(MargreteInput.IsFullyOutsidePlayableLanes) is { } outside)
        {
            Require(false, MsgKeys.MgCrit_Editor_target_offscreen, outside.Tick.Original);
        }
        if (target == EditorTarget.Legacy)
        {
            chart.Meta.ExtendedField = false;
        }
    }
}
