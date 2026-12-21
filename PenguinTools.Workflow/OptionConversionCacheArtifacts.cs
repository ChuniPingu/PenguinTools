using System.Globalization;
using PenguinTools.Core.Metadata;
using PenguinTools.Core.Xml;
using PenguinTools.Media;

namespace PenguinTools.Workflow;

internal sealed record OptionCachedConversion(
    string Key,
    OptionConversionCacheState? State,
    IReadOnlyList<OptionConversionArtifact> Outputs);

internal static class OptionConversionCacheArtifacts
{
    private const string RecipeVersionKey = "recipeVersion";

    public static Task<OptionCachedConversion> CreateWallAsync(WallBuildRequest request, CancellationToken ct, OptionConversionCache? cache = null)
    {
        var xml = new DdsFieldWallXml(request.WallId);
        var directory = Path.Combine(request.OutputDirectory, xml.DataName);
        return CreateAsync(
            $"wall:{request.WallId}",
            new Dictionary<string, string?>
            {
                ["kind"] = "wall",
                [RecipeVersionKey] = "1",
                ["wallId"] = request.WallId.ToString(CultureInfo.InvariantCulture),
                ["width"] = request.Width.ToString(),
                ["netOpenName.id"] = xml.NetOpenName.Id.ToString(CultureInfo.InvariantCulture),
                ["netOpenName.str"] = xml.NetOpenName.Str,
                ["netOpenName.data"] = xml.NetOpenName.Data
            },
            new Dictionary<string, string> { ["wall"] = request.SourcePath },
            [
                new OptionConversionArtifact("wallXml", Path.Combine(directory, "DDSFieldWall.xml")),
                new OptionConversionArtifact("wallDds", Path.Combine(directory, xml.Image))
            ], cache, ct);
    }

    public static Task<OptionCachedConversion> CreateStageAsync(
        OptionBook book,
        string stageOutputFolder,
        CancellationToken ct,
        OptionConversionCache? cache = null)
    {
        if (book.StageId is not { } stageId)
        {
            throw new ArgumentException("Stage id is required for stage cache artifacts.", nameof(book));
        }

        var stageXml = new StageXml(stageId, book.NotesFieldLine);
        var stageFolder = Path.Combine(stageOutputFolder, stageXml.DataName);
        var outputs = new[]
        {
            new OptionConversionArtifact("stageXml", Path.Combine(stageFolder, "Stage.xml")),
            new OptionConversionArtifact("baseAfb", Path.Combine(stageFolder, stageXml.BaseFile)),
            new OptionConversionArtifact("notesFieldAfb", Path.Combine(stageFolder, stageXml.NotesFieldFile))
        };

        return CreateAsync(
            $"stage:{stageId}",
            CreateStageRecipe(book),
            new Dictionary<string, string>
            {
                ["background"] = book.BookMeta.FullBgiFilePath
            },
            outputs,
            cache, ct);
    }

    public static Task<OptionCachedConversion> CreateJacketAsync(
        string musicDataName,
        string jacketPath,
        string outputPath,
        CancellationToken ct,
        OptionConversionCache? cache = null)
    {
        return CreateAsync(
            $"jacket:{musicDataName}",
            new Dictionary<string, string?>
            {
                ["kind"] = "jacket",
                [RecipeVersionKey] = "1"
            },
            new Dictionary<string, string>
            {
                ["jacket"] = jacketPath
            },
            [new OptionConversionArtifact("jacketDds", outputPath)],
            cache, ct);
    }

    public static Task<OptionCachedConversion> CreateAudioAsync(
        Meta meta,
        string cueFileFolder,
        CancellationToken ct)
    {
        return CreateAudioAsync(
            meta,
            cueFileFolder,
            AudioConvertRequest.DefaultHcaEncryptionKey,
            ct);
    }

    public static Task<OptionCachedConversion> CreateAudioAsync(
        Meta meta,
        string cueFileFolder,
        ulong hcaEncryptionKey,
        CancellationToken ct,
        OptionConversionCache? cache = null)
    {
        if (meta.Id is not { } songId)
        {
            throw new ArgumentException("Song id is required for audio cache artifacts.", nameof(meta));
        }

        var cueXml = new CueFileXml(songId);
        var outputDir = Path.Combine(cueFileFolder, cueXml.DataName);
        var outputs = new[]
        {
            new OptionConversionArtifact("cueFileXml", Path.Combine(outputDir, "CueFile.xml")),
            new OptionConversionArtifact("acb", Path.Combine(outputDir, cueXml.AcbFile)),
            new OptionConversionArtifact("awb", Path.Combine(outputDir, cueXml.AwbFile))
        };

        return CreateAsync(
            $"audio:{songId}",
            CreateAudioRecipe(meta, hcaEncryptionKey),
            new Dictionary<string, string>
            {
                ["bgm"] = meta.FullBgmFilePath
            },
            outputs,
            cache, ct);
    }

    private static async Task<OptionCachedConversion> CreateAsync(
        string key,
        IReadOnlyDictionary<string, string?> recipe,
        IReadOnlyDictionary<string, string> inputs,
        IReadOnlyList<OptionConversionArtifact> outputs,
        OptionConversionCache? cache,
        CancellationToken ct)
    {
        var state = await OptionConversionCacheValidator.CreateStateAsync(recipe, inputs, ct, cache?.VerifiedInputs);
        return new OptionCachedConversion(key, state, outputs);
    }

    private static Dictionary<string, string?> CreateStageRecipe(OptionBook book)
    {
        return new Dictionary<string, string?>
        {
            ["kind"] = "stage",
            [RecipeVersionKey] = "4",
            ["notesFieldColorA"] = book.BookMeta.NotesFieldColors?.A.ToString("X6", CultureInfo.InvariantCulture),
            ["notesFieldColorB"] = book.BookMeta.NotesFieldColors?.B.ToString("X6", CultureInfo.InvariantCulture),
            ["stageId"] = book.StageId?.ToString(CultureInfo.InvariantCulture),
            ["backgroundOffset"] = OptionConversionCacheValidator.FormatInvariant(book.BookMeta.BackgroundOffset),
            ["notesFieldLine.id"] = book.NotesFieldLine.Id.ToString(CultureInfo.InvariantCulture),
            ["notesFieldLine.str"] = book.NotesFieldLine.Str,
            ["notesFieldLine.data"] = book.NotesFieldLine.Data,
            ["effect.count"] = "0"
        };
    }

    private static Dictionary<string, string?> CreateAudioRecipe(Meta meta, ulong hcaEncryptionKey)
    {
        return new Dictionary<string, string?>
        {
            ["kind"] = "audio",
            [RecipeVersionKey] = "3",
            ["songId"] = meta.Id?.ToString(CultureInfo.InvariantCulture),
            ["bgmRealOffset"] = OptionConversionCacheValidator.FormatInvariant(meta.BgmRealOffset),
            ["bgmPreviewStart"] = OptionConversionCacheValidator.FormatInvariant(meta.BgmPreviewStart),
            ["bgmPreviewStop"] = OptionConversionCacheValidator.FormatInvariant(meta.BgmPreviewStop),
            ["bgmEnableBarOffset"] = meta.BgmEnableBarOffset.ToString(),
            ["bgmFixedZeroOrigin"] = meta.BgmFixedZeroOrigin.ToString(),
            ["bgmBarOffset"] = OptionConversionCacheValidator.FormatInvariant(meta.BgmBarOffset),
            ["hcaEncryptionKey"] = hcaEncryptionKey.ToString(CultureInfo.InvariantCulture),
            ["hcaBitrate"] = CriConverter.DefaultBitrate.ToString(CultureInfo.InvariantCulture)
        };
    }
}
