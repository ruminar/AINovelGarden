using System.IO;
using System.Windows;
using AINovelGarden.Models;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;
using AINovelGarden.Views;
using Xunit;

namespace AINovelGarden.Tests;

public sealed class IllustrationPlacementTests : IDisposable
{
    private readonly string _tempDir;
    private readonly PortablePathService _paths;

    public IllustrationPlacementTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"AINovelGarden_IllPlace_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _paths = new PortablePathService(_tempDir);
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
            // Ignore cleanup errors
        }
    }

    [Fact]
    public void ParseEntries_FormatsAozoraRubyForDisplayWithoutAlteringRawText()
    {
        var body = "朝の｜光《ひかり》が差した。\n\n{{ILLUSTRATION:ill-001}}\n\n「おはよう」";
        var entries = IllustrationPlacementService.ParseEntries(body);

        Assert.Equal(3, entries.Count);
        Assert.False(entries[0].IsIllustration);
        Assert.Equal("朝の｜光《ひかり》が差した。", entries[0].RawText);
        Assert.Equal("朝の光（ひかり）が差した。", entries[0].DisplayText);

        Assert.True(entries[1].IsIllustration);
        Assert.Equal("ill-001", entries[1].SlotId);

        Assert.False(entries[2].IsIllustration);
        Assert.Equal("「おはよう」", entries[2].RawText);
    }

    [Fact]
    public void MoveOrInsertMarker_MovesBetweenParagraphs_InsertsUnplaced_AndPreservesAllProseVerbatim()
    {
        var body = "第一段落。\n\n{{ILLUSTRATION:ill-001}}\n\n第二段落。\n\n第三段落。";

        // 1. Move ill-001 from after paragraph 1 (index 1) to after paragraph 2 (before visual index 3 = "第三段落。")
        var moved = IllustrationPlacementService.MoveOrInsertMarker(body, "ill-001", insertBeforeVisualIndex: 3);
        Assert.True(moved.Changed);
        Assert.False(moved.PlacedBeforeFirstParagraph);

        var afterEntries = IllustrationPlacementService.ParseEntries(moved.UpdatedBodyText);
        Assert.Equal(4, afterEntries.Count);
        Assert.Equal("第一段落。", afterEntries[0].RawText);
        Assert.Equal("第二段落。", afterEntries[1].RawText);
        Assert.True(afterEntries[2].IsIllustration);
        Assert.Equal("ill-001", afterEntries[2].SlotId);
        Assert.Equal("第三段落。", afterEntries[3].RawText);

        // 2. Dropping directly before or after its own position is a safe no-op
        var noop1 = IllustrationPlacementService.MoveOrInsertMarker(moved.UpdatedBodyText, "ill-001", insertBeforeVisualIndex: 2);
        var noop2 = IllustrationPlacementService.MoveOrInsertMarker(moved.UpdatedBodyText, "ill-001", insertBeforeVisualIndex: 3);
        Assert.False(noop1.Changed);
        Assert.False(noop2.Changed);

        // 3. Insert an unplaced manual slot ill-002 at the very top (index 0)
        var insertedTop = IllustrationPlacementService.MoveOrInsertMarker(moved.UpdatedBodyText, "ill-002", insertBeforeVisualIndex: 0);
        Assert.True(insertedTop.Changed);
        Assert.True(insertedTop.PlacedBeforeFirstParagraph);

        var finalEntries = IllustrationPlacementService.ParseEntries(insertedTop.UpdatedBodyText);
        Assert.Equal(5, finalEntries.Count);
        Assert.True(finalEntries[0].IsIllustration);
        Assert.Equal("ill-002", finalEntries[0].SlotId);
        Assert.Equal("第一段落。", finalEntries[1].RawText);
        Assert.Equal("第二段落。", finalEntries[2].RawText);
        Assert.Equal("ill-001", finalEntries[3].SlotId);
        Assert.Equal("第三段落。", finalEntries[4].RawText);
    }

    [Fact]
    public void MainViewModel_PlacementTabTracksUnplacedSlots_ClearsFrontispieceWhenMovedDown_AndPreservesRevisionLocks()
    {
        var vm = new MainViewModel(_paths);
        try
        {
            vm.EpisodeBodyText = "段落一\n\n段落二\n\n段落三";
            vm.ActiveTab = "Revision";
            vm.ApplyLockAllOperation(isLocked: true);
            vm.SaveRevisionStateIfDirty();

            // Switch to Illustrations -> Placement tab and add a manual slot
            vm.ActiveTab = "Illustrations";
            vm.ActiveIllustrationRightTab = "Placement";
            vm.AddManualIllustrationCommand.Execute(null);

            var manualSlot = vm.SelectedIllustration!;
            manualSlot.IsCoverOrFrontispiece = true;
            Assert.Contains(vm.UnplacedIllustrationSlots, s => s.Id == manualSlot.Id);

            // Drag the unplaced slot between 段落一 (idx 0) and 段落二 (idx 1)
            var moved = vm.MoveOrInsertIllustrationAtVisualIndex(manualSlot.Id, insertBeforeVisualIndex: 1);
            Assert.True(moved);
            Assert.DoesNotContain(vm.UnplacedIllustrationSlots, s => s.Id == manualSlot.Id);
            Assert.False(manualSlot.IsCoverOrFrontispiece); // cleared cleanly since placed after paragraph 1

            var entries = IllustrationPlacementService.ParseEntries(vm.EpisodeBodyText);
            Assert.Equal(4, entries.Count);
            Assert.Equal(manualSlot.Id, entries[1].SlotId);

            // Return to Revision Mode -> all 3 prose paragraph locks must remain intact via LCS realignment!
            vm.ActiveTab = "Revision";
            Assert.Equal(3, vm.CurrentRevisionParagraphs.Count(p => p.IsLocked));
        }
        finally
        {
            vm.ReleaseEventSubscriptions();
        }
    }

    [Fact]
    public void IllustrationsView_StaBindingBothRightTabs_SmokeTest()
    {
        Exception? staException = null;
        var thread = new Thread(() =>
        {
            MainViewModel? vm = null;
            IllustrationsView? view = null;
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

                vm = new MainViewModel(_paths);
                vm.EpisodeBodyText = "導入。\n\n展開。";
                vm.ActiveTab = "Illustrations";
                vm.AddManualIllustrationCommand.Execute(null);

                view = new IllustrationsView { DataContext = vm };
                view.Measure(new Size(1100, 760));
                view.Arrange(new Rect(0, 0, 1100, 760));
                view.UpdateLayout();

                vm.ActiveIllustrationRightTab = "Placement";
                view.UpdateLayout();
            }
            catch (Exception ex)
            {
                staException = ex;
            }
            finally
            {
                if (view is not null) view.DataContext = null;
                vm?.ReleaseEventSubscriptions();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "IllustrationsView STA smoke test timed out.");
        Assert.Null(staException);
    }
}
