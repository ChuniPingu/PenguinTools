using System.Text.Json;
using System.Text.Json.Serialization;
using PenguinTools.Core.Asset;
using PenguinTools.Core.Xml;
using PenguinTools.Media;

namespace PenguinTools.Workflow;

public sealed class OptionDocument
{
    public string OptionName { get; set; } = "AXXX";

    public static bool IsValidOptionName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 4)
        {
            return false;
        }

        if (name[0] is not ('A' or 'a') || name[^1] == '.')
        {
            return false;
        }

        foreach (var ch in name)
        {
            if (ch is < '!' or > '~' or '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*')
            {
                return false;
            }
        }

        return true;
    }

    public string OptionId
    {
        get;
        set => field = string.IsNullOrWhiteSpace(value) ? CreateOptionId() : value.Trim();
    } = CreateOptionId();

    public bool ConvertChart { get; set; } = true;

    [JsonConverter(typeof(ChartFileDiscoveryJsonConverter))]
    public List<ChartFileFormat> ChartFileDiscovery { get; set; } =
        [ChartFileFormat.Mgxc, ChartFileFormat.Ugc];

    public bool ConvertAudio { get; set; } = true;

    public bool ConvertJacket { get; set; } = true;

    public bool ConvertBackground { get; set; } = true;

    public bool ConvertWall { get; set; } = true;

    public ulong HcaEncryptionKey { get; set; } = AudioConvertRequest.DefaultHcaEncryptionKey;

    public bool GenerateEventXml { get; set; } = true;

    public bool CustomReleaseTagXml { get; set; }

    public int SelectedReleaseTagId { get; set; } = ReleaseTag.CustomDefaultId;

    public int CustomReleaseTagId { get; set; } = ReleaseTag.CustomDefaultId;

    public string CustomReleaseTagTitleName
    {
        get;
        set => field = string.IsNullOrWhiteSpace(value)
            ? ReleaseTag.CustomDefaultTitleName
            : value.Trim();
    } = ReleaseTag.CustomDefaultTitleName;

    public bool CustomGenre { get; set; }

    public int SelectedGenreId { get; set; } = GenreDefaults.SelectedDefaultId;

    public int CustomGenreId { get; set; } = GenreDefaults.CustomDefaultId;

    public string CustomGenreName
    {
        get;
        set => field = string.IsNullOrWhiteSpace(value)
            ? GenreDefaults.CustomDefaultName
            : value.Trim();
    } = GenreDefaults.CustomDefaultName;

    public bool OverrideChartGenre { get; set; } = true;

    public int UltimaEventId { get; set; } = 1000001;

    public int WeEventId { get; set; } = 1000002;

    public int BatchSize { get; set; } = 8;

    public OptionConversionCache ConversionCache { get; set; } = new();

    public bool HasExportableWork()
    {
        return ConvertChart || ConvertAudio || ConvertJacket || ConvertBackground || ConvertWall || GenerateEventXml;
    }

    public OptionExportSettings ToExportSettings()
    {
        ConversionCache ??= new OptionConversionCache();

        var settings = new OptionExportSettings(
            ConvertChart: ConvertChart,
            ConvertJacket: ConvertJacket,
            ConvertAudio: ConvertAudio,
            ConvertBackground: ConvertBackground,
            CustomReleaseTagXml: CustomReleaseTagXml,
            SelectedReleaseTagId: SelectedReleaseTagId,
            CustomReleaseTagId: CustomReleaseTagId,
            CustomReleaseTagTitleName: CustomReleaseTagTitleName,
            CustomGenre: CustomGenre,
            SelectedGenreId: SelectedGenreId,
            CustomGenreId: CustomGenreId,
            CustomGenreName: CustomGenreName,
            OverrideChartGenre: OverrideChartGenre,
            GenerateEventXml: GenerateEventXml,
            UltimaEventId: UltimaEventId,
            WeEventId: WeEventId,
            BatchSize: BatchSize,
            ConversionCache: ConversionCache,
            HcaEncryptionKey: HcaEncryptionKey,
            ConvertWall: ConvertWall);
        settings.ValidateIds();
        return settings;
    }

    private static string CreateOptionId()
    {
        return Guid.NewGuid().ToString("N");
    }
}

public static class OptionDocumentJson
{
    public static readonly JsonSerializerOptions Default = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
}
