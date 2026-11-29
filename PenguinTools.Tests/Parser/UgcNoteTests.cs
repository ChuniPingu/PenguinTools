using PenguinTools.Chart.Converter.c2s;
using PenguinTools.Chart.Converter.ugc;
using PenguinTools.Chart.Diagnostics;
using PenguinTools.Chart.Models;
using PenguinTools.Chart.Models.umgr;
using PenguinTools.Chart.Parser.c2s;
using PenguinTools.Chart.Parser.ugc;
using PenguinTools.Chart.Writer.c2s;
using PenguinTools.Core;
using PenguinTools.Core.Diagnostic;
using PenguinTools.Core.Metadata;
using Xunit;

namespace PenguinTools.Tests.Parser;

public class UgcNoteTests
{
    private const string Header =
        "@VER\t8\n@TICKS\t480\n@BPM\t0'0\t120.0\n@BEAT\t0\t4\t4\n";

    private static async Task<Chart.Models.umgr.Chart> Parse(string body)
    {
        var ct = TestContext.Current.CancellationToken;
        var tmp = TestTempPaths.Create(".ugc");
        await File.WriteAllTextAsync(tmp, Header + body, ct);
        try
        {
            var r =
                await new UgcParser(new UgcParseRequest(tmp, TestAssets.Load()), TestMediaTool.Instance).ParseAsync(ct);
            Assert.True(r.Succeeded, r.ToString());
            return r.Value!;
        }
        finally
        {
            File.Delete(tmp);
        }
    }

    private static async Task<Chart.Models.umgr.Chart> RoundTripThroughC2s(
        Chart.Models.umgr.Chart chart)
    {
        var convert = new C2SChartConverter(new C2SConvertRequest(chart)).Convert();
        Assert.True(convert.Succeeded, convert.ToString());

        var path = Path.Combine(
            Path.GetTempPath(),
            $"penguin-tools-fifo-{Guid.NewGuid():N}.c2s");

        try
        {
            var written = await new C2SChartWriter(new C2SWriteRequest(path, convert.Value!))
                .WriteAsync(TestContext.Current.CancellationToken);
            Assert.True(written.Succeeded, written.ToString());

            var parsed = await new C2SParser(new C2SParseRequest(path))
                .ParseAsync(TestContext.Current.CancellationToken);
            Assert.True(parsed.Succeeded, parsed.ToString());

            var toUmgr = new UgcChartConverter(new UgcConvertRequest(parsed.Value!)).Convert();
            Assert.True(toUmgr.Succeeded, toUmgr.ToString());
            return toUmgr.Value!;
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public async Task Tap_Simple()
    {
        var chart = await Parse("#0'480:t64\n");
        var tap = Assert.Single(chart.Notes.Children.OfType<Tap>());
        Assert.Equal(480, tap.Tick.Original);
        Assert.Equal(6, tap.Lane);
        Assert.Equal(4, tap.Width);
    }

    [Fact]
    public async Task ExTap_WithEffect()
    {
        var chart = await Parse("#0'480:x64U\n");
        var ex = Assert.Single(chart.Notes.Children.OfType<ExTap>());
        Assert.Equal(ExEffect.UP, ex.Effect);
    }

    [Fact]
    public async Task Flick_And_Damage()
    {
        var chart = await Parse("#0'480:f24\n#0'960:d24\n");
        Assert.Single(chart.Notes.Children.OfType<Flick>());
        Assert.Single(chart.Notes.Children.OfType<Damage>());
    }

    [Fact]
    public async Task Click_IsSkipped()
    {
        var chart = await Parse("#0'480:c\n");
        Assert.Empty(chart.Notes.Children);
    }

    [Fact]
    public async Task Hold_ParentAndEnd()
    {
        var chart = await Parse("#0'0:h64\n#480:s\n");
        var hold = Assert.Single(chart.Notes.Children.OfType<Hold>());
        Assert.Equal(0, hold.Tick.Original);
        var end = Assert.Single(hold.Children.OfType<HoldJoint>());
        Assert.Equal(480, end.Tick.Original);
    }

    [Fact]
    public async Task Slide_WithControlAndEnd()
    {
        var chart = await Parse("#0'0:s14\n#240:c24\n#480:s34\n");
        var slide = Assert.Single(chart.Notes.Children.OfType<Slide>());
        Assert.Equal(2, slide.Children.Count);
        var c = Assert.IsType<SlideJoint>(slide.Children[0]);
        var e = Assert.IsType<SlideJoint>(slide.Children[1]);
        Assert.Equal(Joint.C, c.Joint);
        Assert.Equal(Joint.D, e.Joint);
    }

    [Fact]
    public async Task SlideStartAtOtherSlideEndAfterRounding_PreservesIndependentPaths()
    {
        var chart = await Parse("""
            #0'0:s0G
            #480:s0G
            #0'482:s0G
            #5>s72
            """);

        var result = new C2SChartConverter(
            new C2SConvertRequest(chart)).Convert();

        Assert.True(result.Succeeded, result.ToString());

        Assert.DoesNotContain(
            result.Diagnostics.Diagnostics,
            diagnostic => diagnostic.Message.Key ==
                          "diag.mg.ambiguous_c2s_slide_path");
        var roundTripped = await RoundTripThroughC2s(chart);
        Assert.Equal(2, roundTripped.Notes.Children.OfType<Slide>().Count());
    }

    [Fact]
    public async Task CompatibleContinuationBeforeCollidingRoot_DoesNotWarnAboutC2sPath()
    {
        var chart = await Parse("""
            #0'0:s0G
            #480:c0G
            #960:s72
            #0'480:s0G
            #5>s72
            """);

        var result = new C2SChartConverter(
            new C2SConvertRequest(chart)).Convert();

        Assert.True(result.Succeeded, result.ToString());
        Assert.DoesNotContain(
            result.Diagnostics.Diagnostics,
            diagnostic => diagnostic.Message.Key ==
                          "diag.mg.ambiguous_c2s_slide_path");

        var roundTripped = await RoundTripThroughC2s(chart);
        var slides = roundTripped.Notes.Children.OfType<Slide>().ToArray();
        Assert.Equal(2, slides.Length);
        Assert.Contains(slides, s => s.Children.Count == 2);
        Assert.Contains(slides, s => s.Children.Count == 1);
    }

    [Fact]
    public async Task SlideFifoScheduler_PreservesDeclaredRootBeforeTouchingContinuation()
    {
        // Short root is declared before the long path whose continuation shares
        // the same Original tick. Without FIFO, C2S joins them into one path.
        var chart = await Parse("""
            #0'960:s0G
            #1920:s72
            #0'0:s0G
            #960:c0G
            #1920:s72
            """);

        var result = new C2SChartConverter(
            new C2SConvertRequest(chart)).Convert();

        Assert.True(result.Succeeded, result.ToString());
        Assert.DoesNotContain(
            result.Diagnostics.Diagnostics,
            diagnostic => diagnostic.Message.Key ==
                          "diag.mg.ambiguous_c2s_slide_path");

        var atJunction = result.Value!.Notes
            .OfType<Chart.Models.c2s.Slide>()
            .Where(s => s.Tick.Round == 960 && s.Lane == 0 && s.Width == 16)
            .ToArray();
        Assert.Equal(2, atJunction.Length);
        // The declared short root can precede the earlier path's first segment;
        // it therefore remains independent without sorting by start time.
        Assert.Equal([2880, 1920], atJunction.Select(s => s.EndTick.Original));
        Assert.Equal(7, atJunction[0].EndLane);
        Assert.Equal(2, atJunction[0].EndWidth);

        var roundTripped = await RoundTripThroughC2s(chart);
        var slides = roundTripped.Notes.Children.OfType<Slide>().ToArray();
        Assert.Equal(2, slides.Length);
        Assert.Contains(slides, s => s.Children.Count == 2);
        Assert.Contains(slides, s => s.Children.Count == 1);
    }

    [Fact]
    public async Task SlideFifoScheduler_KeepsPathsWhenALaterSlideArrivesFirstAtAJunction()
    {
        var chart = await Parse("""
            #0'0:s08
            #480:c26
            #960:s04
            #0'0:s04
            #480:c26
            #960:s48
            """);

        var result = new C2SChartConverter(
            new C2SConvertRequest(chart)).Convert();

        Assert.True(result.Succeeded, result.ToString());
        Assert.DoesNotContain(
            result.Diagnostics.Diagnostics,
            diagnostic => diagnostic.Message.Key ==
                          "diag.mg.ambiguous_c2s_slide_path");

        var roundTripped = await RoundTripThroughC2s(chart);
        var slides = roundTripped.Notes.Children.OfType<Slide>().ToArray();
        Assert.Equal(2, slides.Length);

        var wideStart = Assert.Single(slides, s => s.Width == 8);
        var narrowStart = Assert.Single(slides, s => s.Width == 4);
        Assert.Equal(0, Assert.IsType<SlideJoint>(wideStart.Children[^1]).Lane);
        Assert.Equal(4, Assert.IsType<SlideJoint>(wideStart.Children[^1]).Width);
        Assert.Equal(4, Assert.IsType<SlideJoint>(narrowStart.Children[^1]).Lane);
        Assert.Equal(8, Assert.IsType<SlideJoint>(narrowStart.Children[^1]).Width);
    }

    [Fact]
    public void AirFifoScheduler_BindsToIntendedParentWhenLastSegmentsShareStartRound()
    {
        var chart = new Chart.Models.umgr.Chart();

        var decoy = new Slide { Tick = 0, Lane = 2, Width = 4 };
        var decoyEnd = new SlideJoint
        {
            Tick = 480,
            Lane = 4,
            Width = 4,
            Joint = Joint.D
        };
        decoy.AppendChild(decoyEnd);

        var intended = new Slide { Tick = 0, Lane = 0, Width = 4 };
        var intendedEnd = new SlideJoint
        {
            Tick = 480,
            Lane = 4,
            Width = 4,
            Joint = Joint.D
        };
        intended.AppendChild(intendedEnd);

        var air = new Air
        {
            Direction = AirDirection.IR,
            Color = Color.DEF
        };
        intendedEnd.MakePair(air);

        // Declare the decoy first so insertion order alone would bind Air to it.
        chart.Notes.AppendChild(decoy);
        chart.Notes.AppendChild(intended);
        chart.Notes.AppendChild(air);

        var result = new C2SChartConverter(new C2SConvertRequest(chart)).Convert();

        Assert.True(result.Succeeded, result.ToString());
        Assert.DoesNotContain(
            result.Diagnostics.Diagnostics,
            diagnostic => diagnostic.Message.Key ==
                          "diag.mg.overlapping_air_parent_slide");

        var c2sAir = Assert.Single(result.Value!.Notes.OfType<Chart.Models.c2s.Air>());
        var lastSegments = result.Value.Notes
            .OfType<Chart.Models.c2s.Slide>()
            .Where(s => s.EndTick.Original == 480 && s.EndLane == 4 && s.EndWidth == 4)
            .ToArray();
        Assert.Equal(2, lastSegments.Length);

        // Intended parent (starts at lane 0) must be first among same-start-Round ends.
        Assert.Equal(0, lastSegments[0].Lane);
        Assert.Equal(2, lastSegments[1].Lane);
        Assert.Equal("SLD", c2sAir.Parent!.Id);
    }

    [Fact]
    public void AirFifoScheduler_PrioritizesIntendedParentEvenWhenItStartsLater()
    {
        var chart = new Chart.Models.umgr.Chart();

        var earlier = new Slide { Tick = 0, Lane = 0, Width = 4 };
        var earlierEnd = new SlideJoint
        {
            Tick = 480,
            Lane = 4,
            Width = 4,
            Joint = Joint.D
        };
        earlier.AppendChild(earlierEnd);

        var later = new Slide { Tick = 240, Lane = 2, Width = 4 };
        var laterEnd = new SlideJoint
        {
            Tick = 480,
            Lane = 4,
            Width = 4,
            Joint = Joint.D
        };
        later.AppendChild(laterEnd);

        var air = new Air
        {
            Direction = AirDirection.IR,
            Color = Color.DEF
        };
        laterEnd.MakePair(air);

        chart.Notes.AppendChild(earlier);
        chart.Notes.AppendChild(later);
        chart.Notes.AppendChild(air);

        var result = new C2SChartConverter(new C2SConvertRequest(chart)).Convert();

        Assert.True(result.Succeeded, result.ToString());
        Assert.DoesNotContain(
            result.Diagnostics.Diagnostics,
            diagnostic => diagnostic.Message.Key == "diag.mg.overlapping_air_parent_slide");
        Assert.Equal(240, result.Value!.Notes.OfType<Chart.Models.c2s.Slide>().First().Tick.Original);
    }

    [Fact]
    public async Task Air_PairsWithPrecedingTap()
    {
        var chart = await Parse("#0'480:t64\n#0'480:a64ULI\n");
        var tap = Assert.Single(chart.Notes.Children.OfType<Tap>());
        var air = Assert.Single(chart.Notes.Children.OfType<Air>());
        Assert.Same(tap, air.PairNote);
        Assert.Equal(AirDirection.UL, air.Direction);
        Assert.Equal(Color.PNK, air.Color);
    }

    [Theory]
    [InlineData("#0'480:t64\n#0'0:h64\n#480:s\n", true)]
    [InlineData("#0'0:h64\n#480:s\n#0'480:t64\n", false)]
    public async Task Air_PairsWithLastMatchingRootOrChildAfterClick(string ground, bool pairsWithHoldTail)
    {
        var chart = await Parse(ground + "#0'480:c\n#0'480:a64ULI\n");
        var tap = Assert.Single(chart.Notes.Children.OfType<Tap>());
        var hold = Assert.Single(chart.Notes.Children.OfType<Hold>());
        var tail = Assert.Single(hold.Children.OfType<HoldJoint>());
        var air = Assert.Single(chart.Notes.Children.OfType<Air>());
        PositiveNote expected = pairsWithHoldTail ? tail : tap;
        Assert.Same(expected, air.PairNote);
    }

    [Theory]
    [InlineData("UC", "AIR", Color.PNK)]
    [InlineData("UL", "AUL", Color.PNK)]
    [InlineData("UR", "AUR", Color.PNK)]
    [InlineData("DC", "ADW", Color.GRN)]
    [InlineData("DL", "ADL", Color.GRN)]
    [InlineData("DR", "ADR", Color.GRN)]
    public async Task Air_DirectionAndInvertedColorSurviveC2sConversion(string ugcDirection, string c2sId, Color color)
    {
        var chart = await Parse($"#0'480:t64\n#0'480:a64{ugcDirection}I\n");

        var convert = new C2SChartConverter(new C2SConvertRequest(chart)).Convert();

        Assert.True(convert.Succeeded, convert.ToString());
        var air = Assert.Single(convert.Value!.Notes.OfType<Chart.Models.c2s.Air>());
        Assert.Equal(c2sId, air.Id);
        Assert.Equal(color, air.Color);
    }

    [Theory]
    [InlineData("H64N\n#480:s", 'I', Color.PNK)]
    [InlineData("S6428N\n#480:s6428", 'I', Color.PNK)]
    [InlineData("H64I\n#480:s", 'N', Color.DEF)]
    [InlineData("S6428I\n#480:s6428", 'N', Color.DEF)]
    public async Task LongAir_InheritsDownArrowInversion(string action, char flag, Color color)
    {
        var chart = await Parse($"#0'0:t64\n#0'0:a64DC{flag}\n#0'0:{action}\n");
        Assert.Empty(chart.Notes.Children.OfType<Air>());
        if (action.StartsWith('H'))
        {
            var hold = Assert.Single(chart.Notes.Children.OfType<AirHold>());
            Assert.Equal(AirDirection.DW, hold.Direction);
            Assert.Equal(color, hold.Color);
        }
        else
        {
            var slide = Assert.Single(chart.Notes.Children.OfType<AirSlide>());
            Assert.Equal(AirDirection.DW, slide.Direction);
            Assert.Equal(color, slide.Color);
        }
    }

    [Fact]
    public async Task AirHold_ParentAndChild()
    {
        var chart = await Parse("#0'0:t14\n#0'0:H14I\n#480:c\n");
        var hold = Assert.Single(chart.Notes.Children.OfType<AirHold>());
        Assert.Equal(Color.PNK, hold.Color);
        var child = Assert.Single(hold.Children.OfType<AirHoldJoint>());
        Assert.Equal(Joint.C, child.Joint);
    }

    [Theory]
    [InlineData(false, "84")]
    [InlineData(false, "02")]
    [InlineData(true, "84")]
    [InlineData(true, "02")]
    public async Task AirLong_PreservesUnrelatedAirAtSameTick(
        bool slide, string position)
    {
        var ground = $"#0'0:t04\n#0'0:t{position}\n";
        var air = "#0'0:a04ULI\n";
        var action = slide
            ? $"#0'0:S{position}28N\n#480:s{position}28\n"
            : $"#0'0:H{position}N\n#480:s\n";
        string[]? expectedRecords = null;
        foreach (var body in new[] { ground + air + action, ground + action + air })
        {
            var chart = await Parse(body);
            var standalone = Assert.Single(chart.Notes.Children.OfType<Air>());
            Assert.Equal(0, standalone.Lane);
            Assert.Equal(4, standalone.Width);
            Assert.Equal(AirDirection.UL, standalone.Direction);
            Assert.Equal(Color.PNK, standalone.Color);
            var converted = new C2SChartConverter(new C2SConvertRequest(chart)).Convert();
            Assert.True(converted.Succeeded, converted.ToString());
            Assert.Single(converted.Value!.Notes.OfType<Chart.Models.c2s.Air>());
            var output = TestTempPaths.Create(".c2s");
            try
            {
                Assert.True((await new C2SChartWriter(new C2SWriteRequest(output, converted.Value))
                    .WriteAsync(TestContext.Current.CancellationToken)).Succeeded);
                var lines = await File.ReadAllLinesAsync(output, TestContext.Current.CancellationToken);
                Assert.Contains("T_JUDGE_ALL\t5", lines);
                Assert.Contains("T_JUDGE_AIR\t3", lines);
                var records = lines.Where(line => line.StartsWith("TAP\t", StringComparison.Ordinal) ||
                    line.StartsWith("AUL\t", StringComparison.Ordinal) ||
                    line.StartsWith("AHD\t", StringComparison.Ordinal) ||
                    line.StartsWith("ASD\t", StringComparison.Ordinal)).Order().ToArray();
                if (expectedRecords is not null)
                {
                    Assert.Equal(expectedRecords, records);
                }
                expectedRecords = records;
            }
            finally { File.Delete(output); }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AirLong_StillConsumesItsMatchingAirPrefix(bool slide)
    {
        var action = slide ? "#0'0:S0428N\n#480:s0428\n" : "#0'0:H04N\n#480:s\n";
        var chart = await Parse("#0'0:t04\n#0'0:a04ULI\n" + action);
        Assert.Empty(chart.Notes.Children.OfType<Air>());
        if (slide)
        {
            var note = Assert.Single(chart.Notes.Children.OfType<AirSlide>());
            Assert.Equal(AirDirection.UL, note.Direction);
            Assert.Equal(Color.PNK, note.Color);
        }
        else
        {
            var note = Assert.Single(chart.Notes.Children.OfType<AirHold>());
            Assert.Equal(AirDirection.UL, note.Direction);
            Assert.Equal(Color.PNK, note.Color);
        }
        var converted = new C2SChartConverter(new C2SConvertRequest(chart)).Convert();
        Assert.True(converted.Succeeded, converted.ToString());
        Assert.Empty(converted.Value!.Notes.OfType<Chart.Models.c2s.Air>());
    }

    [Fact]
    public async Task AirCrush_WithIntervalAndColor()
    {
        var chart = await Parse("@FLAG\tHIPRECISION\tTRUE\n#0'0:C140A1,$\n#480:c24ZZ\n");
        var crash = Assert.Single(chart.Notes.Children.OfType<AirCrash>());
        Assert.Equal(Color.RED, crash.Color);
        Assert.Equal(10m, crash.Height);
        Assert.Equal(0x7FFFFFFF, crash.Density.Original);
        var end = Assert.Single(crash.Children.OfType<AirCrashJoint>());
        Assert.Equal(1295m, end.Height);
    }

    [Fact]
    public async Task AirSlide_UsesTwoDigitHeightAndSpecChildSyntax()
    {
        var chart = await Parse("@FLAG\tHIPRECISION\tTRUE\n#0'0:t14\n#0'0:S140AI\n#480:s24ZZ\n");
        var airSlide = Assert.Single(chart.Notes.Children.OfType<AirSlide>());
        Assert.Equal(10m, airSlide.Height);
        Assert.Equal(Color.PNK, airSlide.Color);

        var child = Assert.Single(airSlide.Children.OfType<AirSlideJoint>());
        Assert.Equal(1295m, child.Height);
        Assert.Equal(Joint.D, child.Joint);
    }

    [Fact]
    public async Task AirSlide_DoesNotEmitSiblingAirOnC2sConversion()
    {
        var chart = await Parse("#0'0:t14\n#0'0:S140AN\n#480:s24ZZ\n");

        var airSlide = Assert.Single(chart.Notes.Children.OfType<AirSlide>());
        airSlide.Direction = AirDirection.UL;
        airSlide.Color = Color.RED;

        var convert = new C2SChartConverter(new C2SConvertRequest(chart)).Convert();

        Assert.True(convert.Succeeded, convert.ToString());
        Assert.Empty(convert.Value!.Notes.OfType<Chart.Models.c2s.Air>());
        var convertedAirSlide = Assert.Single(
            convert.Value.Notes.OfType<Chart.Models.c2s.AirSlide>());
        Assert.IsType<Chart.Models.c2s.Tap>(convertedAirSlide.Parent);
        Assert.Equal(Color.RED, convertedAirSlide.Color);
    }

    [Fact]
    public async Task ExTapAirOnHoldStart_KeepsChrAndPaintsHoldEx()
    {
        var chart = await Parse("#0'0:h64\n#480:s\n#0'0:x64U\n#0'0:a64UCN\n");

        var exTap = Assert.Single(chart.Notes.Children.OfType<ExTap>());
        var hold = Assert.Single(chart.Notes.Children.OfType<Hold>());
        var air = Assert.Single(chart.Notes.Children.OfType<Air>());

        Assert.Equal(ExTapRole.SharedLongCarrier, exTap.Role);
        Assert.Same(exTap, air.PairNote);
        Assert.Equal(ExEffect.UP, hold.Effect);

        var convert = new C2SChartConverter(new C2SConvertRequest(chart)).Convert();

        Assert.True(convert.Succeeded, convert.ToString());
        var c2sExTap = Assert.Single(convert.Value!.Notes.OfType<Chart.Models.c2s.ExTap>());
        var c2sHold = Assert.Single(convert.Value.Notes.OfType<Chart.Models.c2s.Hold>());
        var c2sAir = Assert.Single(convert.Value.Notes.OfType<Chart.Models.c2s.Air>());

        Assert.Equal("CHR", c2sExTap.Id);
        Assert.Equal("HXD", c2sHold.Id);
        Assert.Same(c2sExTap, c2sAir.Parent);
    }

    [Fact]
    public async Task ExTapAirOnSlideStart_KeepsChrAndPaintsSlideEx()
    {
        var chart = await Parse("#0'0:s14\n#480:s34\n#0'0:x14U\n#0'0:a14UCN\n");

        var exTap = Assert.Single(chart.Notes.Children.OfType<ExTap>());
        var slide = Assert.Single(chart.Notes.Children.OfType<Slide>());
        var air = Assert.Single(chart.Notes.Children.OfType<Air>());

        Assert.Equal(ExTapRole.SharedLongCarrier, exTap.Role);
        Assert.Same(exTap, air.PairNote);
        Assert.Equal(ExEffect.UP, slide.Effect);

        var convert = new C2SChartConverter(new C2SConvertRequest(chart)).Convert();

        Assert.True(convert.Succeeded, convert.ToString());
        var c2sExTap = Assert.Single(convert.Value!.Notes.OfType<Chart.Models.c2s.ExTap>());
        var c2sSlide = Assert.Single(convert.Value.Notes.OfType<Chart.Models.c2s.Slide>());
        var c2sAir = Assert.Single(convert.Value.Notes.OfType<Chart.Models.c2s.Air>());

        Assert.Equal("CHR", c2sExTap.Id);
        Assert.Equal("SXD", c2sSlide.Id);
        Assert.Same(c2sExTap, c2sAir.Parent);
    }

    [Fact]
    public async Task ExTapOnHoldStartWithoutAir_IsConsumedIntoHold()
    {
        var chart = await Parse("#0'0:h64\n#480:s\n#0'0:x64U\n");

        var exTap = Assert.Single(chart.Notes.Children.OfType<ExTap>());
        var hold = Assert.Single(chart.Notes.Children.OfType<Hold>());

        Assert.Equal(ExTapRole.SharedLongCarrier, exTap.Role);
        Assert.Null(exTap.PairNote);
        Assert.Equal(ExEffect.UP, hold.Effect);

        var convert = new C2SChartConverter(new C2SConvertRequest(chart)).Convert();

        Assert.True(convert.Succeeded, convert.ToString());
        Assert.Empty(convert.Value!.Notes.OfType<Chart.Models.c2s.ExTap>());
        var c2sHold = Assert.Single(convert.Value.Notes.OfType<Chart.Models.c2s.Hold>());
        Assert.Equal("HXD", c2sHold.Id);
        Assert.Equal(hold.Lane, c2sHold.Lane);
        Assert.Equal(hold.Width, c2sHold.Width);
    }

    [Fact]
    public async Task ExTapLargerThanHoldStart_KeepsChrAndPaintsHoldEx()
    {
        var chart = await Parse("#0'0:h44\n#480:s\n#0'0:x08U\n");

        var exTap = Assert.Single(chart.Notes.Children.OfType<ExTap>());
        var hold = Assert.Single(chart.Notes.Children.OfType<Hold>());

        Assert.Equal(0, exTap.Lane);
        Assert.Equal(8, exTap.Width);
        Assert.Equal(4, hold.Lane);
        Assert.Equal(4, hold.Width);
        Assert.Equal(ExTapRole.SharedLongCarrier, exTap.Role);
        Assert.Null(exTap.PairNote);
        Assert.Equal(ExEffect.UP, hold.Effect);

        var convert = new C2SChartConverter(new C2SConvertRequest(chart)).Convert();

        Assert.True(convert.Succeeded, convert.ToString());
        var c2sExTap = Assert.Single(convert.Value!.Notes.OfType<Chart.Models.c2s.ExTap>());
        var c2sHold = Assert.Single(convert.Value.Notes.OfType<Chart.Models.c2s.Hold>());

        Assert.Equal("CHR", c2sExTap.Id);
        Assert.Equal(0, c2sExTap.Lane);
        Assert.Equal(8, c2sExTap.Width);
        Assert.Equal("HXD", c2sHold.Id);
        Assert.Equal(4, c2sHold.Lane);
        Assert.Equal(4, c2sHold.Width);
    }

    [Fact]
    public async Task ExTapLargerThanSlideStart_KeepsChrAndPaintsSlideEx()
    {
        var chart = await Parse("#0'0:s44\n#480:s44\n#0'0:x08U\n");

        var exTap = Assert.Single(chart.Notes.Children.OfType<ExTap>());
        var slide = Assert.Single(chart.Notes.Children.OfType<Slide>());

        Assert.Equal(ExTapRole.SharedLongCarrier, exTap.Role);
        Assert.Equal(ExEffect.UP, slide.Effect);

        var convert = new C2SChartConverter(new C2SConvertRequest(chart)).Convert();

        Assert.True(convert.Succeeded, convert.ToString());
        var c2sExTap = Assert.Single(convert.Value!.Notes.OfType<Chart.Models.c2s.ExTap>());
        var c2sSlide = Assert.Single(convert.Value.Notes.OfType<Chart.Models.c2s.Slide>());

        Assert.Equal("CHR", c2sExTap.Id);
        Assert.Equal(0, c2sExTap.Lane);
        Assert.Equal(8, c2sExTap.Width);
        Assert.Equal("SXD", c2sSlide.Id);
        Assert.Equal(4, c2sSlide.Lane);
        Assert.Equal(4, c2sSlide.Width);
    }

    [Fact]
    public async Task ExTapCoveringTwoHolds_ExactMatchIsConsumedAndPaintsBothEx()
    {
        var chart = await Parse("#0'0:h08\n#480:s\n#0'0:h44\n#480:s\n#0'0:x08U\n");

        var exTap = Assert.Single(chart.Notes.Children.OfType<ExTap>());
        var holds = chart.Notes.Children.OfType<Hold>().ToArray();

        Assert.Equal(2, holds.Length);
        Assert.Equal(ExTapRole.SharedLongCarrier, exTap.Role);
        Assert.All(holds, hold => Assert.Equal(ExEffect.UP, hold.Effect));

        var convert = new C2SChartConverter(new C2SConvertRequest(chart)).Convert();

        Assert.True(convert.Succeeded, convert.ToString());
        Assert.Empty(convert.Value!.Notes.OfType<Chart.Models.c2s.ExTap>());
        var c2sHolds = convert.Value.Notes.OfType<Chart.Models.c2s.Hold>().ToArray();
        Assert.Equal(2, c2sHolds.Length);
        Assert.All(c2sHolds, hold => Assert.Equal("HXD", hold.Id));
    }

    [Fact]
    public async Task DuplicateBareExTapOnHold_ConsumesOneAndKeepsExtraChr()
    {
        var chart = await Parse("#0'0:h64\n#480:s\n#0'0:x64U\n#0'0:x64U\n");

        var exTaps = chart.Notes.Children.OfType<ExTap>().ToArray();
        var hold = Assert.Single(chart.Notes.Children.OfType<Hold>());

        Assert.Equal(2, exTaps.Length);
        Assert.All(exTaps, ex => Assert.Equal(ExTapRole.SharedLongCarrier, ex.Role));
        Assert.Equal(ExEffect.UP, hold.Effect);

        var convert = new C2SChartConverter(new C2SConvertRequest(chart)).Convert();

        Assert.True(convert.Succeeded, convert.ToString());
        var c2sExTap = Assert.Single(convert.Value!.Notes.OfType<Chart.Models.c2s.ExTap>());
        var c2sHold = Assert.Single(convert.Value.Notes.OfType<Chart.Models.c2s.Hold>());

        Assert.Equal("CHR", c2sExTap.Id);
        Assert.Equal(hold.Lane, c2sExTap.Lane);
        Assert.Equal(hold.Width, c2sExTap.Width);
        Assert.Equal("HXD", c2sHold.Id);
    }

    [Fact]
    public async Task DuplicateBareExTapOnSlide_ConsumesOneAndKeepsExtraChr()
    {
        var chart = await Parse("#0'0:s44\n#480:s44\n#0'0:x44U\n#0'0:x44U\n");

        var exTaps = chart.Notes.Children.OfType<ExTap>().ToArray();
        var slide = Assert.Single(chart.Notes.Children.OfType<Slide>());

        Assert.Equal(2, exTaps.Length);
        Assert.All(exTaps, ex => Assert.Equal(ExTapRole.SharedLongCarrier, ex.Role));
        Assert.Equal(ExEffect.UP, slide.Effect);

        var convert = new C2SChartConverter(new C2SConvertRequest(chart)).Convert();

        Assert.True(convert.Succeeded, convert.ToString());
        var c2sExTap = Assert.Single(convert.Value!.Notes.OfType<Chart.Models.c2s.ExTap>());
        var c2sSlide = Assert.Single(convert.Value.Notes.OfType<Chart.Models.c2s.Slide>());

        Assert.Equal("CHR", c2sExTap.Id);
        Assert.Equal(slide.Lane, c2sExTap.Lane);
        Assert.Equal(slide.Width, c2sExTap.Width);
        Assert.Equal("SXD", c2sSlide.Id);
    }

    [Theory]
    [InlineData("h64", "s", 'U', 'D', ExEffect.UP, ExEffect.DW)]
    [InlineData("h64", "s", 'D', 'U', ExEffect.DW, ExEffect.UP)]
    [InlineData("s64", "s84", 'U', 'D', ExEffect.UP, ExEffect.DW)]
    [InlineData("s64", "s84", 'D', 'U', ExEffect.DW, ExEffect.UP)]
    public async Task ExLongMarker_UsesFirstExactEffectAndPreservesExtraChr(
        string head, string tail, char first, char second, ExEffect markerEffect, ExEffect independentEffect)
    {
        var chart = await Parse($"#0'0:x64{first}\n#0'0:x64{second}\n#0'0:{head}\n#480:{tail}\n");
        var converted = new C2SChartConverter(new C2SConvertRequest(chart)).Convert();

        Assert.True(converted.Succeeded, converted.ToString());
        Assert.Equal(markerEffect, Assert.Single(chart.Notes.Children.OfType<ExTapableNote>()).Effect);
        Assert.Equal(markerEffect, Assert.Single(converted.Value!.Notes.OfType<Chart.Models.c2s.ExTapableLongNote>()).Effect);
        Assert.Equal(independentEffect, Assert.Single(converted.Value.Notes.OfType<Chart.Models.c2s.ExTap>()).Effect);
    }

    [Theory]
    [InlineData("#0'0:x48D\n#0'0:x64U\n", false)]
    [InlineData("#0'0:x64U\n#0'0:x48D\n", false)]
    [InlineData("#0'0:x64D\n#0'0:a64UCN\n#0'0:x64U\n", true)]
    [InlineData("#0'0:x64U\n#0'0:x64D\n#0'0:a64UCN\n", true)]
    public async Task ExLongMarker_UsesBareExactEffectWithWiderOrAirParentedExTap(string taps, bool hasAir)
    {
        var chart = await Parse(taps + "#0'0:h64\n#480:s\n");
        var converted = new C2SChartConverter(new C2SConvertRequest(chart)).Convert();

        Assert.True(converted.Succeeded, converted.ToString());
        Assert.Equal(ExEffect.UP, Assert.Single(converted.Value!.Notes.OfType<Chart.Models.c2s.Hold>()).Effect);
        var independent = Assert.Single(converted.Value.Notes.OfType<Chart.Models.c2s.ExTap>());
        Assert.Equal(ExEffect.DW, independent.Effect);
        var airs = converted.Value.Notes.OfType<Chart.Models.c2s.Air>();
        if (hasAir)
        {
            Assert.Same(independent, Assert.Single(airs).Parent);
        }
        else
        {
            Assert.Empty(airs);
        }
    }
}
