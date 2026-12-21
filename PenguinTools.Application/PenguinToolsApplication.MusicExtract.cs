using System.Globalization;
using System.Xml.Linq;
using PenguinTools.Chart.Converter.ugc;
using PenguinTools.Chart.Parser.c2s;
using PenguinTools.Chart.Writer.mgxc;
using PenguinTools.Chart.Writer.ugc;
using PenguinTools.Core;
using PenguinTools.Core.Metadata;
using PenguinTools.Media;
using static PenguinTools.Application.RequestPaths;

namespace PenguinTools.Application;

public sealed partial class PenguinToolsApplication
{
    public async Task<OperationResult<MusicExtractResult>> ExtractMusicAsync(
        MusicExtractRequest request,
        IProgress<ProgressReport>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return await GuardAsync(() => ExtractMusicCoreAsync(request, progress, cancellationToken));
    }

    private async Task<OperationResult<MusicExtractResult>> ExtractMusicCoreAsync(
        MusicExtractRequest request, IProgress<ProgressReport>? progress, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(request.EditorTarget))
        {
            return ApplicationDiagnostics.Failure<MusicExtractResult>(
                Msg.Key(MsgKeys.Error_Editor_target_invalid));
        }
        if (request.OutputFormat is not (ChartFormat.Mgxc or ChartFormat.Ugc))
        {
            return ApplicationDiagnostics.Failure<MusicExtractResult>(
                Msg.Create(MsgKeys.Error_Invalid_Header, request.OutputFormat, "MGXC or UGC"));
        }
        var xmlPath = FullPath(request.MusicXmlPath);
        var output = FullPath(request.OutputDirectory);
        if (!File.Exists(xmlPath))
        {
            return ApplicationDiagnostics.Failure<MusicExtractResult>(Msg.Key(MsgKeys.Error_File_not_found), xmlPath);
        }

        var document = await LoadXmlAsync(xmlPath, cancellationToken);
        var root = document.Root ?? throw new InvalidDataException("Music.xml has no root element.");
        var songId = EntryId(root.Element("name"));
        ResourceIds.ValidateSong(songId);
        var title = EntryString(root.Element("name"));
        var artist = EntryString(root.Element("artistName"));
        var cueId = EntryId(root.Element("cueFileName"));
        var cueName = EntryString(root.Element("cueFileName"));
        var xmlDirectory = Path.GetDirectoryName(xmlPath)!;
        var songFolder = Path.Combine(output, songId.ToString(CultureInfo.InvariantCulture));
        var outputParent = Path.GetDirectoryName(output) ?? output;
        Directory.CreateDirectory(outputParent);
        var stage = Path.Combine(outputParent, $".PenguinTools-reverse-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stage);
        var chartSummaries = new List<MusicExtractChartSummary>();
        var diagnostics = OperationResult.Success().Diagnostics;
        var musicFileName = $"{songId}_music.wav";
        var jacketFileName = $"{songId}_jacket.png";
        try
        {
            var fumenRows = root.Element("fumens")?.Elements("MusicFumenData")
                .Where(x => Bool(x.Element("enable"))).ToArray() ?? [];
            if (fumenRows.Length == 0)
            {
                throw new InvalidDataException("Music.xml contains no enabled fumens.");
            }

            var totalSteps = (request.NoAudio ? 0 : 1) + (request.NoJacket ? 0 : 1) + fumenRows.Length;
            var completed = 0;
            progress?.Report(new ProgressReport(
                Item: Path.GetFileName(xmlPath),
                Label: title,
                Completed: 0,
                Total: totalSteps));

            CriExtractResult? audio = null;
            if (!request.NoAudio)
            {
                var (acb, awb) = DiscoverCri(request, xmlPath, cueId, cueName);
                var source = acb ?? awb ?? throw new FileNotFoundException("Required ACB/AWB media was not found.");
                audio = await _dependencies.Audio.ExtractCriAudioAsync(
                    new CriExtractOptions(source, Path.Combine(stage, "audio"), acb is not null ? awb : acb,
                        request.HcaKey), cancellationToken);
                var selected = SelectCue(audio.Cues, cueName);
                var musicWav = Path.Combine(stage, musicFileName);
                File.Copy(selected.WavPath, musicWav, true);
                completed++;
                progress?.Report(new ProgressReport(
                    Item: Path.GetFileName(source),
                    Label: title,
                    Completed: completed,
                    Total: totalSteps));
            }

            string? jacketPng = null;
            if (!request.NoJacket)
            {
                var jacket = OptionalFullPath(request.JacketPath) ?? ResolveRelative(xmlDirectory,
                    root.Element("jaketFile")?.Element("path")?.Value);
                jacketPng = Path.Combine(stage, jacketFileName);
                await ExtractMusicJacketAsync(jacket, jacketPng, cancellationToken);
                completed++;
                progress?.Report(new ProgressReport(
                    Item: Path.GetFileName(jacket),
                    Label: title,
                    Completed: completed,
                    Total: totalSteps));
            }

            foreach (var row in fumenRows)
            {
                var extracted = await ExtractMusicChartAsync(row,
                    new MusicExtractionContext(request, root, xmlDirectory, stage, songFolder, audio, jacketPng is not null),
                    cancellationToken);
                diagnostics = diagnostics.Merge(extracted.Diagnostics);
                if (!extracted.Succeeded)
                {
                    return OperationResult<MusicExtractResult>.Failure().WithDiagnostics(diagnostics);
                }

                chartSummaries.Add(extracted.Value);
                completed++;
                progress?.Report(new ProgressReport(
                    Item: Path.GetFileName(ResolveRelative(xmlDirectory, row.Element("file")?.Element("path")?.Value)),
                    Label: title,
                    Completed: completed,
                    Total: totalSteps));
            }

            var artifacts = PublishExtractedMusic(stage, songFolder);
            return OperationResult<MusicExtractResult>.Success(new MusicExtractResult(
                xmlPath, songFolder, songId, title, artist, chartSummaries, artifacts)).WithDiagnostics(diagnostics);
        }
        finally
        {
            if (Directory.Exists(stage))
            {
                Directory.Delete(stage, true);
            }
        }
    }

    private static List<ApplicationArtifact> PublishExtractedMusic(string stage, string songFolder)
    {
        Directory.CreateDirectory(songFolder);
        var artifacts = new List<ApplicationArtifact>();
        foreach (var file in Directory.EnumerateFiles(stage, "*", SearchOption.TopDirectoryOnly))
        {
            var destination = Path.Combine(songFolder, Path.GetFileName(file));
            File.Move(file, destination, true);
            var kind = Path.GetExtension(file).ToLowerInvariant() switch
            {
                ".mgxc" => "chart.mgxc",
                ".ugc" => "chart.ugc",
                ".wav" => "audio.wav",
                ".png" => "jacket.png",
                _ => "music.file"
            };
            artifacts.Add(new ApplicationArtifact(kind, destination));
        }
        return artifacts;
    }

    private async Task ExtractMusicJacketAsync(string? jacket, string destination, CancellationToken cancellationToken)
    {
        if (jacket is null || !File.Exists(jacket))
        {
            throw new FileNotFoundException("Required jacket media was not found.", jacket);
        }

        if (Path.GetExtension(jacket).Equals(".dds", StringComparison.OrdinalIgnoreCase))
        {
            await _dependencies.Images.DecodeDdsAsync(jacket, destination, cancellationToken);
        }
        else
        {
            await _dependencies.Images.ConvertRasterToPngAsync(jacket, destination, cancellationToken);
        }
    }

    private sealed record MusicExtractionContext(
        MusicExtractRequest Request, XElement Music, string XmlDirectory, string Stage, string SongFolder,
        CriExtractResult? Audio, bool HasJacket);

    private static async Task<OperationResult<MusicExtractChartSummary>> ExtractMusicChartAsync(
        XElement row, MusicExtractionContext context, CancellationToken cancellationToken)
    {
        var (request, root, xmlDirectory, stage, songFolder, audio, hasJacket) = context;
        var songId = EntryId(root.Element("name"));
        ResourceIds.ValidateSong(songId);
        var title = EntryString(root.Element("name"));
        var artist = EntryString(root.Element("artistName"));
        var cueName = EntryString(root.Element("cueFileName"));
        var starDifficulty = Int(root.Element("starDifType"));
        var musicFileName = $"{songId}_music.wav";
        var jacketFileName = $"{songId}_jacket.png";
        cancellationToken.ThrowIfCancellationRequested();
        var difficultyId = EntryId(row.Element("type"));
        var chartPath = ResolveRelative(xmlDirectory, row.Element("file")?.Element("path")?.Value)
                        ?? throw new InvalidDataException("Enabled fumen has no file path.");
        var parsed = await new C2SParser(new C2SParseRequest(chartPath)).ParseAsync(cancellationToken);
        if (!parsed.Succeeded)
        {
            return OperationResult<MusicExtractChartSummary>.Failure().WithDiagnostics(parsed.Diagnostics);
        }

        var chart = parsed.Value;
        chart.Meta.Id = songId;
        chart.Meta.MgxcId = songId.ToString(CultureInfo.InvariantCulture);
        chart.Meta.Title = title;
        chart.Meta.Artist = artist;
        chart.Meta.Difficulty = DifficultyFromMusicId(difficultyId);
        if (chart.Meta.Difficulty == Difficulty.WorldsEnd &&
            Enum.IsDefined((StarDifficulty)starDifficulty))
        {
            chart.Meta.WeDifficulty = (StarDifficulty)starDifficulty;
        }

        chart.Meta.Level = Int(row.Element("level")) + Int(row.Element("levelDecimal")) / 100m;
        chart.Meta.Designer = Value(row.Element("notesDesigner"), chart.Meta.Designer);
        var xmlBpm = Decimal(row.Element("defaultBpm"));
        if (xmlBpm > 0)
        {
            chart.Meta.MainBpm = xmlBpm;
        }

        chart.Meta.BgmFilePath = audio is null ? string.Empty : musicFileName;
        chart.Meta.JacketFilePath = hasJacket ? jacketFileName : string.Empty;
        if (audio is not null)
        {
            var cue = SelectCue(audio.Cues, cueName);
            chart.Meta.BgmPreviewStart = (cue.PreviewStartMs ?? 0) / 1000m;
            chart.Meta.BgmPreviewStop = (cue.PreviewStopMs ?? 0) / 1000m;
        }
        var converted = new UgcChartConverter(new UgcConvertRequest(chart, request.DebugTil)).Convert();
        if (!converted.Succeeded)
        {
            return OperationResult<MusicExtractChartSummary>.Failure().WithDiagnostics(converted.Diagnostics);
        }

        var filename = $"{songId}_{difficultyId}.{ToChartFormatName(request.OutputFormat)}";
        var staged = Path.Combine(stage, filename);
        // Extracted media references are relative to the new song folder.
        converted.Value.Meta.FilePath = staged;
        var written = request.OutputFormat == ChartFormat.Ugc
            ? await new UgcChartWriter(staged, converted.Value, request.EditorTarget).WriteAsync(cancellationToken)
            : await new MgxcChartWriter(new MgxcWriteRequest(staged, converted.Value, request.EditorTarget)).WriteAsync(cancellationToken);
        return ApplicationDiagnostics.Merge(new MusicExtractChartSummary(songId, difficultyId,
            chart.Meta.Difficulty.ToString(), chart.Meta.Level, chart.Meta.Designer, chart.Meta.MainBpm,
            Path.Combine(songFolder, filename)), parsed.Diagnostics.Merge(converted.Diagnostics), written);
    }

    private static async Task<XDocument> LoadXmlAsync(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        return await XDocument.LoadAsync(stream, LoadOptions.None, ct);
    }

    private static CriCue SelectCue(IReadOnlyList<CriCue> cues, string cueName)
    {
        var named = cues.Where(x => string.Equals(x.Name, cueName, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (named.Length == 1)
        {
            return named[0];
        }

        var zero = cues.Where(x => x.CueId == 0).ToArray();
        if (zero.Length == 1)
        {
            return zero[0];
        }

        throw new InvalidDataException("Audio cue selection is ambiguous.");
    }

    private static (string? Acb, string? Awb) DiscoverCri(
        MusicExtractRequest request, string xmlPath, int cueId, string cueName)
    {
        var acb = OptionalFullPath(request.AcbPath);
        var awb = OptionalFullPath(request.AwbPath);
        if (acb is not null || awb is not null)
        {
            return (acb, awb);
        }

        var root = Directory.GetParent(Path.GetDirectoryName(xmlPath)!)?.Parent?.FullName ?? Path.GetDirectoryName(xmlPath)!;
        var expectedDirectory = Path.Combine(root, "cueFile", $"cueFile{cueId:000000}");
        var dirs = Directory.Exists(expectedDirectory)
            ? [expectedDirectory]
            : Directory.EnumerateDirectories(root, $"cueFile{cueId:000000}", SearchOption.AllDirectories).ToArray();
        if (dirs.Length != 1)
        {
            return (null, null);
        }

        var expectedAcb = Path.Combine(dirs[0], $"{cueName}.acb");
        acb = File.Exists(expectedAcb) ? expectedAcb
            : Directory.EnumerateFiles(dirs[0], "*.acb").OrderBy(x => x, StringComparer.Ordinal).FirstOrDefault();
        var expectedAwb = Path.Combine(dirs[0], $"{cueName}.awb");
        if (File.Exists(expectedAwb))
        {
            awb = expectedAwb;
        }
        else if (acb is not null)
        {
            awb = Path.ChangeExtension(acb, ".awb");
        }
        else
        {
            awb = Directory.EnumerateFiles(dirs[0], "*.awb").OrderBy(x => x, StringComparer.Ordinal).FirstOrDefault();
        }

        if (awb is not null && !File.Exists(awb))
        {
            awb = null;
        }

        return (acb, awb);
    }

    private static string? ResolveRelative(string root, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return Path.GetFullPath(Path.IsPathRooted(value) ? value : Path.Combine(root, value));
    }
    private static int EntryId(XElement? value) => Int(value?.Element("id"));
    private static string EntryString(XElement? value) => value?.Element("str")?.Value ?? string.Empty;
    private static bool Bool(XElement? value) => bool.TryParse(value?.Value, out var result) && result;
    private static int Int(XElement? value) => int.TryParse(value?.Value, out var result) ? result : 0;
    private static decimal Decimal(XElement? value) => decimal.TryParse(value?.Value, System.Globalization.CultureInfo.InvariantCulture, out var result) ? result : 0;
    private static string Value(XElement? value, string fallback) => string.IsNullOrWhiteSpace(value?.Value) ? fallback : value.Value;
    private static Difficulty DifficultyFromMusicId(int value) => value switch
    {
        0 => Difficulty.Basic,
        1 => Difficulty.Advanced,
        2 => Difficulty.Expert,
        3 => Difficulty.Master,
        4 => Difficulty.Ultima,
        5 => Difficulty.WorldsEnd,
        _ => Difficulty.Master
    };
}
