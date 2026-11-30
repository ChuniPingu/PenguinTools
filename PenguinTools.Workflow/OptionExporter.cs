using System.Collections.Concurrent;
using PenguinTools.Chart.Converter.c2s;
using PenguinTools.Chart.Writer.c2s;
using PenguinTools.Core.Asset;
using PenguinTools.Core.Diagnostic;
using PenguinTools.Core.Metadata;
using PenguinTools.Core.Xml;
using PenguinTools.Media;

namespace PenguinTools.Workflow;

public static class OptionExporter
{
    public static async Task<OperationResult> ExportAsync(
        MusicExportContext ctx,
        OptionExportSettings settings,
        ExportOutputPaths outputPaths,
        IEnumerable<OptionBook> books,
        string diagnosticsWorkingDirectory,
        CancellationToken ct,
        IProgress<ProgressReport>? progress = null)
    {
        settings.ValidateIds();
        var diagnostics = OptionExportBatch.CreateCollector();
        var processContext =
            new OptionExportProcessContext(diagnostics, settings.BatchSize, diagnosticsWorkingDirectory, ct, progress);
        var weEntries = new ConcurrentBag<Entry>();
        var ultEntries = new ConcurrentBag<Entry>();
        var releaseTag = ResolveReleaseTag(ctx.Assets, settings);
        var optionGenre = ResolveOptionGenre(ctx.Assets, settings);

        var bookList = books.ToArray();
        WallExportSession? walls = null;
        if (settings.ConvertWall)
        {
            walls = new WallExportSession(ctx, outputPaths.WallFolder, outputPaths.WallBindingsPath,
                settings.ConversionCache, settings.IgnoreCache);
            await walls.CheckConflictsAsync(bookList.Select(book => book.BookMeta), diagnostics, ct);
        }

        var bookContext = new BookExportContext(ctx, settings, outputPaths, releaseTag, optionGenre, processContext,
            new EventEntries(weEntries, ultEntries), walls);
        var batchDiagnostics = await OptionExportBatch.BatchAsync(
            bookList,
            (book, innerDiagnostics) => ConvertBookAsync(bookContext, book, innerDiagnostics),
            book => book.BookMeta.FilePath,
            processContext,
            true,
            book => book.Title);

        await GenerateAuxiliaryFilesAsync(settings, outputPaths, weEntries, ultEntries, releaseTag, ct);

        if (walls is not null)
        {
            var published = await walls.PublishAsync(
                batchComplete: settings.InputComplete && !batchDiagnostics.HasError && !diagnostics.HasError, ct: ct);
            foreach (var diagnostic in published.Diagnostics.Diagnostics)
            {
                diagnostics.Report(diagnostic);
            }
        }

        var snapshot = batchDiagnostics.Merge(DiagnosticSnapshot.Create(diagnostics));
        return (snapshot.HasError ? OperationResult.Failure() : OperationResult.Success())
            .WithDiagnostics(snapshot);
    }

    private sealed record EventEntries(ConcurrentBag<Entry> WorldsEnd, ConcurrentBag<Entry> Ultima);

    private sealed record BookExportContext(
        MusicExportContext Services, OptionExportSettings Settings, ExportOutputPaths OutputPaths,
        ReleaseTag ReleaseTag, Entry Genre, OptionExportProcessContext Process, EventEntries Events,
        WallExportSession? Walls);

    private static async Task ConvertBookAsync(
        BookExportContext context, OptionBook book, IDiagnosticSink diagnostics)
    {
        var (ctx, settings, outputPaths, releaseTag, optionGenre, process, events, walls) = context;
        var ct = process.CancellationToken;
        var workingDirectory = process.WorkingDirectory;
        ResourceIds.ValidateMetadata(book.BookMeta);
        _ = ResourceIds.RequireSong(book.BookMeta);
        var stage = await BuildStageAsync(ctx, book, settings, outputPaths, diagnostics, ct) ?? book.Stage;
        var genre = ResolveBookGenre(book, settings, optionGenre);

        if (settings.ConvertChart || settings.ConvertJacket)
        {
            var (xml, chartFolder) = await CreateMusicXmlAsync(book, stage, releaseTag, genre, outputPaths.MusicFolder);

            if (settings.ConvertChart)
            {
                await ConvertChartsAsync(book, xml, chartFolder, workingDirectory, diagnostics, events, settings.ChartCache, ct);
            }

            if (settings.ConvertJacket)
            {
                await ConvertJacketAsync(book, xml, chartFolder, settings, ctx, diagnostics, ct);
            }
        }

        if (settings.ConvertAudio)
        {
            await ConvertAudioAsync(book, outputPaths.CueFileFolder, settings, ctx, diagnostics, ct);
        }

        if (walls is not null && !DiagnosticSnapshot.Create(diagnostics).HasError)
        {
            await walls.QueueAsync(book.BookMeta, WallRequestOverrides.None, diagnostics, ct: ct);
        }
    }

    private static async Task<Entry?> BuildStageAsync(
        MusicExportContext ctx,
        OptionBook book,
        OptionExportSettings settings,
        ExportOutputPaths outputPaths,
        IDiagnosticSink diagnostics,
        CancellationToken ct)
    {
        if (!book.IsCustomStage || !settings.ConvertBackground)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(book.BookMeta.FullBgiFilePath))
        {
            throw new DiagnosticException(MsgKeys.Error_Background_file_is_not_set);
        }

        if (book.StageId is null)
        {
            throw new DiagnosticException(MsgKeys.Error_Stage_id_is_not_set);
        }

        var stageXml = new StageXml(book.StageId.Value, book.NotesFieldLine);
        var cachedConversion = await OptionConversionCacheArtifacts.CreateStageAsync(
            book,
            outputPaths.StageFolder,
            ct, settings.ConversionCache);
        if (!settings.IgnoreCache &&
            await OptionConversionCacheValidator.IsHitAsync(
                settings.ConversionCache,
                cachedConversion.Key,
                cachedConversion.State,
                cachedConversion.Outputs,
                ct))
        {
            ResourceIds.ValidateFieldLine(book.NotesFieldLine, ctx.Assets, diagnostics);
            return stageXml.Name;
        }

        var stageConverter = new StageConverter(
            new StageBuildRequest(
                ctx.Assets,
                book.BookMeta.FullBgiFilePath,
                [],
                book.StageId,
                outputPaths.StageFolder,
                book.NotesFieldLine,
                book.BookMeta.BackgroundOffset)
            {
                NotesFieldColors = book.BookMeta.NotesFieldColors
            },
            ctx.Images);
        var builtStage = await stageConverter.BuildAsync(ct);
        diagnostics.Report(builtStage.Diagnostics);
        if (!builtStage.Succeeded)
        {
            return null;
        }

        var stageEntry = builtStage.Value;

        await OptionConversionCacheValidator.StoreAsync(
            settings.ConversionCache,
            cachedConversion.Key,
            cachedConversion.State,
            cachedConversion.Outputs,
            ct);

        ct.ThrowIfCancellationRequested();
        return stageEntry;
    }

    private static async Task<(MusicXml Xml, string ChartFolder)> CreateMusicXmlAsync(
        OptionBook book,
        Entry stage,
        ReleaseTag releaseTag,
        Entry genre,
        string musicFolder)
    {
        var metaMap = book.Difficulties.ToDictionary(kv => kv.Key, kv => kv.Value.Meta);
        var xml = new MusicXml(metaMap, book.BookMeta.Difficulty)
        {
            ReleaseTagName = releaseTag.Name,
            StageName = stage,
            GenreNames = new List<Entry> { genre }
        };

        var chartFolder = await xml.SaveDirectoryAsync(musicFolder);
        return (xml, chartFolder);
    }

    private static void TrackEventEntry(OptionBook book, Difficulty difficulty, int songId,
        ConcurrentBag<Entry> weEntries, ConcurrentBag<Entry> ultEntries)
    {
        if (difficulty == Difficulty.WorldsEnd)
        {
            weEntries.Add(new Entry(songId, book.Title));
        }
        else if (difficulty == Difficulty.Ultima)
        {
            ultEntries.Add(new Entry(songId, book.Title));
        }
    }

    private static async Task ConvertChartsAsync(
        OptionBook book,
        MusicXml xml,
        string chartFolder,
        string workingDirectory,
        IDiagnosticSink diagnostics,
        EventEntries events,
        OptionChartConversionCache? cache,
        CancellationToken ct)
    {
        foreach (var (difficulty, item) in book.Difficulties)
        {
            if (item.SongId is not { } songId)
            {
                throw new DiagnosticException(MsgKeys.Error_Song_id_is_not_set);
            }

            TrackEventEntry(book, difficulty, songId, events.WorldsEnd, events.Ultima);

            var chartPath = Path.Combine(chartFolder, xml[difficulty].File);
            if (cache is not null && await cache.TryCopyAsync(item.Meta.FilePath, chartPath, ct) is { } cachedDiagnostics)
            {
                diagnostics.Report(cachedDiagnostics);
                continue;
            }
            var chartDiagnostics = OptionExportBatch.CreateCollector();

            void FlushChartDiagnostics()
            {
                diagnostics.Report(
                    OptionExportBatch.CreateItemDiagnostics(chartDiagnostics, item.Meta.FilePath, workingDirectory));
            }

            var convertedChart = new C2SChartConverter(new C2SConvertRequest(item.Chart)).Convert();
            chartDiagnostics.Report(convertedChart.Diagnostics);
            if (!convertedChart.Succeeded)
            {
                FlushChartDiagnostics();
                return;
            }

            var chartWriter = new C2SChartWriter(
                new C2SWriteRequest(chartPath, convertedChart.Value, item.Chart.GetCalculator()));
            var writtenChart = await chartWriter.WriteAsync(ct);
            chartDiagnostics.Report(writtenChart.Diagnostics);
            FlushChartDiagnostics();
            if (!writtenChart.Succeeded)
            {
                return;
            }

            if (cache is not null)
            {
                await cache.StoreAsync(item.Meta.FilePath, chartPath,
                    OptionExportBatch.CreateItemDiagnostics(chartDiagnostics, item.Meta.FilePath, workingDirectory), ct);
            }

            ct.ThrowIfCancellationRequested();
        }
    }

    private static async Task ConvertJacketAsync(
        OptionBook book,
        MusicXml xml,
        string chartFolder,
        OptionExportSettings settings,
        MusicExportContext ctx,
        IDiagnosticSink diagnostics,
        CancellationToken ct)
    {
        var jacketPath = book.BookMeta.FullJacketFilePath;
        if (!File.Exists(jacketPath))
        {
            diagnostics.Report(new PathDiagnostic(Severity.Warning, Msg.Key(MsgKeys.Error_Jacket_file_not_found),
                jacketPath));
            return;
        }

        var outputPath = Path.Combine(chartFolder, xml.JaketFile);
        var cachedConversion = await OptionConversionCacheArtifacts.CreateJacketAsync(
            xml.DataName,
            jacketPath,
            outputPath,
            ct, settings.ConversionCache);
        if (!settings.IgnoreCache &&
            await OptionConversionCacheValidator.IsHitAsync(
                settings.ConversionCache,
                cachedConversion.Key,
                cachedConversion.State,
                cachedConversion.Outputs,
                ct))
        {
            return;
        }

        var jacketConverter = new JacketConverter(
            new JacketConvertRequest(jacketPath, outputPath),
            ctx.Images);
        var convertedJacket = await jacketConverter.ConvertAsync(ct);
        diagnostics.Report(convertedJacket.Diagnostics);
        if (!convertedJacket.Succeeded)
        {
            return;
        }

        await OptionConversionCacheValidator.StoreAsync(
            settings.ConversionCache,
            cachedConversion.Key,
            cachedConversion.State,
            cachedConversion.Outputs,
            ct);

        ct.ThrowIfCancellationRequested();
    }

    private static async Task ConvertAudioAsync(
        OptionBook book,
        string cueFileFolder,
        OptionExportSettings settings,
        MusicExportContext ctx,
        IDiagnosticSink diagnostics,
        CancellationToken ct)
    {
        var songId = book.BookMeta.Id;
        var cachedConversion = songId is null
            ? null
            : await OptionConversionCacheArtifacts.CreateAudioAsync(
                book.BookMeta,
                cueFileFolder,
                settings.HcaEncryptionKey,
                ct, settings.ConversionCache);
        if (songId is not null &&
            cachedConversion is not null &&
            !settings.IgnoreCache &&
            await OptionConversionCacheValidator.IsHitAsync(
                settings.ConversionCache,
                cachedConversion.Key,
                cachedConversion.State,
                cachedConversion.Outputs,
                ct))
        {
            return;
        }

        var audioConverter = new AudioConverter(
            new AudioConvertRequest(
                book.BookMeta,
                cueFileFolder,
                ctx.AssetStore.GetTempPath(
                    $"c_{Path.GetFileNameWithoutExtension(book.BookMeta.FullBgmFilePath)}.wav"),
                settings.HcaEncryptionKey),
            ctx.Audio);
        var convertedAudio = await audioConverter.ConvertAsync(ct);
        diagnostics.Report(convertedAudio.Diagnostics);
        if (!convertedAudio.Succeeded)
        {
            return;
        }

        if (cachedConversion is not null)
        {
            await OptionConversionCacheValidator.StoreAsync(
                settings.ConversionCache,
                cachedConversion.Key,
                cachedConversion.State,
                cachedConversion.Outputs,
                ct);
        }

        ct.ThrowIfCancellationRequested();
    }

    private static async Task GenerateAuxiliaryFilesAsync(
        OptionExportSettings settings,
        ExportOutputPaths outputPaths,
        ConcurrentBag<Entry> weEntries,
        ConcurrentBag<Entry> ultEntries,
        ReleaseTag releaseTag,
        CancellationToken ct)
    {
        if (settings.CustomReleaseTagXml)
        {
            await releaseTag.SaveDirectoryAsync(outputPaths.ReleaseTagPath);
        }

        if (settings.GenerateEventXml && !ultEntries.IsEmpty)
        {
            var eventXml = new EventXml(settings.UltimaEventId, EventXml.MusicType.Ultima, ultEntries.ToHashSet());
            await eventXml.SaveDirectoryAsync(outputPaths.EventFolder);
            ct.ThrowIfCancellationRequested();
        }

        if (settings.GenerateEventXml && !weEntries.IsEmpty)
        {
            var eventXml = new EventXml(settings.WeEventId, EventXml.MusicType.WldEnd, weEntries.ToHashSet());
            await eventXml.SaveDirectoryAsync(outputPaths.EventFolder);
            ct.ThrowIfCancellationRequested();
        }
    }

    private static ReleaseTag ResolveReleaseTag(AssetManager assets, OptionExportSettings settings)
    {
        if (settings.CustomReleaseTagXml)
        {
            return new ReleaseTag(settings.CustomReleaseTagId, settings.CustomReleaseTagTitleName);
        }

        var titleName = assets.ReleaseTagNames
            .FirstOrDefault(entry => entry.Id == settings.SelectedReleaseTagId)?.Str;
        return new ReleaseTag(settings.SelectedReleaseTagId,
            string.IsNullOrWhiteSpace(titleName) ? ReleaseTag.DefaultTitleName : titleName);
    }

    private static Entry ResolveOptionGenre(AssetManager assets, OptionExportSettings settings)
    {
        if (settings.CustomGenre)
        {
            return new Entry(settings.CustomGenreId, settings.CustomGenreName);
        }

        var name = assets.GenreNames.FirstOrDefault(entry => entry.Id == settings.SelectedGenreId)?.Str;
        return new Entry(settings.SelectedGenreId, name ?? string.Empty);
    }

    private static Entry ResolveBookGenre(
        OptionBook book,
        OptionExportSettings settings,
        Entry optionGenre)
    {
        var chartGenre = book.BookMeta.Genre;
        if (chartGenre is not null && !settings.OverrideChartGenre)
        {
            return chartGenre;
        }

        return optionGenre;
    }
}
