using PenguinTools.Core.Asset;

namespace PenguinTools.Core.Metadata;

public partial record Meta
{
    public const int DefaultBackgroundOffset = 160;

    public string JacketFilePath { get; set; } = string.Empty;
    public string FullJacketFilePath => GetFullPath(JacketFilePath);

    public bool IsCustomStage { get; set; }
    public int? StageId { get; set; }

    public string BgiFilePath { get; set; } = string.Empty;
    public string FullBgiFilePath => GetFullPath(BgiFilePath);
    public int BackgroundOffset { get; set; } = DefaultBackgroundOffset;

    /// <summary>Null selects automatic colors from the rendered background.</summary>
    public NotesFieldColors? NotesFieldColors { get; set; } = NotesFieldColors.Neutral;

    public Entry NotesFieldLine { get; set; } = new(0, "Orange", "オレンジ");
    public Entry Stage { get; set; } = new(8, "レーベル 共通0008_新イエローリング");
}
