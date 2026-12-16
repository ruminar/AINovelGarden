using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using AINovelGarden.Infrastructure;
using AINovelGarden.Models;
using AINovelGarden.Services;
using Xunit;

namespace AINovelGarden.Tests;

public class SplitPanelGridTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DragSavesPanelWidthAndPreservesItWhenTheWindowShrinks(bool panelOnRight)
    {
        RunOnSta(() =>
        {
            var widths = new PanelWidths();
            var (grid, panel, main, splitter) = CreateGrid(widths, panelOnRight);

            Layout(grid, 850);
            Assert.Equal(320, panel.ActualWidth);
            Assert.Null(widths.EditorAiPane);

            Drag(splitter, panelOnRight ? -95 : 95);
            Layout(grid, 850);
            Assert.Equal(415, panel.ActualWidth);
            Assert.Equal(415d, widths.EditorAiPane);
            Assert.Null(widths.NovelExplorer);

            var (restoredGrid, restoredPanel, restoredMain, _) = CreateGrid(widths, panelOnRight);
            Layout(restoredGrid, 700);
            Assert.Equal(298, restoredPanel.ActualWidth);
            Assert.Equal(390, restoredMain.ActualWidth);
            Layout(restoredGrid, 850);
            Assert.Equal(415, restoredPanel.ActualWidth);

            Layout(grid, 700);
            Assert.Equal(298, panel.ActualWidth);
            Assert.Equal(390, main.ActualWidth);
            Assert.Equal(415d, widths.EditorAiPane);

            Layout(grid, 850);
            Assert.Equal(415, panel.ActualWidth);

            Drag(splitter, panelOnRight ? 500 : -500);
            Layout(grid, 850);
            Assert.Equal(260, panel.ActualWidth);
            Assert.Equal(260d, widths.EditorAiPane);
        });
    }

    [Fact]
    public void SavedPanelWidthsRoundTripIndependentlyAndOlderSettingsKeepDefaults()
    {
        var root = Directory.CreateTempSubdirectory("AINovelGardenWidths_");
        var paths = new PortablePathService(root.FullName);
        try
        {
            File.WriteAllText(paths.SettingsFilePath, """{"SchemaVersion":1,"CheckUpdatesOnStartup":false}""");
            var repository = new WorkspaceRepository(paths);
            var settings = repository.LoadSettings();
            Assert.Null(settings.PanelWidths.NovelExplorer);
            Assert.Null(settings.PanelWidths.EditorAiPane);

            settings.PanelWidths.NovelExplorer = 285;
            settings.PanelWidths.EditorAiPane = 420;
            settings.PanelWidths.PreviewExportPane = 350;
            repository.SaveSettings(settings);

            var loaded = repository.LoadSettings();
            Assert.False(loaded.CheckUpdatesOnStartup);
            Assert.Equal(285d, loaded.PanelWidths.NovelExplorer);
            Assert.Equal(420d, loaded.PanelWidths.EditorAiPane);
            Assert.Equal(350d, loaded.PanelWidths.PreviewExportPane);
            Assert.Null(loaded.PanelWidths.BibleCharactersList);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static (SplitPanelGrid Grid, ColumnDefinition Panel, ColumnDefinition Main, GridSplitter Splitter)
        CreateGrid(PanelWidths widths, bool panelOnRight)
    {
        var grid = new SplitPanelGrid { PanelOnRight = panelOnRight, DataContext = widths };
        var panel = new ColumnDefinition { Width = new GridLength(320), MinWidth = 260 };
        var main = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 390 };
        grid.ColumnDefinitions.Add(panelOnRight ? main : panel);
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        grid.ColumnDefinitions.Add(panelOnRight ? panel : main);
        grid.SetBinding(SplitPanelGrid.PanelWidthProperty, new Binding(nameof(PanelWidths.EditorAiPane)));

        var splitter = new GridSplitter
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            ResizeDirection = GridResizeDirection.Columns,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext
        };
        Grid.SetColumn(splitter, 1);
        grid.Children.Add(splitter);

        return (grid, panel, main, splitter);
    }

    private static void Layout(Grid grid, double width)
    {
        grid.Measure(new Size(width, 300));
        grid.Arrange(new Rect(0, 0, width, 300));
    }

    private static void Drag(GridSplitter splitter, double horizontalChange)
    {
        splitter.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
        splitter.RaiseEvent(new DragDeltaEventArgs(horizontalChange, 0) { RoutedEvent = Thumb.DragDeltaEvent });
        splitter.RaiseEvent(new DragCompletedEventArgs(horizontalChange, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
    }

    private static void RunOnSta(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }
}
