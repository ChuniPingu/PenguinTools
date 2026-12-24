using System.Text.Json;
using PenguinTools.Assets;
using PenguinTools.Core;
using PenguinTools.Core.Asset;
using PenguinTools.Core.Diagnostic;
using PenguinTools.Core.Metadata;
using PenguinTools.Core.Xml;
using PenguinTools.Infrastructure;
using PenguinTools.Media;
using PenguinTools.Workflow;
using Xunit;
using UmgrChart = PenguinTools.Chart.Models.umgr.Chart;

namespace PenguinTools.Tests.Workflow;

public sealed class OptionExporterCacheTests
{
    [Fact]
    public async Task AudioCache_DistinguishesPreviewOriginsWithTheSameAudioOffset()
    {
        var workPath = Path.Combine(Path.GetTempPath(), "PenguinToolsTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workPath);
        var ct = TestContext.Current.CancellationToken;
        try
        {
            var audioPath = Path.Combine(workPath, "audio.wav");
            await File.WriteAllTextAsync(audioPath, "audio", ct);
            var original = new Meta
            {
                Id = 4321,
                BgmFilePath = audioPath,
                BgmEnableBarOffset = true,
                BgmPreviewStart = 10,
                BgmPreviewStop = 20
            };
            var fixedOrigin = original with { BgmFixedZeroOrigin = true, BgmManualOffset = original.BgmRealOffset };
            Assert.Equal(original.BgmRealOffset, fixedOrigin.BgmRealOffset);
            var output = Path.Combine(workPath, "cueFile");
            var originalRecipe = await OptionConversionCacheArtifacts.CreateAudioAsync(original, output, ct);
            var fixedOriginRecipe = await OptionConversionCacheArtifacts.CreateAudioAsync(fixedOrigin, output, ct);
            Assert.NotNull(originalRecipe.State);
            Assert.NotNull(fixedOriginRecipe.State);
            Assert.NotEqual(originalRecipe.State.RecipeHash, fixedOriginRecipe.State.RecipeHash);
        }
        finally { Directory.Delete(workPath, true); }
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void ImageMigration_InvalidatesPreviousImagesAndPreservesAudioCache(int version)
    {
        var entry = new OptionConversionCacheEntry { RecipeHash = "old" };
        var cache = new OptionConversionCache
        {
            Image = new OptionConversionCachePartition
            {
                Version = version,
                Entries = new Dictionary<string, OptionConversionCacheEntry> { ["jacket:old"] = entry, ["stage:old"] = entry }
            }
        };
        cache.SetEntry("audio:existing", entry);
        Assert.Null(cache.GetEntry("jacket:old"));
        Assert.Null(cache.GetEntry("stage:old"));
        Assert.Same(entry, cache.GetEntry("audio:existing"));
        cache.SetEntry("jacket:new", entry);
        Assert.Same(entry, cache.GetEntry("jacket:new"));
        Assert.Equal(OptionConversionCache.ImageCurrentVersion, cache.Image.Version);
        Assert.Single(cache.Image.Entries);
    }

    [Fact]
    public async Task ExportAsync_FailedJacketDoesNotSucceedOrPopulateCache()
    {
        var workPath = Path.Combine(Path.GetTempPath(), "PenguinToolsTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workPath);
        try
        {
            var chartPath = Path.Combine(workPath, "chart.ugc");
            var jacketPath = Path.Combine(workPath, "jacket.png");
            await File.WriteAllTextAsync(chartPath, "chart", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(jacketPath, "jacket", TestContext.Current.CancellationToken);
            var cache = new OptionConversionCache();
            var images = new CountingImageService { JacketFailure = new IOException("jacket conversion failed") };
            using var assetStore = new DummyAssetStore(workPath);
            var context = new MusicExportContext(TestAssets.Load(), TestMediaTool.Instance, images, assetStore,
                new DummyInfrastructureAssetProvider(workPath));
            var book = CreateBook(CreateMeta(workPath, chartPath) with { JacketFilePath = jacketPath }, false);

            var result = await OptionExporter.ExportAsync(context, CreateSettings(true, false, cache),
                ExportOutputPaths.FromOptionDirectory(Path.Combine(workPath, "AXXX")), [book], workPath,
                TestContext.Current.CancellationToken);

            Assert.False(result.Succeeded);
            Assert.True(result.Diagnostics.HasError);
            Assert.Contains(result.Diagnostics.Diagnostics, diagnostic =>
                diagnostic.RelatedException == images.JacketFailure);
            Assert.Null(cache.GetEntry("jacket:music4321"));
        }
        finally
        {
            Directory.Delete(workPath, true);
        }
    }

    [Fact]
    public async Task ExportAsync_SkipsJacket_WhenCachedInputsAndOutputsMatch()
    {
        var workPath = Path.Combine(Path.GetTempPath(), "PenguinToolsTests", Guid.NewGuid().ToString("N"));
        var outputPaths = ExportOutputPaths.FromOptionDirectory(Path.Combine(workPath, "AXXX"));
        var chartPath = Path.Combine(workPath, "chart.ugc");
        var jacketPath = Path.Combine(workPath, "jacket.png");
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(workPath);
        await File.WriteAllTextAsync(chartPath, "chart", ct);
        await File.WriteAllTextAsync(jacketPath, "jacket", ct);

        var cache = new OptionConversionCache();
        var settings = CreateSettings(true, false, cache);
        var images = new CountingImageService();
        using var assetStore = new DummyAssetStore(workPath);
        var context = new MusicExportContext(
            TestAssets.Load(),
            TestMediaTool.Instance,
            images,
            assetStore,
            new DummyInfrastructureAssetProvider(workPath));
        var meta = CreateMeta(workPath, chartPath) with
        {
            JacketFilePath = jacketPath
        };
        var book = CreateBook(meta, false);

        try
        {
            AssertExportSucceeded(await OptionExporter.ExportAsync(context, settings, outputPaths, [book], workPath, ct));
            AssertExportSucceeded(await OptionExporter.ExportAsync(context, settings, outputPaths, [book], workPath, ct));

            Assert.Equal(1, images.JacketConversions);
        }
        finally
        {
            if (Directory.Exists(workPath))
            {
                Directory.Delete(workPath, true);
            }
        }
    }

    [Fact]
    public async Task ExportAsync_ReconvertsJacket_WhenCachedOutputChanges()
    {
        var workPath = Path.Combine(Path.GetTempPath(), "PenguinToolsTests", Guid.NewGuid().ToString("N"));
        var outputPaths = ExportOutputPaths.FromOptionDirectory(Path.Combine(workPath, "AXXX"));
        var chartPath = Path.Combine(workPath, "chart.ugc");
        var jacketPath = Path.Combine(workPath, "jacket.png");
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(workPath);
        await File.WriteAllTextAsync(chartPath, "chart", ct);
        await File.WriteAllTextAsync(jacketPath, "jacket", ct);

        var cache = new OptionConversionCache();
        var settings = CreateSettings(true, false, cache);
        var images = new CountingImageService();
        using var assetStore = new DummyAssetStore(workPath);
        var context = new MusicExportContext(
            TestAssets.Load(),
            TestMediaTool.Instance,
            images,
            assetStore,
            new DummyInfrastructureAssetProvider(workPath));
        var meta = CreateMeta(workPath, chartPath) with
        {
            JacketFilePath = jacketPath
        };
        var book = CreateBook(meta, false);
        var jacketOutputPath = Path.Combine(outputPaths.MusicFolder, "music4321", "CHU_UI_Jacket_4321.dds");

        try
        {
            AssertExportSucceeded(await OptionExporter.ExportAsync(context, settings, outputPaths, [book], workPath, ct));
            await File.WriteAllTextAsync(jacketOutputPath, "edited output", ct);
            AssertExportSucceeded(await OptionExporter.ExportAsync(context, settings, outputPaths, [book], workPath, ct));

            Assert.Equal(2, images.JacketConversions);
        }
        finally
        {
            if (Directory.Exists(workPath))
            {
                Directory.Delete(workPath, true);
            }
        }
    }

    [Fact]
    public async Task ExportAsync_ReconvertsJacket_WhenIgnoreCacheEvenIfHit()
    {
        var workPath = Path.Combine(Path.GetTempPath(), "PenguinToolsTests", Guid.NewGuid().ToString("N"));
        var outputPaths = ExportOutputPaths.FromOptionDirectory(Path.Combine(workPath, "AXXX"));
        var chartPath = Path.Combine(workPath, "chart.ugc");
        var jacketPath = Path.Combine(workPath, "jacket.png");
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(workPath);
        await File.WriteAllTextAsync(chartPath, "chart", ct);
        await File.WriteAllTextAsync(jacketPath, "jacket", ct);

        var cache = new OptionConversionCache();
        var settings = CreateSettings(true, false, cache);
        var ignoreCacheSettings = CreateSettings(true, false, cache, ignoreCache: true);
        var images = new CountingImageService();
        using var assetStore = new DummyAssetStore(workPath);
        var context = new MusicExportContext(
            TestAssets.Load(),
            TestMediaTool.Instance,
            images,
            assetStore,
            new DummyInfrastructureAssetProvider(workPath));
        var meta = CreateMeta(workPath, chartPath) with
        {
            JacketFilePath = jacketPath
        };
        var book = CreateBook(meta, false);

        try
        {
            AssertExportSucceeded(await OptionExporter.ExportAsync(context, settings, outputPaths, [book], workPath, ct));
            Assert.NotNull(cache.GetEntry("jacket:music4321"));

            AssertExportSucceeded(await OptionExporter.ExportAsync(context, ignoreCacheSettings, outputPaths, [book], workPath, ct));

            Assert.Equal(2, images.JacketConversions);
            Assert.NotNull(cache.GetEntry("jacket:music4321"));
        }
        finally
        {
            if (Directory.Exists(workPath))
            {
                Directory.Delete(workPath, true);
            }
        }
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(9999, true)]
    public async Task ExportAsync_SkipsStageButKeepsFieldLineWarnings_WhenCachedInputsAndOutputsMatch(int fieldLine, bool warning)
    {
        var workPath = Path.Combine(Path.GetTempPath(), "PenguinToolsTests", Guid.NewGuid().ToString("N"));
        var outputPaths = ExportOutputPaths.FromOptionDirectory(Path.Combine(workPath, "AXXX"));
        var chartPath = Path.Combine(workPath, "chart.ugc");
        var backgroundPath = Path.Combine(workPath, "background.png");
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(workPath);
        await File.WriteAllTextAsync(chartPath, "chart", ct);
        await File.WriteAllTextAsync(backgroundPath, "background", ct);

        var cache = new OptionConversionCache();
        var settings = CreateSettings(false, true, cache);
        using var catalog = new MemoryStream("""{"notesFieldLine":[{"id":0,"str":"Orange"}]}"""u8.ToArray());
        var assets = new AssetManager(catalog);
        assets.DefineEntry(AssetType.FieldLines, new(fieldLine, "Chart-defined line"));
        var images = new CountingImageService();
        using var assetStore = new DummyAssetStore(workPath);
        var context = new MusicExportContext(
            TestAssets.Load(),
            TestMediaTool.Instance,
            images,
            assetStore,
            new DummyInfrastructureAssetProvider(workPath));
        var meta = CreateMeta(workPath, chartPath) with
        {
            BgiFilePath = backgroundPath,
            NotesFieldLine = new Entry(fieldLine, "Chart-defined line")
        };
        context = context with { Assets = assets };
        var book = CreateBook(meta, true);

        try
        {
            for (var build = 0; build < 2; build++)
            {
                var result = await OptionExporter.ExportAsync(context, settings, outputPaths, [book], workPath, ct);
                AssertExportSucceeded(result);
                Assert.Equal(warning ? 1 : 0, result.Diagnostics.Diagnostics.Count(d =>
                    d.Message.Key == MsgKeys.Warn_Field_line_unknown));
            }
            Assert.Equal(1, images.StageConversions);
            book.BookMeta.NotesFieldColors = null;
            AssertExportSucceeded(await OptionExporter.ExportAsync(context, settings, outputPaths, [book], workPath, ct));
            book.BookMeta.NotesFieldColors = new(0x112233, 0x445566);
            AssertExportSucceeded(await OptionExporter.ExportAsync(context, settings, outputPaths, [book], workPath, ct));
            AssertExportSucceeded(await OptionExporter.ExportAsync(context, settings, outputPaths, [book], workPath, ct));
            Assert.Equal(3, images.StageConversions);
        }
        finally
        {
            if (Directory.Exists(workPath))
            {
                Directory.Delete(workPath, true);
            }
        }
    }

    [Fact]
    public async Task AudioCache_HitsOnlyWhenInputsAndOutputsMatch()
    {
        var workPath = Path.Combine(Path.GetTempPath(), "PenguinToolsTests", Guid.NewGuid().ToString("N"));
        var chartPath = Path.Combine(workPath, "chart.ugc");
        var audioPath = Path.Combine(workPath, "audio.wav");
        var cueFileFolder = Path.Combine(workPath, "cueFile");
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(workPath);
        await File.WriteAllTextAsync(chartPath, "chart", ct);
        await File.WriteAllTextAsync(audioPath, "audio", ct);

        var meta = CreateMeta(workPath, chartPath) with
        {
            BgmFilePath = audioPath
        };

        try
        {
            var cache = new OptionConversionCache();
            var cachedConversion = await OptionConversionCacheArtifacts.CreateAudioAsync(
                meta,
                cueFileFolder,
                ct);
            await WriteOutputsAsync(cachedConversion.Outputs, "output", ct);

            await OptionConversionCacheValidator.StoreAsync(
                cache,
                cachedConversion.Key,
                cachedConversion.State,
                cachedConversion.Outputs,
                ct);

            Assert.True(await OptionConversionCacheValidator.IsHitAsync(
                cache,
                cachedConversion.Key,
                cachedConversion.State,
                cachedConversion.Outputs,
                ct));

            await File.WriteAllTextAsync(audioPath, "changed audio", ct);
            var changedInput = await OptionConversionCacheArtifacts.CreateAudioAsync(
                meta,
                cueFileFolder,
                ct);

            Assert.False(await OptionConversionCacheValidator.IsHitAsync(
                cache,
                changedInput.Key,
                changedInput.State,
                changedInput.Outputs,
                ct));
        }
        finally
        {
            if (Directory.Exists(workPath))
            {
                Directory.Delete(workPath, true);
            }
        }
    }

    [Fact]
    public async Task AudioCache_MissesWhenOutputChanges()
    {
        var workPath = Path.Combine(Path.GetTempPath(), "PenguinToolsTests", Guid.NewGuid().ToString("N"));
        var chartPath = Path.Combine(workPath, "chart.ugc");
        var audioPath = Path.Combine(workPath, "audio.wav");
        var cueFileFolder = Path.Combine(workPath, "cueFile");
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(workPath);
        await File.WriteAllTextAsync(chartPath, "chart", ct);
        await File.WriteAllTextAsync(audioPath, "audio", ct);

        var meta = CreateMeta(workPath, chartPath) with
        {
            BgmFilePath = audioPath
        };

        try
        {
            var cache = new OptionConversionCache();
            var cachedConversion = await OptionConversionCacheArtifacts.CreateAudioAsync(
                meta,
                cueFileFolder,
                ct);
            await WriteOutputsAsync(cachedConversion.Outputs, "output", ct);
            await OptionConversionCacheValidator.StoreAsync(
                cache,
                cachedConversion.Key,
                cachedConversion.State,
                cachedConversion.Outputs,
                ct);

            await File.WriteAllTextAsync(cachedConversion.Outputs[0].Path, "edited output", ct);

            Assert.False(await OptionConversionCacheValidator.IsHitAsync(
                cache,
                cachedConversion.Key,
                cachedConversion.State,
                cachedConversion.Outputs,
                ct));
        }
        finally
        {
            if (Directory.Exists(workPath))
            {
                Directory.Delete(workPath, true);
            }
        }
    }

    [Fact]
    public async Task AudioCache_MissesWhenHcaEncryptionKeyChanges()
    {
        var workPath = Path.Combine(Path.GetTempPath(), "PenguinToolsTests", Guid.NewGuid().ToString("N"));
        var chartPath = Path.Combine(workPath, "chart.ugc");
        var audioPath = Path.Combine(workPath, "audio.wav");
        var cueFileFolder = Path.Combine(workPath, "cueFile");
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(workPath);
        await File.WriteAllTextAsync(chartPath, "chart", ct);
        await File.WriteAllTextAsync(audioPath, "audio", ct);

        var meta = CreateMeta(workPath, chartPath) with
        {
            BgmFilePath = audioPath
        };

        try
        {
            var cache = new OptionConversionCache();
            var cachedConversion = await OptionConversionCacheArtifacts.CreateAudioAsync(
                meta,
                cueFileFolder,
                1,
                ct);
            await WriteOutputsAsync(cachedConversion.Outputs, "output", ct);
            await OptionConversionCacheValidator.StoreAsync(
                cache,
                cachedConversion.Key,
                cachedConversion.State,
                cachedConversion.Outputs,
                ct);

            var changedRecipe = await OptionConversionCacheArtifacts.CreateAudioAsync(
                meta,
                cueFileFolder,
                2,
                ct);

            Assert.False(await OptionConversionCacheValidator.IsHitAsync(
                cache,
                changedRecipe.Key,
                changedRecipe.State,
                changedRecipe.Outputs,
                ct));
        }
        finally
        {
            if (Directory.Exists(workPath))
            {
                Directory.Delete(workPath, true);
            }
        }
    }

    [Fact]
    public void OptionDocumentJson_RoundTripsConversionCache()
    {
        var document = new OptionDocument
        {
            HcaEncryptionKey = 123456789,
            ConversionCache = new OptionConversionCache()
        };
        document.ConversionCache.SetEntry("audio:4321", new OptionConversionCacheEntry
        {
            RecipeHash = "ABC",
            Inputs = new Dictionary<string, string>
            {
                ["bgm"] = "123"
            },
            Outputs = new Dictionary<string, string>
            {
                ["awb"] = "456"
            }
        });

        var json = JsonSerializer.Serialize(document, OptionDocumentJson.Default);
        var roundTripped = JsonSerializer.Deserialize<OptionDocument>(json, OptionDocumentJson.Default);

        Assert.NotNull(roundTripped);
        Assert.Equal(123456789UL, roundTripped.HcaEncryptionKey);
        var entry = roundTripped.ConversionCache.GetEntry("audio:4321");
        Assert.NotNull(entry);
        Assert.Equal("ABC", entry.RecipeHash);
        Assert.Equal("123", entry.Inputs["bgm"]);
        Assert.Equal("456", entry.Outputs["awb"]);
    }

    [Fact]
    public void CliOptionDocumentJson_RoundTripsConversionCache()
    {
        var document = new OptionDocument
        {
            HcaEncryptionKey = 987654321,
            ConversionCache = new OptionConversionCache()
        };
        document.ConversionCache.SetEntry("jacket:music4321", new OptionConversionCacheEntry
        {
            RecipeHash = "ABC",
            Inputs = new Dictionary<string, string>
            {
                ["jacket"] = "123"
            },
            Outputs = new Dictionary<string, string>
            {
                ["jacketDds"] = "456"
            }
        });

        var json = JsonSerializer.Serialize(document, OptionDocumentJson.Default);
        var roundTripped = JsonSerializer.Deserialize<OptionDocument>(json, OptionDocumentJson.Default);

        Assert.NotNull(roundTripped);
        Assert.Equal(987654321UL, roundTripped.HcaEncryptionKey);
        var entry = roundTripped.ConversionCache.GetEntry("jacket:music4321");
        Assert.NotNull(entry);
        Assert.Equal("ABC", entry.RecipeHash);
        Assert.Equal("123", entry.Inputs["jacket"]);
        Assert.Equal("456", entry.Outputs["jacketDds"]);
    }

    private static void AssertExportSucceeded(OperationResult result)
    {
        Assert.True(result.Succeeded);
        Assert.DoesNotContain(result.Diagnostics.Diagnostics, diagnostic => diagnostic.Severity == Severity.Error);
    }
    private static OptionExportSettings CreateSettings(
        bool convertJacket,
        bool convertBackground,
        OptionConversionCache cache,
        bool ignoreCache = false)
    {
        return new OptionExportSettings(
            ConvertChart: false,
            ConvertJacket: convertJacket,
            ConvertAudio: false,
            ConvertBackground: convertBackground,
            CustomReleaseTagXml: false,
            SelectedReleaseTagId: ReleaseTag.DefaultId,
            CustomReleaseTagId: ReleaseTag.CustomDefaultId,
            CustomReleaseTagTitleName: ReleaseTag.CustomDefaultTitleName,
            CustomGenre: true,
            SelectedGenreId: GenreDefaults.SelectedDefaultId,
            CustomGenreId: GenreDefaults.CustomDefaultId,
            CustomGenreName: GenreDefaults.CustomDefaultName,
            OverrideChartGenre: true,
            GenerateEventXml: false,
            UltimaEventId: 1000001,
            WeEventId: 1000002,
            BatchSize: 1,
            ConversionCache: cache,
            IgnoreCache: ignoreCache);
    }

    private static Meta CreateMeta(string workPath, string chartPath)
    {
        return new Meta
        {
            Id = 4321,
            Title = "Test Song",
            SortName = "Test Song",
            Artist = "Tester",
            Difficulty = Difficulty.Master,
            FilePath = chartPath,
            BgmFilePath = Path.Combine(workPath, "audio.wav")
        };
    }

    private static OptionBook CreateBook(Meta meta, bool isCustomStage)
    {
        meta.IsCustomStage = isCustomStage;
        meta.StageId = 54321;
        return new OptionBook(
            meta.Difficulty,
            new Dictionary<Difficulty, OptionDifficulty>
            {
                [Difficulty.Master] = new(new UmgrChart { Meta = meta })
            });
    }

    private static async Task WriteOutputsAsync(
        IReadOnlyList<OptionConversionArtifact> outputs,
        string content,
        CancellationToken ct)
    {
        foreach (var output in outputs)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(output.Path)!);
            await File.WriteAllTextAsync(output.Path, $"{output.Name}:{content}", ct);
        }
    }

    private sealed class CountingImageService : IImageService
    {
        public Task ConvertRasterToPngAsync(string source, string destination, CancellationToken ct = default) =>
            Task.CompletedTask;

        public int JacketConversions { get; private set; }
        public int StageConversions { get; private set; }
        public Exception? JacketFailure { get; init; }

        public Task<MediaValidationResult> CheckImageValidAsync(string src, CancellationToken ct = default)
        {
            return Task.FromResult(MediaValidationResult.Valid);
        }

        public async Task ConvertJacketAsync(string src, string dst, CancellationToken ct = default)
        {
            JacketConversions++;
            if (JacketFailure is not null)
            {
                throw JacketFailure;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            await File.WriteAllTextAsync(dst, await File.ReadAllTextAsync(src, ct), ct);
        }

        public Task ConvertWallAsync(string source, string destination, WallWidth width,
            CancellationToken ct = default) => File.WriteAllBytesAsync(destination, [1, 2, 3], ct);

        public async Task ConvertStageAsync(string background, string destination, string? notesFieldDestination,
            IReadOnlyList<string?>? effects, int backgroundOffset, string? templatePath,
            NotesFieldColors? notesFieldColors, CancellationToken ct)
        {
            StageConversions++;
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            await File.WriteAllTextAsync(destination, await File.ReadAllTextAsync(background, ct), ct);
            if (notesFieldDestination is not null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(notesFieldDestination)!);
                await File.WriteAllTextAsync(notesFieldDestination, "notes-field", ct);
            }
        }

        public Task<IReadOnlyList<string>> ExtractDdsAsync(string source, string outputDirectory, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }

        public Task<DdsDecodeResult> DecodeDdsAsync(string source, string destination, CancellationToken ct = default)
        {
            return Task.FromResult(new DdsDecodeResult(source, destination));
        }
    }

    private sealed class DummyInfrastructureAssetProvider(string workPath) : IInfrastructureAssetProvider
    {
        public string GetPath(InfrastructureAsset asset)
        {
            return asset switch
            {
                InfrastructureAsset.Texconv => Path.Combine(workPath, "texconv"),
                _ => throw new ArgumentOutOfRangeException(nameof(asset), asset, null)
            };
        }
    }

    private sealed class DummyAssetStore(string tempWorkPath) : IAssetStore
    {
        public string AssetDirectory { get; } = tempWorkPath;
        public string TempWorkPath { get; } = tempWorkPath;

        public bool HasAsset(string assetName)
        {
            return false;
        }

        public string GetAssetPath(string assetName)
        {
            return GetTempPath(assetName);
        }

        public string GetTempPath(string fileName)
        {
            Directory.CreateDirectory(TempWorkPath);
            return Path.Combine(TempWorkPath, Core.IO.TempFileNames.MakeUnique(fileName));
        }

        public Stream OpenRead(string assetName)
        {
            throw new FileNotFoundException(assetName);
        }

        public void Dispose()
        {
        }
    }
}
