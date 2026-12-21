
using UmgrModel = PenguinTools.Chart.Models.umgr;

namespace PenguinTools.Chart.Writer.mgxc;

public sealed record MgxcWriteRequest(string Path, UmgrModel.Chart Chart)
{
    public EditorTarget Target { get; init; }
    public MgxcWriteRequest(string path, UmgrModel.Chart chart, EditorTarget target) : this(path, chart) => Target = target;
}
