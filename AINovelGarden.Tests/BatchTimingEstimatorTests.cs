using System.IO;
using AINovelGarden.Models;
using AINovelGarden.Services;
using Xunit;

namespace AINovelGarden.Tests;

public sealed class BatchTimingEstimatorTests : IDisposable
{
    private readonly string _tempDir;
    private readonly PortablePathService _paths;
    private readonly WorkspaceRepository _repo;

    public BatchTimingEstimatorTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ainovel_timing_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _paths = new PortablePathService(_tempDir);
        _repo = new WorkspaceRepository(_paths);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch { }
    }

    [Fact]
    public void TimingHistory_PersistsFiltersInvalidSamplesCapsPerStageAndClearsByModel()
    {
        // Invalid samples must be ignored
        _repo.AppendBatchTimingSample(new BatchTimingSample { ModelName = "", Stage = BatchStage.DraftingBody, DurationSeconds = 10 });
        _repo.AppendBatchTimingSample(new BatchTimingSample { ModelName = "gemma4:12b", Stage = BatchStage.DraftingBody, DurationSeconds = 0 });
        _repo.AppendBatchTimingSample(new BatchTimingSample { ModelName = "gemma4:12b", Stage = BatchStage.DraftingBody, DurationSeconds = -5 });
        _repo.AppendBatchTimingSample(new BatchTimingSample { ModelName = "gemma4:12b", Stage = BatchStage.DraftingBody, DurationSeconds = 5000 });
        Assert.Empty(_repo.LoadBatchTimingHistory().Samples);

        // Add 35 samples for gemma4:12b DraftingBody -> capped at 30 most recent
        var baseTime = new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.FromHours(9));
        for (var i = 0; i < 35; i++)
        {
            _repo.AppendBatchTimingSample(new BatchTimingSample
            {
                ModelName = "gemma4:12b",
                Stage = BatchStage.DraftingBody,
                DurationSeconds = 10 + i,
                TargetWordCount = 3000,
                ActualWordCount = 3000,
                RecordedAt = baseTime.AddMinutes(i)
            });
        }

        // Also add a sample for another model
        _repo.AppendBatchTimingSample(new BatchTimingSample
        {
            ModelName = "qwen3:14b",
            Stage = BatchStage.DraftingBody,
            DurationSeconds = 50,
            TargetWordCount = 3000,
            ActualWordCount = 3000,
            RecordedAt = baseTime.AddHours(2)
        });

        var loaded = _repo.LoadBatchTimingHistory();
        Assert.Equal(30, loaded.Samples.Count(s => s.ModelName == "gemma4:12b" && s.Stage == BatchStage.DraftingBody));
        Assert.Equal(1, loaded.Samples.Count(s => s.ModelName == "qwen3:14b"));

        // Clear only gemma4:12b -> qwen3:14b remains intact
        _repo.ClearBatchTimingHistory("gemma4:12b");
        var afterClear = _repo.LoadBatchTimingHistory();
        Assert.DoesNotContain(afterClear.Samples, s => s.ModelName == "gemma4:12b");
        Assert.Single(afterClear.Samples);
        Assert.Equal("qwen3:14b", afterClear.Samples[0].ModelName);
    }

    [Fact]
    public void EstimateQueue_ReturnsNoData_WhenActiveModelHasNoSamples()
    {
        var (novel, episodes, queue) = CreateSampleNovelAndQueue(episodeCount: 3, targetWordCount: 3000);
        var history = new BatchTimingHistory
        {
            Samples =
            [
                new BatchTimingSample
                {
                    ModelName = "other-model:7b",
                    Stage = BatchStage.DraftingBody,
                    DurationSeconds = 60,
                    ActualWordCount = 3000
                }
            ]
        };

        var est = BatchTimingEstimator.EstimateQueue(
            queue,
            id => id == novel.Id ? novel : null,
            _ => episodes,
            _ => null,
            (_, _) => false,
            null,
            new AppSettings { OllamaModel = "gemma4:12b" },
            history,
            nowOverride: new DateTimeOffset(2026, 12, 29, 21, 0, 0, TimeSpan.FromHours(9)));

        Assert.Equal(BatchEstimateStatus.NoData, est.Status);
        Assert.Null(est.EstimatedTotalSeconds);
        Assert.Null(est.EstimatedCompletionAt);
        Assert.Equal(1, est.RunnableNovelCount);
        Assert.Equal(3, est.RemainingEpisodeCount);
        Assert.Equal(9000, est.TotalTargetWordCount);
    }

    [Fact]
    public void EstimateQueue_UsesOutlierResistantMedianAndScalesByTargetWordCount()
    {
        var (novel, episodes, queue) = CreateSampleNovelAndQueue(episodeCount: 2, targetWordCount: 6000);
        queue.Options.RunRedundancyCheck = true;
        queue.Options.RunConsistencyCheck = false;
        queue.Options.RunIllustrationProposal = false;
        queue.Options.DispatchToComfyUi = false;

        // 3 samples for DraftingBody at 3000 chars: 60s, 60s, and a 900s cold-load outlier -> median = 60s per 3000 chars (20s/1000 chars)
        // So 6000 chars should estimate 120s per episode!
        var history = new BatchTimingHistory
        {
            Samples =
            [
                new BatchTimingSample { ModelName = "gemma4:12b", Stage = BatchStage.DraftingBody, DurationSeconds = 60, ActualWordCount = 3000 },
                new BatchTimingSample { ModelName = "gemma4:12b", Stage = BatchStage.DraftingBody, DurationSeconds = 60, ActualWordCount = 3000 },
                new BatchTimingSample { ModelName = "gemma4:12b", Stage = BatchStage.DraftingBody, DurationSeconds = 900, ActualWordCount = 3000 },
                new BatchTimingSample { ModelName = "gemma4:12b", Stage = BatchStage.ExtractingHandover, DurationSeconds = 10 },
                new BatchTimingSample { ModelName = "gemma4:12b", Stage = BatchStage.CheckingRedundancy, DurationSeconds = 30 }
            ]
        };

        var now = new DateTimeOffset(2026, 12, 29, 21, 0, 0, TimeSpan.FromHours(9));
        var est = BatchTimingEstimator.EstimateQueue(
            queue,
            id => id == novel.Id ? novel : null,
            _ => episodes,
            _ => null,
            (_, _) => false,
            null,
            new AppSettings { OllamaModel = "gemma4:12b" },
            history,
            nowOverride: now);

        // Per episode: 120s (draft 6000 chars) + 10s (handover) + 30s (redundancy) = 160s -> 2 episodes = 320s
        Assert.Equal(BatchEstimateStatus.Ready, est.Status);
        Assert.NotNull(est.EstimatedTotalSeconds);
        Assert.Equal(320.0, est.EstimatedTotalSeconds!.Value, precision: 2);
        Assert.Equal(now.AddSeconds(320), est.EstimatedCompletionAt);
        Assert.Empty(est.MissingStages);
    }

    [Fact]
    public void EstimateQueue_ReportsPartial_WhenEnabledStageLacksSamples()
    {
        var (novel, episodes, queue) = CreateSampleNovelAndQueue(episodeCount: 2, targetWordCount: 3000);
        queue.Options.RunRedundancyCheck = true;
        queue.Options.RunConsistencyCheck = false;
        queue.Options.RunIllustrationProposal = true;
        queue.Options.DispatchToComfyUi = false;

        var history = new BatchTimingHistory
        {
            Samples =
            [
                new BatchTimingSample { ModelName = "gemma4:12b", Stage = BatchStage.DraftingBody, DurationSeconds = 60, ActualWordCount = 3000 },
                new BatchTimingSample { ModelName = "gemma4:12b", Stage = BatchStage.CheckingRedundancy, DurationSeconds = 20 }
                // ProposingIllustrations deliberately missing
            ]
        };

        var est = BatchTimingEstimator.EstimateQueue(
            queue,
            id => id == novel.Id ? novel : null,
            _ => episodes,
            _ => null,
            (_, _) => false,
            null,
            new AppSettings { OllamaModel = "gemma4:12b" },
            history);

        Assert.Equal(BatchEstimateStatus.Partial, est.Status);
        Assert.Contains(BatchStage.ProposingIllustrations, est.MissingStages);
        Assert.NotNull(est.EstimatedTotalSeconds);
        Assert.True(est.EstimatedTotalSeconds!.Value >= 160.0);
    }

    [Fact]
    public void EstimateQueue_PausedResumeAndLiveActiveStage_CountsOnlyRemainingStagesAndSubtractsElapsed()
    {
        var (novel, episodes, queue) = CreateSampleNovelAndQueue(episodeCount: 2, targetWordCount: 3000);
        queue.Items[0].Status = BatchQueueItemStatus.Running;
        queue.Options.RunRedundancyCheck = true;
        queue.Options.RunConsistencyCheck = false;
        queue.Options.RunIllustrationProposal = false;
        queue.Options.DispatchToComfyUi = false;

        // Ep1 already completed; Ep2 has BodySaved & HandoverSaved, currently running CheckingRedundancy (elapsed 20s of 40s)
        var liveRunState = new BatchRunState
        {
            NovelId = novel.Id,
            CurrentEpisodeId = episodes[1].Id,
            CurrentStage = BatchStage.CheckingRedundancy,
            Episodes =
            [
                new BatchEpisodeProgress
                {
                    EpisodeId = episodes[0].Id,
                    BodySaved = true,
                    HandoverSaved = true,
                    RedundancyCheckDone = true,
                    Status = BatchEpisodeStatus.Completed
                },
                new BatchEpisodeProgress
                {
                    EpisodeId = episodes[1].Id,
                    BodySaved = true,
                    HandoverSaved = true,
                    RedundancyCheckDone = false,
                    Status = BatchEpisodeStatus.InProgress
                }
            ]
        };

        var history = new BatchTimingHistory
        {
            Samples =
            [
                new BatchTimingSample { ModelName = "gemma4:12b", Stage = BatchStage.DraftingBody, DurationSeconds = 100, ActualWordCount = 3000 },
                new BatchTimingSample { ModelName = "gemma4:12b", Stage = BatchStage.ExtractingHandover, DurationSeconds = 10 },
                new BatchTimingSample { ModelName = "gemma4:12b", Stage = BatchStage.CheckingRedundancy, DurationSeconds = 40 }
            ]
        };

        var est = BatchTimingEstimator.EstimateQueue(
            queue,
            id => id == novel.Id ? novel : null,
            _ => episodes,
            _ => liveRunState,
            (_, _) => false,
            null,
            new AppSettings { OllamaModel = "gemma4:12b" },
            history,
            includeRunningItems: true,
            liveActiveNovelId: novel.Id,
            liveActiveRunState: liveRunState,
            liveActiveStageElapsedSeconds: 20.0);

        // Remaining is only Ep2 CheckingRedundancy: 40s - 20s elapsed = 20s!
        Assert.Equal(BatchEstimateStatus.Ready, est.Status);
        Assert.Equal(1, est.RemainingEpisodeCount);
        Assert.Equal(20.0, est.EstimatedTotalSeconds!.Value, precision: 2);
    }

    [Fact]
    public void FormatCompletionClock_ShowsDateWhenCrossingMidnight()
    {
        var now = new DateTimeOffset(2026, 12, 29, 23, 30, 0, TimeSpan.FromHours(9));
        var sameDay = new DateTimeOffset(2026, 12, 29, 23, 55, 0, TimeSpan.FromHours(9));
        var nextDay = new DateTimeOffset(2026, 12, 30, 1, 15, 0, TimeSpan.FromHours(9));

        Assert.Equal("23:55", BatchTimingEstimator.FormatCompletionClock(sameDay, now));
        Assert.Equal("12/30 01:15", BatchTimingEstimator.FormatCompletionClock(nextDay, now));
    }

    private (NovelProject Novel, List<NovelEpisode> Episodes, BatchQueueState Queue) CreateSampleNovelAndQueue(
        int episodeCount,
        int targetWordCount)
    {
        var novel = new NovelProject
        {
            Id = "nov-timing-1",
            Title = "計測テスト小説",
            FolderName = "nov-timing-1"
        };

        var episodes = new List<NovelEpisode>();
        var epIds = new List<string>();
        for (var i = 1; i <= episodeCount; i++)
        {
            var ep = new NovelEpisode
            {
                Id = $"ep-{i}",
                EpisodeNumber = i,
                Title = $"第{i}話",
                OutlineMemo = $"第{i}話のあらすじメモ",
                TargetWordCount = targetWordCount
            };
            episodes.Add(ep);
            epIds.Add(ep.Id);
        }

        var queue = new BatchQueueState
        {
            Items =
            [
                new BatchQueueItem
                {
                    QueueItemId = "q-1",
                    NovelId = novel.Id,
                    NovelTitleSnapshot = novel.Title,
                    OrderIndex = 0,
                    EpisodeIds = epIds,
                    TotalEpisodeCount = epIds.Count,
                    Status = BatchQueueItemStatus.Pending
                }
            ]
        };

        return (novel, episodes, queue);
    }
}
