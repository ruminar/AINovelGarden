using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using AINovelGarden.Models;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;
using AINovelGarden.Views;
using Xunit;

namespace AINovelGarden.Tests;

public sealed class ComfyUiWorkflowDispatcherTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dispatcherDataDir;
    private readonly PortablePathService _paths;
    private readonly WorkspaceRepository _repo;

    public ComfyUiWorkflowDispatcherTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"AINovelGarden_ComfyUiTests_{Guid.NewGuid():N}");
        _dispatcherDataDir = Path.Combine(_tempDir, "dispatcher_data");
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
        catch
        {
            // Ignore cleanup lock contention
        }
    }

    [Fact]
    public void Publish_FollowsChapter54Protocol_OmitsApplyLora_SetsDirectOutputTrue_AndPreservesFifoSequence()
    {
        var p1 = ComfyUiWorkflowDispatcherClient.Publish(
            _dispatcherDataDir,
            new WorkflowDispatcherInstruction
            {
                Prompt = "1girl, school uniform, dramatic lighting",
                OutputFolder = @"D:\AINovelGarden\data\novels\n1\episodes\ep001\images",
                Filename = "凍りつく視線",
                DirectOutput = true
            });

        var p2 = ComfyUiWorkflowDispatcherClient.Publish(
            _dispatcherDataDir,
            new WorkflowDispatcherInstruction
            {
                Prompt = "1girl, cat peeking from backpack",
                OutputFolder = @"D:\AINovelGarden\data\novels\n1\episodes\ep001\images",
                Filename = "ノアの登場",
                DirectOutput = true
            });

        Assert.Equal(1UL, p1.SequenceNumber);
        Assert.Equal(2UL, p2.SequenceNumber);
        Assert.Matches(@"^00000000000000000001_[0-9a-f]{32}\.json$", Path.GetFileName(p1.PublishedFilePath));
        Assert.Matches(@"^00000000000000000002_[0-9a-f]{32}\.json$", Path.GetFileName(p2.PublishedFilePath));
        Assert.Equal("2", File.ReadAllText(Path.Combine(_dispatcherDataDir, "queue.seq"), Encoding.ASCII).Trim());

        // Verify UTF-8 without BOM
        var rawBytes = File.ReadAllBytes(p1.PublishedFilePath);
        Assert.False(rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF);

        using var doc = JsonDocument.Parse(rawBytes);
        var root = doc.RootElement;
        Assert.Equal("1girl, school uniform, dramatic lighting", root.GetProperty("prompt").GetString());
        Assert.Equal(@"D:\AINovelGarden\data\novels\n1\episodes\ep001\images", root.GetProperty("output_folder").GetString());
        Assert.Equal("凍りつく視線", root.GetProperty("filename").GetString());
        Assert.True(root.GetProperty("direct_output").GetBoolean());
        // apply_lora MUST be omitted per design spec so WorkflowDispatcher node UI default is used
        Assert.False(root.TryGetProperty("apply_lora", out _));

        // Ensure no leftover .tmp files remain
        Assert.Empty(Directory.EnumerateFiles(_dispatcherDataDir, "*.tmp"));
    }

    [Fact]
    public void Publish_FailsSafely_WhenQueueSeqMissingWithPendingInstructions_OrQueueLockBusy()
    {
        Directory.CreateDirectory(_dispatcherDataDir);

        // 1. Missing queue.seq while a pending published JSON exists -> must abort safely
        var orphanJson = Path.Combine(_dispatcherDataDir, "00000000000000000001_0123456789abcdef0123456789abcdef.json");
        File.WriteAllText(orphanJson, "{}", Encoding.UTF8);

        Assert.Throws<InvalidOperationException>(() =>
            ComfyUiWorkflowDispatcherClient.Publish(
                _dispatcherDataDir,
                new WorkflowDispatcherInstruction
                {
                    Prompt = "test",
                    OutputFolder = @"D:\tmp\images",
                    Filename = "Scene",
                    DirectOutput = true
                }));

        File.Delete(orphanJson);

        // 2. Active byte-0 lock on queue.lock -> retries and throws TimeoutException without leaving .tmp behind
        var lockPath = Path.Combine(_dispatcherDataDir, "queue.lock");
        using (var externalLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            externalLock.Lock(0, 1);
            try
            {
                Assert.Throws<TimeoutException>(() =>
                    ComfyUiWorkflowDispatcherClient.Publish(
                        _dispatcherDataDir,
                        new WorkflowDispatcherInstruction
                        {
                            Prompt = "blocked",
                            OutputFolder = @"D:\tmp\images",
                            Filename = "Scene",
                            DirectOutput = true
                        },
                        lockTimeout: TimeSpan.FromMilliseconds(120)));
            }
            finally
            {
                externalLock.Unlock(0, 1);
            }
        }

        Assert.Empty(Directory.EnumerateFiles(_dispatcherDataDir, "*.tmp"));
    }

    [Fact]
    public void Publish_InteropWithRealWorkflowDispatcherPythonQueue_WhenPresent()
    {
        ComfyUiWorkflowDispatcherClient.Publish(
            _dispatcherDataDir,
            new WorkflowDispatcherInstruction
            {
                Prompt = "1girl, spring cherry blossoms, smiling",
                OutputFolder = @"\\NOVEL-PC\NovelData\novels\n1\episodes\ep001\images",
                Filename = "桜舞う入学式",
                DirectOutput = true
            });

        // Use real ComfyUI-WorkflowDispatcher/instruction_queue.py when readable on the host;
        // otherwise run an equivalent Python msvcrt.locking + regex + JSON interop verification.
        const string pyQueueDir = @"d:\develop\workspace\ComfyUI-WorkflowDispatcher";
        var pyQueueFile = Path.Combine(pyQueueDir, "instruction_queue.py");
        var canReadRealModule = false;
        if (File.Exists(pyQueueFile))
        {
            try
            {
                using var _ = File.OpenRead(pyQueueFile);
                canReadRealModule = true;
            }
            catch
            {
                canReadRealModule = false;
            }
        }

        var scriptPath = Path.Combine(_tempDir, "verify_interop.py");
        var scriptBody = canReadRealModule
            ? $"""
import sys, json
from pathlib import Path
sys.path.insert(0, r'{pyQueueDir}')
import instruction_queue as iq
paths = iq.snapshot(Path(r'{_dispatcherDataDir}'))
assert len(paths) == 1, paths
data = json.loads(iq.read_instruction(paths[0]))
assert data['filename'] == '\u685c\u821e\u3046\u5165\u5b66\u5f0f', data
assert data['direct_output'] is True
assert 'apply_lora' not in data
print('PY_REAL_INTEROP_OK')
"""
            : $$"""
import json, msvcrt, re
from pathlib import Path
d = Path(r'{{_dispatcherDataDir}}')
pattern = re.compile(r'[0-9]{20}_[0-9a-f]{32}\.json')
with (d / 'queue.lock').open('a+b') as handle:
    handle.seek(0)
    msvcrt.locking(handle.fileno(), msvcrt.LK_NBLCK, 1)
    paths = sorted([p for p in d.iterdir() if pattern.fullmatch(p.name)], key=lambda p: p.name)
assert len(paths) == 1, paths
data = json.loads(paths[0].read_text(encoding='utf-8-sig'))
assert data['filename'] == '\u685c\u821e\u3046\u5165\u5b66\u5f0f', data
assert data['direct_output'] is True
assert 'apply_lora' not in data
assert (d / 'queue.seq').read_text(encoding='ascii').strip() == '1'
print('PY_PROTOCOL_INTEROP_OK')
""";
        File.WriteAllText(scriptPath, scriptBody, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var psi = new ProcessStartInfo("python", $"\"{scriptPath}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi);
        Assert.NotNull(proc);
        Assert.True(proc!.WaitForExit(10000), "Python interop check timed out.");
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        Assert.True(proc.ExitCode == 0, $"Python interop failed: {stderr}");
        Assert.Contains("INTEROP_OK", stdout);
    }

    [Fact]
    public void ResolveOutputFolderPath_SupportsLocalWindowsUncPosixAndRejectsInvalid()
    {
        var localData = Path.Combine(_tempDir, "data");
        var localImages = Path.Combine(localData, "novels", "novel_a", "episodes", "ep001", "images");

        // 1. Local (blank remote root)
        var localOut = ComfyUiIllustrationService.ResolveOutputFolderPath(localImages, localData, "");
        Assert.Equal(Path.GetFullPath(localImages), localOut);

        // 2. Windows UNC share (LAN PC -> PC)
        var uncOut = ComfyUiIllustrationService.ResolveOutputFolderPath(localImages, localData, @"\\NOVEL-PC\NovelData\");
        Assert.Equal(@"\\NOVEL-PC\NovelData\novels\novel_a\episodes\ep001\images", uncOut);

        // 3. POSIX mount path (Windows -> Linux ComfyUI)
        var posixOut = ComfyUiIllustrationService.ResolveOutputFolderPath(localImages, localData, "/mnt/noveldata/");
        Assert.Equal("/mnt/noveldata/novels/novel_a/episodes/ep001/images", posixOut);

        // 4. Relative remote path must be rejected
        Assert.Throws<InvalidOperationException>(() =>
            ComfyUiIllustrationService.ResolveOutputFolderPath(localImages, localData, "relative/path"));
    }

    [Fact]
    public void FilenameSanitization_HandlesInvalidCharsReservedNamesDuplicatesAndTitleRenameResilience()
    {
        Assert.Equal("朝焼けの校門", ComfyUiIllustrationService.SanitizeFilenameStem("朝焼けの校門.jpg", "ill-001"));
        Assert.Equal("A_B_C", ComfyUiIllustrationService.SanitizeFilenameStem("A:B/C?", "ill-001"));
        Assert.Equal("CON_img", ComfyUiIllustrationService.SanitizeFilenameStem("CON", "ill-001"));
        Assert.Equal("ill-abc123", ComfyUiIllustrationService.SanitizeFilenameStem("   ...  ", "ill-abc123"));

        // Duplicate title disambiguation within the same episode
        var slot1 = new IllustrationSlot { Id = "ill-001", Order = 0, Title = "凍りつく視線", ComfyUiPrompt = "scene 1", Status = IllustrationStatus.Approved };
        var slot2 = new IllustrationSlot { Id = "ill-002", Order = 1, Title = "凍りつく視線", ComfyUiPrompt = "scene 2", Status = IllustrationStatus.Approved };
        var slots = new List<IllustrationSlot> { slot1, slot2 };

        var name1 = ComfyUiIllustrationService.ResolveSlotFilenameStem(slot1, slots);
        var name2 = ComfyUiIllustrationService.ResolveSlotFilenameStem(slot2, slots);
        Assert.Equal("凍りつく視線", name1);
        Assert.Equal("凍りつく視線_2", name2);
    }

    [Fact]
    public void DispatchAndEpisodeImageSync_DeferredDetection_AutoSelectsOnlyWhenUnset_AndPreservesExistingSelection()
    {
        var novel = new NovelProject { Title = "Comfyテスト小説" };
        var ep = new NovelEpisode { NovelId = novel.Id, EpisodeNumber = 1, Title = "第一話" };
        var slot = new IllustrationSlot
        {
            Order = 0,
            Title = "凍りつく視線",
            Prompt = "教室で驚く少女",
            ComfyUiPrompt = "1girl, school uniform, surprised expression",
            Status = IllustrationStatus.Approved,
            ApprovedAt = DateTimeOffset.Now
        };
        ep.Illustrations.Add(slot);
        _repo.SaveNovel(novel, [ep]);
        _repo.SaveEpisode(novel, ep);

        var settings = new AppSettings
        {
            ComfyUiDispatcherDataDirectory = _dispatcherDataDir,
            ComfyUiDefaultDispatchCount = 2
        };

        // 1. Dispatch 2 instructions asynchronously
        var dispatchRes = ComfyUiIllustrationService.DispatchSlot(_paths, settings, novel, ep, slot, dispatchCount: 2);
        Assert.True(dispatchRes.Success);
        Assert.Equal(2, dispatchRes.DispatchedCount);
        Assert.Equal("凍りつく視線", slot.ComfyUiDispatchedFilename);
        Assert.Equal(IllustrationStatus.Queued, slot.Status);
        Assert.Null(slot.SelectedImageRelativePath); // Still unset before file exists!
        Assert.False(slot.HasImage);

        // Even if the user renames the slot Title after dispatching, ComfyUiDispatchedFilename still tracks it!
        slot.Title = "改題後のタイトル";

        // 2. Before any image exists -> sync makes no changes
        var syncEmpty = EpisodeImageSyncService.SyncEpisodeSlots(_paths, novel, ep);
        Assert.False(syncEmpty.AnyChanges);
        Assert.Null(slot.SelectedImageRelativePath);

        // 3. Zero-byte incomplete file is ignored safely
        var imagesDir = _paths.GetEpisodeImagesDirectory(novel.FolderName, ep.FolderName);
        var img1Path = Path.Combine(imagesDir, "凍りつく視線_0001.jpg");
        File.WriteAllBytes(img1Path, []);
        Assert.False(EpisodeImageSyncService.SyncEpisodeSlots(_paths, novel, ep).AnyChanges);

        // 4. Write valid JPEG bytes -> sync registers version AND auto-selects _0001.jpg
        File.WriteAllBytes(img1Path, [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01]);
        var syncFirst = EpisodeImageSyncService.SyncEpisodeSlots(_paths, novel, ep);
        Assert.True(syncFirst.AnyChanges);
        Assert.Equal(1, syncFirst.AddedVersionsCount);
        Assert.Equal(1, syncFirst.AutoSelectedSlotsCount);
        Assert.Equal("images/凍りつく視線_0001.jpg", slot.SelectedImageRelativePath);
        Assert.Equal(IllustrationStatus.Generated, slot.Status);
        Assert.Single(slot.Versions);

        // 5. Second image arrives -> added to Versions, existing selection (_0001.jpg) is PRESERVED!
        var img2Path = Path.Combine(imagesDir, "凍りつく視線_0002.jpg");
        File.WriteAllBytes(img2Path, [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x02]);
        var syncSecond = EpisodeImageSyncService.SyncEpisodeSlots(_paths, novel, ep);
        Assert.Equal(1, syncSecond.AddedVersionsCount);
        Assert.Equal(0, syncSecond.AutoSelectedSlotsCount);
        Assert.Equal("images/凍りつく視線_0001.jpg", slot.SelectedImageRelativePath);
        Assert.Equal(2, slot.Versions.Count);

        // 6. Folder picker lists both images (recommended first) and adopts _0002.jpg in-place without duplicating files
        var folderImages = EpisodeImageSyncService.ListEpisodeFolderImages(_paths, novel, ep, slot);
        Assert.Equal(2, folderImages.Count);
        Assert.All(folderImages, item => Assert.True(item.IsRecommendedForSlot));
        var secondItem = folderImages.First(i => i.FileName == "凍りつく視線_0002.jpg");
        EpisodeImageSyncService.AdoptExistingEpisodeImage(slot, secondItem);
        Assert.Equal("images/凍りつく視線_0002.jpg", slot.SelectedImageRelativePath);
        Assert.Equal(2, Directory.GetFiles(imagesDir).Length); // No duplicate copy created!
    }

    [Fact]
    public async Task ComfyUiPromptConversion_And_NovelDuplication_PreservePromptsAndNormalizeQueuedStatus()
    {
        var novel = new NovelProject
        {
            Title = "変換テスト作品",
            Bible = new StoryBible
            {
                ArtStyleHint = "watercolor light novel illustration",
                Characters =
                [
                    new CharacterProfile { Name = "アリス", Appearance = "silver long hair, crimson eyes", IsEnabled = true },
                    new CharacterProfile { Name = "無効キャラ", Appearance = "green mohawk", IsEnabled = false }
                ]
            }
        };
        var ep = new NovelEpisode { NovelId = novel.Id, EpisodeNumber = 1, Title = "序章", BodyText = "アリスは月明かりの庭園に立っていた。" };
        var slot = new IllustrationSlot
        {
            Title = "月夜の庭園",
            Prompt = "月明かりの下で微笑む銀髪の少女",
            ComfyUiPrompt = "1girl, silver long hair, crimson eyes, moonlit garden, gentle smile",
            ComfyUiDispatchedFilename = "月夜の庭園",
            Status = IllustrationStatus.Queued,
            ApprovedAt = DateTimeOffset.Now
        };
        ep.Illustrations.Add(slot);
        _repo.SaveNovel(novel, [ep]);
        _repo.SaveEpisode(novel, ep);

        // Prompt builder includes active character and excludes disabled character
        var convPrompt = NovelAiService.BuildComfyUiPromptConversionPrompt(novel, ep, slot);
        Assert.Contains("silver long hair", convPrompt);
        Assert.DoesNotContain("green mohawk", convPrompt);
        Assert.Contains("月明かりの下で微笑む銀髪の少女", convPrompt);

        // JSON parser extracts comfyUiPrompt cleanly
        var parsed = NovelAiService.ParseComfyUiPromptResult(
"""
```json
{ "comfyUiPrompt": "1girl, silver hair, moonlit garden" }
```
""");
        Assert.Equal("1girl, silver hair, moonlit garden", parsed);

        // Illustration proposal prompt optionally includes comfyUiPrompt instructions and parses comfyUiPrompt
        var proposalWithoutComfy = NovelAiService.BuildIllustrationProposalPrompt(novel, ep, [], includeComfyUiPrompt: false);
        var proposalWithComfy = NovelAiService.BuildIllustrationProposalPrompt(novel, ep, [], includeComfyUiPrompt: true);
        Assert.DoesNotContain("comfyUiPrompt", proposalWithoutComfy);
        Assert.Contains("comfyUiPrompt", proposalWithComfy);

        var parsedProposal = NovelAiService.ParseIllustrationProposalResult(
"""
{
  "proposals": [
    {
      "title": "月夜の庭園",
      "isCoverOrFrontispiece": false,
      "placementDescription": "冒頭",
      "insertAfterLine": "アリスは月明かりの庭園に立っていた。",
      "purpose": "幻想的な情景",
      "prompt": "月明かりの下で微笑む銀髪の少女",
      "comfyUiPrompt": "1girl, silver long hair, crimson eyes, moonlit garden, gentle smile",
      "caption": "静かな月夜。",
      "aspectRatio": "3:4",
      "suggestedReferenceAssetNames": []
    }
  ]
}
""");
        Assert.Single(parsedProposal.Proposals);
        Assert.Equal("1girl, silver long hair, crimson eyes, moonlit garden, gentle smile", parsedProposal.Proposals[0].ComfyUiPrompt);

        // Novel duplication preserves ComfyUiPrompt and normalizes transient Queued (no image) -> Approved
        var dup = await NovelDuplicationService.DuplicateNovelAsync(_paths, _repo, novel, [ep], [novel.Title]);
        Assert.True(dup.Success);
        var clonedEps = _repo.LoadEpisodesForNovel(dup.DuplicatedNovel!, loadBodies: false);
        Assert.Single(clonedEps);
        var clonedSlot = clonedEps[0].Illustrations[0];
        Assert.Equal(slot.ComfyUiPrompt, clonedSlot.ComfyUiPrompt);
        Assert.Equal(slot.ComfyUiDispatchedFilename, clonedSlot.ComfyUiDispatchedFilename);
        Assert.Equal(IllustrationStatus.Approved, clonedSlot.Status);
    }

    [Fact]
    public void ComfyUiDialogsAndSettings_StaSmokeTest()
    {
        Exception? staException = null;
        var thread = new Thread(() =>
        {
            EpisodeImagePickerWindow? picker = null;
            BatchIllustrationDispatchWindow? batchDlg = null;
            try
            {
                if (Application.Current is null)
                {
                    var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/AINovelGarden;component/Themes/LightColors.xaml", UriKind.Absolute)
                    });
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/AINovelGarden;component/Themes/NovelGardenTheme.xaml", UriKind.Absolute)
                    });
                }

                picker = new EpisodeImagePickerWindow(_tempDir, []);
                Assert.False(picker.AdoptButton.IsEnabled);
                picker.Close();
                picker = null;

                var slots = new List<IllustrationSlot>
                {
                    new() { Title = "挿絵1", Prompt = "p1", ComfyUiPrompt = "1girl", Status = IllustrationStatus.Approved },
                    new() { Title = "挿絵2", Prompt = "p2", ComfyUiPrompt = "", Status = IllustrationStatus.Approved }
                };
                batchDlg = new BatchIllustrationDispatchWindow(slots, defaultDispatchCount: 2, isComfyUiConfigured: true);
                Assert.True(batchDlg.NanoBananaRadio.IsChecked == true);
                batchDlg.ComfyUiRadio.IsChecked = true;
                Assert.Equal(Visibility.Visible, batchDlg.ComfyUiOptionsPanel.Visibility);
                Assert.True(batchDlg.ExecuteButton.IsEnabled);
                batchDlg.Close();
                batchDlg = null;

                var illView = new IllustrationsView();
                Assert.NotNull(illView);

                // Verify BulkIllustrationProposalWindow binds counters & checkbox cleanly
                var plan = new BulkIllustrationProposalPlan
                {
                    Novel = new NovelProject { Title = "杜子春" },
                    ScopeDisplayLabel = "対象作品：杜子春",
                    TotalEpisodesInScope = 6,
                    EpisodesForNewProposal =
                    [
                        new NovelEpisode { EpisodeNumber = 2, Title = "二", BodyText = "本文" },
                        new NovelEpisode { EpisodeNumber = 3, Title = "三", BodyText = "本文" }
                    ],
                    SkippedAlreadyHasIllustrationsCount = 1,
                    SkippedEmptyBodyCount = 0,
                    MissingComfyUiPromptSlots =
                    [
                        new BulkComfyUiMissingSlotTarget(
                            new NovelEpisode { EpisodeNumber = 1, Title = "一", BodyText = "本文" },
                            new IllustrationSlot { Title = "夕暮れ", Prompt = "p", ComfyUiPrompt = "" })
                    ]
                };
                var bulkDlg = new BulkIllustrationProposalWindow(plan, defaultIncludeComfyUiPrompt: true,
                    (_, _, _, _) => Task.FromResult(new BulkIllustrationProposalResult()));
                Assert.True(bulkDlg.IncludeComfyUiCheckBox.IsChecked == true);
                Assert.False(bulkDlg.AutoApproveCheckBox.IsChecked == true);
                Assert.Equal(Visibility.Visible, bulkDlg.FillComfyRow.Visibility);
                Assert.Equal(Visibility.Collapsed, bulkDlg.AutoApproveRow.Visibility);
                Assert.True(bulkDlg.ExecuteButton.IsEnabled);
                bulkDlg.IncludeComfyUiCheckBox.IsChecked = false;
                Assert.Equal(Visibility.Collapsed, bulkDlg.FillComfyRow.Visibility);
                bulkDlg.AutoApproveCheckBox.IsChecked = true;
                Assert.Equal(Visibility.Visible, bulkDlg.AutoApproveRow.Visibility);
                bulkDlg.Close();
            }
            catch (Exception ex)
            {
                staException = ex;
            }
            finally
            {
                picker?.Close();
                batchDlg?.Close();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "ComfyUI STA smoke test timed out.");
        Assert.Null(staException);
    }

    [Fact]
    public async Task BulkIllustrationProposalService_SkipsExistingAndEmpty_BackfillsMissingComfy_AndSupportsChapterScope()
    {
        var ch1 = new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章" };
        var ch2 = new NovelChapter { Order = 1, ChapterNumber = 2, Title = "第二章" };
        var novel = new NovelProject { Title = "杜子春", Chapters = [ch1, ch2] };

        // ep1 (ch1): already has 2 slots — 1 with ComfyUiPrompt, 1 missing ComfyUiPrompt
        var ep1 = new NovelEpisode { NovelId = novel.Id, ChapterId = ch1.Id, EpisodeNumber = 1, Title = "一", BodyText = "一話本文。" };
        ep1.Illustrations.Add(new IllustrationSlot { Order = 0, Title = "既存Comfy済", Prompt = "p1", ComfyUiPrompt = "existing prompt" });
        ep1.Illustrations.Add(new IllustrationSlot { Order = 1, Title = "既存Comfy未", Prompt = "p2", ComfyUiPrompt = "" });

        // ep2 (ch1): no illustrations, has body -> eligible for new proposal
        var ep2 = new NovelEpisode { NovelId = novel.Id, ChapterId = ch1.Id, EpisodeNumber = 2, Title = "二", BodyText = "二話本文。" };

        // ep3 (ch1): no illustrations, empty body -> skipped
        var ep3 = new NovelEpisode { NovelId = novel.Id, ChapterId = ch1.Id, EpisodeNumber = 3, Title = "三", BodyText = "" };

        // ep4 (ch2): no illustrations, has body -> eligible for novel scope, excluded from ch1 scope
        var ep4 = new NovelEpisode { NovelId = novel.Id, ChapterId = ch2.Id, EpisodeNumber = 4, Title = "四", BodyText = "四話本文。" };

        var allEps = new List<NovelEpisode> { ep1, ep2, ep3, ep4 };
        _repo.SaveNovel(novel, allEps);
        foreach (var e in allEps) _repo.SaveEpisode(novel, e);

        // 1. Chapter 1 plan excludes ep4
        var ch1Plan = BulkIllustrationProposalService.BuildPlan(_repo, novel, allEps, ch1);
        Assert.Single(ch1Plan.EpisodesForNewProposal);
        Assert.Equal(ep2.Id, ch1Plan.EpisodesForNewProposal[0].Id);
        Assert.Equal(1, ch1Plan.SkippedAlreadyHasIllustrationsCount);
        Assert.Equal(1, ch1Plan.SkippedEmptyBodyCount);
        Assert.Single(ch1Plan.MissingComfyUiPromptSlots);
        Assert.Equal("既存Comfy未", ch1Plan.MissingComfyUiPromptSlots[0].Slot.Title);
        Assert.Equal(1, ch1Plan.CountWorkItems(includeComfyUiPrompt: false));
        Assert.Equal(2, ch1Plan.CountWorkItems(includeComfyUiPrompt: true));

        // 2. Novel plan includes ep2 & ep4 for new proposals + 1 missing ComfyUI slot on ep1
        var novelPlan = BulkIllustrationProposalService.BuildPlan(_repo, novel, allEps, targetChapter: null);
        Assert.Equal(2, novelPlan.EpisodesForNewProposal.Count);
        Assert.Equal(3, novelPlan.CountWorkItems(includeComfyUiPrompt: true));

        // 3. Execute with includeComfyUiPrompt = true AND autoApprove = true using a fake INovelAiService
        var fakeAi = new FakeBulkProposalAiService();
        var result = await BulkIllustrationProposalService.ExecuteAsync(
            fakeAi,
            _repo,
            novelPlan,
            [],
            new AppSettings(),
            includeComfyUiPrompt: true,
            autoApprove: true);

        Assert.False(result.WasCanceled);
        Assert.Equal(0, result.ErrorCount);
        Assert.Equal(2, result.ProposedEpisodesCount);
        Assert.Equal(2, result.CreatedSlotsCount);
        Assert.Equal(1, result.FilledComfyUiPromptsCount);
        Assert.Equal(4, result.ApprovedSlotsCount); // 2 existing unapproved on ep1 + 2 newly proposed on ep2 & ep4

        // Verify ep1 existing ComfyUiPrompt untouched, missing slot backfilled, and both slots now Approved
        Assert.Equal(2, ep1.Illustrations.Count);
        Assert.Equal("existing prompt", ep1.Illustrations[0].ComfyUiPrompt);
        Assert.Equal("generated-comfy-for-既存Comfy未", ep1.Illustrations[1].ComfyUiPrompt);
        Assert.All(ep1.Illustrations, s => Assert.True(s.IsApproved));

        // Verify ep2 and ep4 got new slots with ComfyUiPrompt populated, Approved, and persisted
        Assert.Single(ep2.Illustrations);
        Assert.Equal("new-comfy-for-二", ep2.Illustrations[0].ComfyUiPrompt);
        Assert.True(ep2.Illustrations[0].IsApproved);
        Assert.Single(ep4.Illustrations);
        Assert.Equal("new-comfy-for-四", ep4.Illustrations[0].ComfyUiPrompt);
        Assert.True(ep4.Illustrations[0].IsApproved);
        Assert.Empty(ep3.Illustrations);

        // 4. Idempotency: rebuilding plan right after execution finds 0 work items even with autoApprove = true!
        var rerunPlan = BulkIllustrationProposalService.BuildPlan(_repo, novel, allEps, targetChapter: null);
        Assert.Equal(0, rerunPlan.CountWorkItems(includeComfyUiPrompt: true, autoApprove: true));
    }

    [Fact]
    public void IsLikelyEnglishLanguageBleed_DetectsEnglishInNonEnglishMode_AndAllowsNormalLocalizedPrompts()
    {
        // Exact user-observed English bleed case in Japanese mode
        const string bled = "Kaguya-hime, long flowing hair, white and silver traditional kimono, standing alone under a vast starry night sky, looking up at a large luminous moon, ethereal atmosphere";
        Assert.True(NovelAiService.IsLikelyEnglishLanguageBleed(bled, "ja"));
        Assert.True(NovelAiService.IsLikelyEnglishLanguageBleed(bled, "zh-CN"));
        Assert.True(NovelAiService.IsLikelyEnglishLanguageBleed(bled, "ko"));
        Assert.True(NovelAiService.IsLikelyEnglishLanguageBleed(bled, "ru"));
        Assert.False(NovelAiService.IsLikelyEnglishLanguageBleed(bled, "en")); // English mode is fine

        // Normal Japanese prompt (even with occasional English loanwords) must NOT be flagged
        const string normalJa = "白と銀の着物を纏ったかぐや姫が、満天の星空の下で大きな月を見上げている。ライトノベル風の繊細なタッチ、soft focusな背景。";
        Assert.False(NovelAiService.IsLikelyEnglishLanguageBleed(normalJa, "ja"));

        // Latin-script non-English mode: identical copy of comfyUiPrompt triggers bleed
        Assert.True(NovelAiService.IsLikelyEnglishLanguageBleed(bled, "fr", bled));
        Assert.False(NovelAiService.IsLikelyEnglishLanguageBleed("Une jeune femme en kimono blanc regardant la lune sous un ciel étoilé.", "fr", bled));
    }

    [Fact]
    public async Task ProposeIllustrationsAsync_AutoLocalizesOnlyEnglishBledNanoBananaPrompt_WhileKeepingProperSlotsUntouched()
    {
        LocalizationService.Instance.ApplyLanguage("ja");
        var novel = new NovelProject { Title = "竹取物語" };
        var episode = new NovelEpisode
        {
            NovelId = novel.Id,
            EpisodeNumber = 1,
            Title = "月下の静寂",
            BodyText = "かぐや姫は静かに夜空の月を見上げていた。"
        };

        // Verify strengthened prompt contains explicit language separation guidance
        var builtPrompt = NovelAiService.BuildIllustrationProposalPrompt(novel, episode, [], includeComfyUiPrompt: true);
        Assert.Contains("言語の厳格な分離", builtPrompt);

        var responses = new Queue<string>(
        [
            // Call 1: Proposal with slot 1 bled into English and slot 2 properly in Japanese
            """
            {
              "proposals": [
                {
                  "title": "月下の静寂",
                  "placementDescription": "夜空を見上げる場面",
                  "insertAfterLine": "かぐや姫は静かに夜空の月を見上げていた。",
                  "purpose": "孤独感を象徴的に描く",
                  "prompt": "Kaguya-hime, long flowing hair, white and silver traditional kimono, standing alone under a vast starry night sky, looking up at a large luminous moon",
                  "comfyUiPrompt": "1girl, long black hair, white kimono, starry night sky, full moon, melancholic",
                  "caption": "月の光に溶けゆく、言葉にならぬ孤独。",
                  "aspectRatio": "16:9",
                  "isCoverOrFrontispiece": false
                },
                {
                  "title": "宮廷の重圧",
                  "placementDescription": "宮廷へ到着する場面",
                  "insertAfterLine": "かぐや姫は静かに夜空の月を見上げていた。",
                  "purpose": "厳粛な空気を描く",
                  "prompt": "荘厳な平安宮廷の回廊に立つかぐや姫と翁。重厚な朱色の柱と柔らかな夕暮れの光、繊細なライトノベル挿絵調。",
                  "comfyUiPrompt": "1girl, old man, traditional japanese palace corridor, vermilion pillars, sunset light",
                  "caption": "厳粛な宮廷の気配。",
                  "aspectRatio": "16:9",
                  "isCoverOrFrontispiece": false
                }
              ]
            }
            """,
            // Call 2: Fallback localization triggered ONLY for slot 1
            """
            {
              "prompt": "白と銀の伝統的な着物を纏った長い黒髪のかぐや姫が、満天の星空の下に佇み、大きく輝く月を見上げている。月光が白い頬を照らす幻想的で繊細なライトノベル挿絵調。"
            }
            """
        ]);

        var fakeOllama = new SequentialStubOllamaClient(responses);
        var aiService = new NovelAiService(
            new AntigravityCliRunner(_paths),
            new DpapiSecretStore(_paths.SecretsFilePath),
            ollamaClient: fakeOllama);
        var settings = new AppSettings
        {
            TextAiProvider = TextAiProviderKind.Ollama,
            OllamaBaseUrl = "http://localhost:11434",
            OllamaModel = "gemma4:12b",
            GenerateComfyUiPromptOnIllustrationProposal = true
        };

        var result = await aiService.ProposeIllustrationsAsync(novel, episode, [], settings);

        // Exactly 2 calls: 1 proposal + 1 auto-correction for slot 1 ONLY (slot 2 was already Japanese!)
        Assert.Equal(2, fakeOllama.CallCount);
        Assert.Equal(2, result.Proposals.Count);
        Assert.Contains("かぐや姫", result.Proposals[0].Prompt);
        Assert.False(NovelAiService.IsLikelyEnglishLanguageBleed(result.Proposals[0].Prompt, "ja"));
        Assert.Contains("1girl", result.Proposals[0].ComfyUiPrompt); // English ComfyUI prompt preserved!
        Assert.Contains("荘厳な平安宮廷", result.Proposals[1].Prompt);
    }

    private sealed class SequentialStubOllamaClient(Queue<string> responses) : IOllamaClient
    {
        public int CallCount { get; private set; }
        public Task<OllamaConnectionTestResult> TestConnectionAsync(AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<OllamaModelInfo>> ListModelsAsync(AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<OllamaModelContextInfo?> GetModelContextInfoAsync(AppSettings settings, string modelName, CancellationToken ct = default) =>
            Task.FromResult<OllamaModelContextInfo?>(new OllamaModelContextInfo(65536, 16384));
        public Task<OllamaChatResult> GenerateChatAsync(AppSettings settings, OllamaChatRequest request, CancellationToken ct = default)
        {
            CallCount++;
            return Task.FromResult(new OllamaChatResult(responses.Dequeue(), 100, 100, "stop", 16384, null));
        }
        public Task UnloadModelAsync(AppSettings settings, CancellationToken ct = default) => Task.CompletedTask;
        public void InvalidateModelInfoCache() { }
    }

    private sealed class FakeBulkProposalAiService : INovelAiService
    {
        public Task<EpisodeDraftResult> DraftEpisodeAsync(EpisodeDraftRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<EpisodeContinueResult> ContinueEpisodeAsync(EpisodeContinueRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<EpisodeRevisionResult> ReviseEpisodeAsync(EpisodeRevisionRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ConsultationResult> ConsultStoryAsync(ConsultationRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<EpisodeAnalysisResult> AnalyzeEpisodeAndExtractSettingsAsync(NovelProject novel, NovelEpisode episode, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ConsistencyCheckResult> CheckConsistencyAsync(NovelProject novel, IReadOnlyList<NovelEpisode> targetEpisodes, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<RedundancyCheckResult> CheckRedundancyAsync(RedundancyCheckRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();

        public Task<IllustrationProposalResult> ProposeIllustrationsAsync(
            NovelProject novel,
            NovelEpisode episode,
            IReadOnlyList<ReferenceAsset> availableAssets,
            AppSettings settings,
            CancellationToken ct = default)
        {
            return Task.FromResult(new IllustrationProposalResult
            {
                Proposals =
                [
                    new IllustrationProposalItem
                    {
                        Title = $"{episode.Title}の挿絵",
                        PlacementDescription = "冒頭",
                        Purpose = "情景描写",
                        Prompt = $"{episode.Title}の日本語作画指示",
                        ComfyUiPrompt = settings.GenerateComfyUiPromptOnIllustrationProposal ? $"new-comfy-for-{episode.Title}" : string.Empty,
                        Caption = "キャプション",
                        AspectRatio = "3:4"
                    }
                ]
            });
        }

        public Task<string> GenerateComfyUiPromptAsync(
            NovelProject novel,
            NovelEpisode episode,
            IllustrationSlot slot,
            AppSettings settings,
            CancellationToken ct = default)
        {
            return Task.FromResult($"generated-comfy-for-{slot.Title}");
        }
    }
}
