namespace PenguinTools.Media;

public sealed record StageBuildRequest(
    AssetManager Assets,
    string BackgroundPath,
    string?[]? EffectPaths,
    int? StageId,
    string OutFolder,
    Entry NoteFieldLane,
    int BackgroundOffset = Meta.DefaultBackgroundOffset)
{
    public NotesFieldColors? NotesFieldColors { get; init; } = NotesFieldColors.Neutral;
}
