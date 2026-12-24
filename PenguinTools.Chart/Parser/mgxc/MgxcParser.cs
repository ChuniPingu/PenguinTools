using PenguinTools.Core.Asset;
using PenguinTools.Core.Diagnostic;
using PenguinTools.Core.Metadata;
using PenguinTools.Media;

using UmgrModel = PenguinTools.Chart.Models.umgr;

namespace PenguinTools.Chart.Parser.mgxc;

public partial class MgxcParser
{
    private const string HeaderMgxc = "MGXC"; // 4D 47 58 43
    private const string HeaderMeta = "meta"; // 6D 65 74 61
    private const string HeaderEvnt = "evnt"; // 65 76 6E 74
    private const string HeaderDat2 = "dat2"; // 64 61 74 32

    public MgxcParser(MgxcParseRequest request, IMediaValidator mediaValidator)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(mediaValidator);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Path);
        ArgumentNullException.ThrowIfNull(request.Assets);

        MediaValidator = mediaValidator;
        Path = request.Path;
        Assets = request.Assets;
        Mgxc.Meta.ExVersion = 0;
        Mgxc.Meta.ExLongEnabled = false;
    }

    private int _version;
    private readonly List<byte> _notePayload = [];
    private bool _hasFixedZeroOriginMarker;
    private bool _hasPrerollBar1Marker;
    private IMediaValidator MediaValidator { get; }
    private DiagnosticCollector Diagnostic { get; } = new();
    private string Path { get; }
    private AssetManager Assets { get; }
    private List<Task> Tasks { get; } = [];
    private UmgrModel.Chart Mgxc { get; } = new();

    private void ReportAtPosition(Severity severity, MessageDescriptor message, long position, object? target = null)
    {
        Diagnostic.Report(new LocationDiagnostic(severity, message, checked((int)position), Path)
        {
            Target = target
        });
    }

    private void ReportAtPosition(Severity severity, MessageDescriptor message, int tick, long position,
        object? target = null)
    {
        Diagnostic.Report(new TimedLocationDiagnostic(severity, message, checked((int)position), tick, Path)
        {
            Target = target
        });
    }

    private void ThrowAtPosition(MessageDescriptor message, long position, object? target = null, int? tick = null)
    {
        if (tick is { } resolvedTick)
        {
            throw new TimedLocationDiagnosticException(message, checked((int)position), resolvedTick, Path, target);
        }

        throw new LocationDiagnosticException(message, checked((int)position), Path, target);
    }

    public async Task<OperationResult<UmgrModel.Chart>> ParseAsync(CancellationToken ct = default)
    {
        try
        {
            Mgxc.Meta.FilePath = Path;

            await using var fs = File.OpenRead(Path);
            using var br = new BinaryReader(fs);

            ReadHeader(br);
            ReadMetadata(br);

            if (ChartMetaCommands.IsIgnored(Mgxc.Meta.Comment))
            {
                await Task.WhenAll(Tasks);
                return ChartMetaCommands.SkipParse(Diagnostic, Path);
            }

            ReadPayload(br);
            PostProcessChart();

            await Task.WhenAll(Tasks);
            return OperationResult<UmgrModel.Chart>.Success(Mgxc).WithDiagnostics(Diagnostic);
        }
        catch (DiagnosticException ex)
        {
            Diagnostic.TimeCalculator ??= Mgxc.GetCalculator();
            Diagnostic.BackfillTimeCalculator();
            Diagnostic.Report(ex);
            return OperationResult<UmgrModel.Chart>.Failure().WithDiagnostics(Diagnostic);
        }
    }

    private void ReadHeader(BinaryReader br)
    {
        var header = br.ReadUtf8String(4);
        if (header != HeaderMgxc)
        {
            ThrowAtPosition(Msg.Create(MsgKeys.Error_Invalid_Header, header, HeaderMgxc), br.BaseStream.Position - 4);
        }

        br.ReadInt32(); // MGXC Block Size
        _version = br.ReadInt32();
        if (_version > 4)
        {
            ThrowAtPosition(Msg.Create(MsgKeys.Error_Chart_version_too_new, "MGXC", _version, 4), br.BaseStream.Position - 4);
        }

        if (_version < 1)
        {
            ThrowAtPosition(Msg.Create(MsgKeys.Error_Invalid_Header, _version, "MGXC v1-v4"), br.BaseStream.Position - 4);
        }
    }

    private void ReadMetadata(BinaryReader br)
    {
        br.ReadBlock(HeaderMeta, ParseMeta);
        // The extension declaration can follow the copyright field.
        Mgxc.Meta.Copyright = ChartExtras.CopyrightText(_copyright, IsExtended);
        void WarnInvalidMetadata() => ReportAtPosition(Severity.Warning,
            Msg.Key(MsgKeys.Warn_Roundtrip_metadata_ignored), br.BaseStream.Position);
        if (_copyright.Contains("PT_C2S_", StringComparison.Ordinal))
        {
            var clickEnabled = Mgxc.Extras.ClickEnabled;
            var tutorial = Mgxc.Extras.Tutorial;
            Mgxc.Extras = ChartExtras.FromCopyright(_copyright, WarnInvalidMetadata);
            Mgxc.Extras.ClickEnabled = clickEnabled;
            Mgxc.Extras.Tutorial = tutorial;
        }
        else
        {
            Mgxc.Extras.ReadCopyright(_copyright, WarnInvalidMetadata);
        }
    }

    private void ReadPayload(BinaryReader br)
    {
        using var payload = new MemoryStream();
        br.ReadBlock(HeaderEvnt, reader => CapturePayload(reader, payload, ParseEvent, true));
        ApplyEventMetadata();

        br.ReadBlock(HeaderDat2, reader => CapturePayload(reader, payload, ParseNote, false));

        RestoreBinarySnapshot(payload);
    }

    private void CapturePayload(BinaryReader reader, Stream payload, Action<BinaryReader> parse, bool isEvent)
    {
        var start = reader.BaseStream.Position;
        parse(reader);
        var end = reader.BaseStream.Position;
        if (isEvent && _lastEventWasExtras)
        {
            return;
        }

        reader.BaseStream.Position = start;
        var bytes = reader.ReadBytes(checked((int)(end - start)));
        payload.Write(bytes);
        if (!isEvent)
        {
            _notePayload.AddRange(bytes);
        }
    }

    private void ApplyEventMetadata()
    {
        if (IsExtended)
        {
            Mgxc.Extras.ClickCount = MargreteInput.ClickCount(_copyright) ?? Mgxc.Extras.ClickCount;
        }
        Mgxc.Extras.FixedZeroOrigin |= _hasFixedZeroOriginMarker || ChartExtras.HasFixedZeroOrigin(_copyright);
        Mgxc.Extras.PrerollBar1Applied |= _hasPrerollBar1Marker || ChartExtras.HasPrerollBar1(_copyright);
        Mgxc.Extras.ApplyCoordinateOrigin(Mgxc.Meta);
        Mgxc.Extras.EditorImageEvents = _imageEvents;
        Mgxc.Extras.RestoreEditorMetadata(Mgxc.Meta);
        C2sRoundTripComment.Absorb(Mgxc.Meta, Mgxc.Extras.RoundTripBookmarks);

        if (!Mgxc.Events.Children.OfType<UmgrModel.BpmEvent>().Any(b => b.Tick.Original == 0) && Mgxc.Meta.MainBpm > 0)
        {
            Mgxc.Events.AppendChild(new UmgrModel.BpmEvent { Tick = 0, Bpm = Mgxc.Meta.MainBpm });
        }

        Diagnostic.TimeCalculator = Mgxc.GetCalculator();
    }

    private void RestoreBinarySnapshot(MemoryStream payload)
    {
        Mgxc.Extras.BinarySnapshotValid = Mgxc.Extras.BinaryContentKey ==
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload.ToArray()));
        if (!Mgxc.Extras.BinarySnapshotValid)
        {
            Mgxc.Extras.HasSpeedSnapshot = false;
            return;
        }

        Mgxc.Extras.RestoreCrashAttributes(Mgxc);
    }

    private void PostProcessChart()
    {
        var payload = _notePayload.ToArray();
        if (IsExtended)
        {
            SlideSegmentMetadata.ReadBinary(Mgxc, _segmentFields);
            _curves.Apply(Mgxc, payload);
        }
        EditorNumbers.Restore(Mgxc);
        MgxcNoteRoles.Restore(payload, Mgxc.Extras.MgxcNoteSnapshots,
            Mgxc.Notes.Children.OfType<UmgrModel.ExTap>(), _version);
        if (IsExtended && !NativeExTapRoles.Restore(Mgxc, _copyright))
        {
            Diagnostic.Report(new Diagnostic(Severity.Warning, Msg.Key(MsgKeys.Warn_Ex_tap_roles_not_restored)));
        }
        Mgxc.Extras.CheckEventView(Mgxc);
        var post = new ChartPostProcessor(Mgxc, Diagnostic, Assets);
        post.Run();
        Mgxc.Extras.RestoreUserText(Mgxc.Meta);
        if (Mgxc.Extras.BinarySnapshotValid)
        {
            Mgxc.Extras.RestoreAppearance(Mgxc);
        }

        EditorProjection.Restore(Mgxc);
        if (IsExtended)
        {
            MargreteCurveMetadata.RestoreProfiles(Mgxc);
            NoteWidthRules.Widen(Mgxc, Diagnostic);
        }
        Mgxc.Extras.EditorFormatVersion = _version;
        Mgxc.Extras.SpeedModelKey = ChartExtras.SpeedKey(Mgxc);
        Mgxc.Extras.ParsedEventModelKey = C2SRoundTrip.OrderedViewHash(ChartExtras.EventView(Mgxc).Split('\n'));
        Mgxc.Extras.AirModelKey = C2sRoundTripKeys.FormatAirEditKey(Mgxc);
        Mgxc.Extras.SlaModelKey = C2sRoundTripKeys.FormatSlaEditKey(Mgxc);
        Mgxc.Extras.CheckLegacyColors(Mgxc, capture: true);
        ProcessMeta();
        Mgxc.Extras.SourceEditorTarget = IsExtended ? EditorTarget.Extended :
            _version <= 2 ? EditorTarget.Legacy : EditorTarget.Standard;
    }

    private void ProcessMeta()
    {
        if (string.IsNullOrWhiteSpace(Mgxc.Meta.SortName))
        {
            Mgxc.Meta.SortName = ChartPostProcessor.GetSortName(Mgxc.Meta.Title);
            Diagnostic.Report(new Diagnostic(Severity.Information, Msg.Create(MsgKeys.Mg_No_sortname_provided,
                ("title", Mgxc.Meta.Title), ("sortName", Mgxc.Meta.SortName))));
        }

        if (!string.IsNullOrWhiteSpace(Mgxc.Meta.WallFilePath))
        {
            QueueValidation(
                MediaValidator.CheckImageValidAsync(Mgxc.Meta.FullWallFilePath),
                Mgxc.Meta.FullWallFilePath,
                MsgKeys.Error_Invalid_wall_image,
                () => Mgxc.Meta.WallImageValid = false);
        }

        if (Mgxc.Meta.IsCustomStage && !string.IsNullOrWhiteSpace(Mgxc.Meta.FullBgiFilePath))
        {
            QueueValidation(
                MediaValidator.CheckImageValidAsync(Mgxc.Meta.FullBgiFilePath),
                Mgxc.Meta.FullBgiFilePath,
                MsgKeys.Error_Invalid_bg_image,
                () =>
                {
                    Mgxc.Meta.IsCustomStage = false;
                    Mgxc.Meta.BgiFilePath = string.Empty;
                });
        }
    }

    private void QueueValidation(Task<MediaValidationResult> validationTask, string path, string messageKey,
        Action onFailure)
    {
        Tasks.Add(MediaValidation.ReportAsync(validationTask, path, messageKey, onFailure, Diagnostic));
    }

}
