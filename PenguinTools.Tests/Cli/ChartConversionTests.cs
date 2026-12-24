using System.Buffers.Binary;
using PenguinTools.Application;
using PenguinTools.Chart;
using PenguinTools.Chart.Parser.c2s;
using PenguinTools.CLI;
using Xunit;
using C = PenguinTools.Chart.Models.c2s;

namespace PenguinTools.Tests.Cli;

public sealed class ChartConversionTests
{
    [Theory]
    [InlineData(8, null, 4)]
    [InlineData(9, null, 4)]
    [InlineData(8, "extended", 4)]
    [InlineData(9, "legacy", 2)]
    public async Task DefaultTarget_UsesOfficialOutputUnlessExplicitlyOverridden(int version, string? target, int expected)
    {
        var input = TestTempPaths.Create(".ugc");
        var output = TestTempPaths.Create(".mgxc");
        var ct = TestContext.Current.CancellationToken;
        try
        {
            Assert.Equal(EditorTarget.Auto, new ChartConvertRequest(input, output).EditorTarget);
            await File.WriteAllTextAsync(input, $"@VER\t{version}\n@TICKS\t480\n@FLAG\tSOFFSET\tFALSE\n" +
                "@BPM\t0'0\t120\n@BEAT\t0\t4\t4\n" + (version == 8 ? "#0'0:t04\n" : "#0'0:tG4\n"), ct);
            await ConvertAsync(input, output, ct, target is null ? [] : ["--editor-target", target]);
            var bytes = await File.ReadAllBytesAsync(output, ct);
            Assert.Equal(expected, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(8)));
            Assert.Equal(target == "extended", bytes.AsSpan().IndexOf("xh32"u8) >= 0);
        }
        finally { File.Delete(input); File.Delete(output); }
    }

    [Theory]
    [InlineData(".ugc")]
    [InlineData(".mgxc")]
    public async Task C2sOutput_IgnoresEditorTarget(string extension)
    {
        var input = TestTempPaths.Create(extension);
        var output = TestTempPaths.Create(".c2s");
        var ct = TestContext.Current.CancellationToken;
        try
        {
            await File.WriteAllTextAsync(output,
                "RESOLUTION\t384\nBPM\t0\t0\t120\nMET\t0\t0\t4\t4\nTAP\t1\t0\t0\t4\n", ct);
            await ConvertAsync(output, input, ct, "--editor-target", "extended");
            File.Delete(output);
            await ConvertAsync(input, output, ct);
            var expected = await File.ReadAllBytesAsync(output, ct);
            Assert.NotEmpty(expected);
            foreach (var target in new[] { "auto", "legacy", "standard", "extended" })
            {
                File.Delete(output);
                await ConvertAsync(input, output, ct, "--editor-target", target);
                Assert.Equal(expected, await File.ReadAllBytesAsync(output, ct));
            }
        }
        finally { File.Delete(input); File.Delete(output); }
    }

    [Theory]
    [InlineData(".ugc", 3, 8)]
    [InlineData(".ugc", 7, 4)]
    [InlineData(".mgxc", 3, 8)]
    [InlineData(".mgxc", 7, 4)]
    public async Task DefaultConversion_PreservesNonFourQuarterTimingAcrossEditorRoundTrip(
        string extension, int numerator, int denominator)
    {
        var input = TestTempPaths.Create(".c2s");
        var editor = TestTempPaths.Create(extension);
        var output = TestTempPaths.Create(".c2s");
        var ct = TestContext.Current.CancellationToken;
        try
        {
            await File.WriteAllTextAsync(input,
                $"VERSION\t1.15.00\t1.15.00\nRESOLUTION\t384\nMET_DEF\t{denominator}\t{numerator}\n" +
                $"BPM\t0\t0\t120\nMET\t0\t0\t{denominator}\t{numerator}\n" +
                "BPM\t2\t0\t180\nTAP\t2\t0\t0\t4\n", ct);

            await ConvertAsync(input, editor, ct);
            await ConvertAsync(editor, output, ct);

            var parsed = await new C2SParser(new C2SParseRequest(output)).ParseAsync(ct);
            Assert.True(parsed.Succeeded, parsed.ToString());
            var chart = parsed.Value!;
            Assert.Equal(3840, Assert.Single(chart.Notes.OfType<C.Tap>()).Tick.Original);
            Assert.Equal(3840, Assert.Single(chart.Events.OfType<C.Bpm>(), b => b.Value == 180).Tick.Original);
            var meter = Assert.Single(chart.Events.OfType<C.Met>());
            Assert.Equal((0, numerator, denominator), (meter.Tick.Original, meter.Numerator, meter.Denominator));
        }
        finally
        {
            File.Delete(input);
            File.Delete(editor);
            File.Delete(output);
        }
    }

    [Fact]
    public async Task UnmarkedInput_UsesMusicalTiming()
    {
        var input = TestTempPaths.Create(".ugc");
        var output = TestTempPaths.Create(".c2s");
        var ct = TestContext.Current.CancellationToken;
        try
        {
            await File.WriteAllTextAsync(input,
                "@VER\t8\n@TICKS\t480\n@BPM\t0'0\t120\n@BEAT\t0\t3\t8\n" +
                "@FLAG\tSOFFSET\tTRUE\n#2'0:t04\n", ct);

            await ConvertAsync(input, output, ct);

            var parsed = await new C2SParser(new C2SParseRequest(output)).ParseAsync(ct);
            Assert.True(parsed.Succeeded, parsed.ToString());
            Assert.Equal(2160, Assert.Single(parsed.Value!.Notes.OfType<C.Tap>()).Tick.Original);
        }
        finally
        {
            File.Delete(input);
            File.Delete(output);
        }
    }

    [Theory]
    [InlineData("mgxc", null, 4)]
    [InlineData("mgxc", "extended", 4)]
    [InlineData("mgxc", "legacy", 2)]
    [InlineData("ugc", null, 9)]
    [InlineData("ugc", "standard", 9)]
    [InlineData("ugc", "legacy", 8)]
    [InlineData("ugc", "extended", 9)]
    public async Task MusicExtract_AppliesTargetToEveryDifficulty(string format, string? target, int expected)
    {
        var root = Directory.CreateTempSubdirectory("PenguinToolsMusic-");
        var ct = TestContext.Current.CancellationToken;
        try
        {
            var xml = Path.Combine(root.FullName, "Music.xml");
            var output = Path.Combine(root.FullName, "out");
            await File.WriteAllTextAsync(xml, """
                <MusicData>
                  <name><id>1234</id><str>Example</str></name>
                  <fumens>
                    <MusicFumenData><enable>true</enable><type><id>2</id></type><file><path>sample.c2s</path></file></MusicFumenData>
                    <MusicFumenData><enable>true</enable><type><id>3</id></type><file><path>sample.c2s</path></file></MusicFumenData>
                  </fumens>
                </MusicData>
                """, ct);
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "sample.c2s"),
                "RESOLUTION\t384\nBPM\t0\t0\t120\nMET\t0\t0\t4\t4\nTAP\t1\t0\t0\t4\n", ct);
            string[] options = target is null ? [] : ["--editor-target", target];
            var parsed = RootCommands.BuildRootCommand().Parse(["music", "extract", xml, output,
                "--no-audio", "--no-jacket", "--no-progress", "--chart-format", format, .. options]);
            Assert.Empty(parsed.Errors);
            Assert.Equal(CliExitCodes.Success, await parsed.InvokeAsync(cancellationToken: ct));
            var files = Directory.GetFiles(output, "*." + format, SearchOption.AllDirectories);
            Assert.Equal(2, files.Length);
            foreach (var file in files)
            {
                if (format == "mgxc")
                {
                    var bytes = await File.ReadAllBytesAsync(file, ct);
                    Assert.Equal(expected, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(8)));
                    Assert.Equal(target == "extended", bytes.AsSpan().IndexOf("xh32"u8) >= 0);
                }
                else
                {
                    var text = await File.ReadAllTextAsync(file, ct);
                    Assert.StartsWith($"@VER\t{expected}", text);
                    Assert.Equal(target == "extended", text.Contains(MargreteInput.ExtendedEditorMarker, StringComparison.Ordinal));
                }
            }
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData("chart convert input.c2s output.ugc --editor-target 3")]
    [InlineData("chart convert input.c2s output.ugc --editor-target unknown")]
    [InlineData("music extract input output --editor-target unknown")]
    public void InvalidTarget_IsRejectedByCommandParser(string command) =>
        Assert.NotEmpty(RootCommands.BuildRootCommand().Parse(command).Errors);

    private static async Task ConvertAsync(string input, string output, CancellationToken ct, params string[] options)
    {
        var parsed = RootCommands.BuildRootCommand().Parse(["chart", "convert", input, output, "--no-progress", .. options]);
        Assert.Empty(parsed.Errors);
        Assert.Equal(CliExitCodes.Success, await parsed.InvokeAsync(cancellationToken: ct));
    }
}
