using PenguinTools.Chart.Models;

namespace PenguinTools.Chart;

internal static class AirInversion
{
    internal static Color InvertedColor(AirDirection direction) =>
        direction is AirDirection.DW or AirDirection.DL or AirDirection.DR ? Color.GRN : Color.PNK;

    internal static Color LongNoteColor(Color arrowColor) =>
        arrowColor is Color.PNK or Color.GRN ? Color.PNK : Color.DEF;
}
