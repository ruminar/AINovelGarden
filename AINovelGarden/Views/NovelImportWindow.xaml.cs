using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AINovelGarden.Infrastructure;
using AINovelGarden.Models;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;
using Microsoft.Win32;

namespace AINovelGarden.Views;

public sealed class ImportChoiceOption<T>
{
    public T Value { get; }
    public string DisplayName { get; }

    public ImportChoiceOption(T value, string displayName)
    {
        Value = value;
        DisplayName = displayName;
    }
}

public sealed class ImportDestinationKindOption
{
    public ImportDestinationKind Kind { get; }
    public string DisplayName { get; }

    public ImportDestinationKindOption(ImportDestinationKind kind, string displayName)
    {
        Kind = kind;
        DisplayName = displayName;
    }
}

public sealed class ImportChapterTargetOption
{
    public string? ChapterId { get; } // null = auto/by-title in novel; "" = uncategorized; non-empty = specific chapter
    public bool IsUncategorized { get; }
    public string DisplayTitle { get; }

    public ImportChapterTargetOption(string? chapterId, bool isUncategorized, string displayTitle)
    {
        ChapterId = chapterId;
        IsUncategorized = isUncategorized;
        DisplayTitle = displayTitle;
    }
}

public sealed class ImportedEpisodeDraftItemViewModel : ObservableObject
{
    public ImportedEpisodeDraft Model { get; }
    private int _index;

    public ImportedEpisodeDraftItemViewModel(ImportedEpisodeDraft model, int index)
    {
        Model = model;
        _index = index;
    }

    public int Index
    {
        get => _index;
        set
        {
            if (SetProperty(ref _index, value))
            {
                OnPropertyChanged(nameof(IndexBadge));
            }
        }
    }

    public string IndexBadge => $"#{Index + 1}";

    public bool IsIncluded
    {
        get => Model.IsIncluded;
        set
        {
            if (Model.IsIncluded != value)
            {
                Model.IsIncluded = value;
                OnPropertyChanged();
            }
        }
    }

    public string ChapterTitle
    {
        get => Model.ChapterTitle;
        set
        {
            if (!string.Equals(Model.ChapterTitle, value, StringComparison.Ordinal))
            {
                Model.ChapterTitle = value ?? string.Empty;
                OnPropertyChanged();
            }
        }
    }

    public string EpisodeTitle
    {
        get => Model.EpisodeTitle;
        set
        {
            if (!string.Equals(Model.EpisodeTitle, value, StringComparison.Ordinal))
            {
                Model.EpisodeTitle = value ?? string.Empty;
                OnPropertyChanged();
            }
        }
    }

    public string MetaSummary
    {
        get
        {
            var loc = LocalizationService.Instance;
            var filePart = string.IsNullOrWhiteSpace(Model.SourceFileName) ? string.Empty : $" · {Model.SourceFileName}";
            return loc.Format("Import.EpisodeMetaFormat", Model.ReadableCharCount, Model.RubyCount, filePart);
        }
    }

    public void RefreshMeta() => OnPropertyChanged(nameof(MetaSummary));
}

public sealed class ImportPreviewLineViewModel
{
    public int LineIndex { get; init; }
    public string LineNumberDisplay => $"{LineIndex + 1}";
    public string Text { get; init; } = string.Empty;
    public FontFamily BodyFontFamily { get; init; } = new("Yu Mincho");
}

public partial class NovelImportWindow : Window
{
    private readonly IReadOnlyList<NovelProject> _availableNovels;
    private readonly FontFamily _bodyFontFamily;
    private readonly ObservableCollection<ImportedEpisodeDraftItemViewModel> _episodeItems = [];
    private readonly ObservableCollection<ImportPreviewLineViewModel> _previewLines = [];
    private List<string> _selectedFilePaths = [];
    private FetchedUrlContent? _fetchedUrlContent;
    private CancellationTokenSource? _fetchCts;
    private bool _isFetchingUrl;
    private bool _isDragOverDropZone;
    private bool _isHoveringDropZone;
    private bool _isInitializing = true;

    public ImportDestinationKind ResultDestinationKind { get; private set; } = ImportDestinationKind.NewNovel;
    public NovelProject? ResultTargetNovel { get; private set; }
    public string? ResultTargetChapterId { get; private set; }
    public string ResultNovelTitle { get; private set; } = string.Empty;
    public string ResultAuthor { get; private set; } = string.Empty;
    public List<ImportedEpisodeDraft> ResultDrafts { get; private set; } = [];
    public bool ResultInitialLockAllParagraphs { get; private set; } = true;

    public NovelImportWindow(
        IReadOnlyList<string> initialFilePaths,
        ImportDestinationContext initialDestination,
        IReadOnlyList<NovelProject> availableNovels,
        FontFamily bodyFontFamily)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeService.ApplyWindowChrome(this);
        Closed += (_, _) =>
        {
            _fetchCts?.Cancel();
            _fetchCts?.Dispose();
            _fetchCts = null;
        };

        _availableNovels = availableNovels;
        _bodyFontFamily = bodyFontFamily;
        _selectedFilePaths = initialFilePaths.Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p)).ToList();

        EpisodesListBox.ItemsSource = _episodeItems;
        PreviewLinesListBox.ItemsSource = _previewLines;

        PopulateComboBoxes(initialDestination);
        _isInitializing = false;

        RebuildPreviewFromFiles();
    }

    private void PopulateComboBoxes(ImportDestinationContext initialDestination)
    {
        var loc = LocalizationService.Instance;

        var destItems = new List<ImportDestinationKindOption>
        {
            new(ImportDestinationKind.NewNovel, loc.Get("Import.Dest.NewNovel"))
        };
        if (_availableNovels.Count > 0)
        {
            destItems.Add(new(ImportDestinationKind.ExistingNovel, loc.Get("Import.Dest.ExistingNovel")));
        }
        destItems.Add(new(ImportDestinationKind.StandaloneEpisodes, loc.Get("Import.Dest.Standalone")));
        DestinationKindComboBox.ItemsSource = destItems;

        TargetNovelComboBox.ItemsSource = _availableNovels;

        // Map initial right-clicked context node to exact initial destination
        var effectiveKind = initialDestination.Kind switch
        {
            ImportDestinationKind.ExistingNovel or ImportDestinationKind.ExistingChapter or ImportDestinationKind.ExistingNovelUncategorized
                when _availableNovels.Count > 0 => ImportDestinationKind.ExistingNovel,
            ImportDestinationKind.StandaloneEpisodes => ImportDestinationKind.StandaloneEpisodes,
            _ => ImportDestinationKind.NewNovel
        };
        DestinationKindComboBox.SelectedValue = effectiveKind;

        if (effectiveKind == ImportDestinationKind.ExistingNovel)
        {
            var matchedNovel = _availableNovels.FirstOrDefault(n => string.Equals(n.Id, initialDestination.TargetNovelId, StringComparison.Ordinal))
                               ?? _availableNovels[0];
            TargetNovelComboBox.SelectedItem = matchedNovel;
            RebuildChapterTargetsForSelectedNovel(
                preferredChapterId: initialDestination.Kind == ImportDestinationKind.ExistingChapter ? initialDestination.TargetChapterId : null,
                preferUncategorized: initialDestination.Kind == ImportDestinationKind.ExistingNovelUncategorized);
        }
        else if (_availableNovels.Count > 0)
        {
            TargetNovelComboBox.SelectedIndex = 0;
            RebuildChapterTargetsForSelectedNovel(preferredChapterId: null, preferUncategorized: false);
        }

        EncodingComboBox.ItemsSource = new List<ImportChoiceOption<ImportEncodingOption>>
        {
            new(ImportEncodingOption.Auto, loc.Get("Import.Encoding.Auto")),
            new(ImportEncodingOption.Utf8, "UTF-8"),
            new(ImportEncodingOption.ShiftJis, "Shift_JIS (CP932)"),
            new(ImportEncodingOption.Utf16Le, "UTF-16 LE"),
            new(ImportEncodingOption.EucJp, "EUC-JP")
        };
        EncodingComboBox.SelectedValue = ImportEncodingOption.Auto;

        FormatComboBox.ItemsSource = new List<ImportChoiceOption<ImportSourceFormat>>
        {
            new(ImportSourceFormat.Auto, loc.Get("Import.Format.Auto")),
            new(ImportSourceFormat.PlainText, loc.Get("Import.Format.PlainText")),
            new(ImportSourceFormat.AozoraBunko, loc.Get("Import.Format.Aozora")),
            new(ImportSourceFormat.Markdown, "Markdown"),
            new(ImportSourceFormat.Html, loc.Get("Import.Format.Html"))
        };
        FormatComboBox.SelectedValue = ImportSourceFormat.Auto;

        SplitModeComboBox.ItemsSource = new List<ImportChoiceOption<ImportSplitMode>>
        {
            new(ImportSplitMode.AutoChaptersAndEpisodes, loc.Get("Import.Split.AutoChaptersAndEpisodes")),
            new(ImportSplitMode.AutoEpisodesSingleChapter, loc.Get("Import.Split.AutoEpisodesOnly")),
            new(ImportSplitMode.SingleEpisodeNoSplit, loc.Get("Import.Split.SingleEpisode")),
            new(ImportSplitMode.CustomDelimiter, loc.Get("Import.Split.CustomDelimiter"))
        };
        SplitModeComboBox.SelectedValue = ImportSplitMode.AutoChaptersAndEpisodes;

        UpdateDestinationPanelsVisibility();
    }

    private void RebuildChapterTargetsForSelectedNovel(string? preferredChapterId, bool preferUncategorized)
    {
        var loc = LocalizationService.Instance;
        var list = new List<ImportChapterTargetOption>
        {
            new(null, false, loc.Get("Import.ChapterTarget.AutoByDetected"))
        };

        if (TargetNovelComboBox.SelectedItem is NovelProject novel)
        {
            foreach (var ch in novel.Chapters.OrderBy(c => c.Order))
            {
                list.Add(new ImportChapterTargetOption(ch.Id, false, ch.DisplayTitle));
            }
        }

        list.Add(new ImportChapterTargetOption(string.Empty, true, loc.Get("Common.Uncategorized")));
        TargetChapterComboBox.ItemsSource = list;

        if (preferUncategorized)
        {
            TargetChapterComboBox.SelectedItem = list.First(x => x.IsUncategorized);
        }
        else if (!string.IsNullOrWhiteSpace(preferredChapterId))
        {
            TargetChapterComboBox.SelectedItem = list.FirstOrDefault(x => string.Equals(x.ChapterId, preferredChapterId, StringComparison.Ordinal))
                                                 ?? list[0];
        }
        else
        {
            TargetChapterComboBox.SelectedIndex = 0;
        }
    }

    private void UpdateDestinationPanelsVisibility()
    {
        var kind = DestinationKindComboBox.SelectedValue is ImportDestinationKind k ? k : ImportDestinationKind.NewNovel;
        NewNovelFieldsPanel.Visibility = kind == ImportDestinationKind.NewNovel ? Visibility.Visible : Visibility.Collapsed;
        ExistingNovelFieldsPanel.Visibility = kind == ImportDestinationKind.ExistingNovel ? Visibility.Visible : Visibility.Collapsed;
        StandaloneHintText.Visibility = kind == ImportDestinationKind.StandaloneEpisodes ? Visibility.Visible : Visibility.Collapsed;
    }

    private NovelImportOptions CollectCurrentOptions() => new()
    {
        EncodingOption = EncodingComboBox.SelectedValue is ImportEncodingOption enc ? enc : ImportEncodingOption.Auto,
        FormatOption = FormatComboBox.SelectedValue is ImportSourceFormat fmt ? fmt : ImportSourceFormat.Auto,
        SplitMode = SplitModeComboBox.SelectedValue is ImportSplitMode sm ? sm : ImportSplitMode.AutoChaptersAndEpisodes,
        CustomDelimiter = CustomDelimiterTextBox.Text ?? string.Empty,
        UseRegexDelimiter = UseRegexCheckBox.IsChecked == true,
        StripAozoraHeaderAndFooter = StripAozoraHeaderFooterCheckBox.IsChecked == true,
        CleanAozoraLayoutNotes = CleanAozoraNotesCheckBox.IsChecked == true,
        InitialLockAllParagraphs = InitialLockAllParagraphsCheckBox.IsChecked == true
    };

    private void RebuildPreviewFromFiles()
    {
        var loc = LocalizationService.Instance;
        _episodeItems.Clear();
        _previewLines.Clear();
        WarningBannerText.Visibility = Visibility.Collapsed;

        var options = CollectCurrentOptions();
        var hasUrlSource = _fetchedUrlContent is not null;
        var initialIsMulti = !hasUrlSource && _selectedFilePaths.Count > 1;
        SingleFileSplitPanel.Visibility = initialIsMulti ? Visibility.Collapsed : Visibility.Visible;
        MultiFileBadge.Visibility = initialIsMulti ? Visibility.Visible : Visibility.Collapsed;
        CustomDelimiterPanel.Visibility = !initialIsMulti && options.SplitMode == ImportSplitMode.CustomDelimiter
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (!hasUrlSource && _selectedFilePaths.Count == 0)
        {
            SourceFilesSummaryText.Text = loc.Get("Import.DropZone.SubHint");
            SourceFilesSummaryText.FontWeight = FontWeights.Normal;
            DetectedInfoBadge.Visibility = Visibility.Collapsed;
            UpdateSummaryAndButtons();
            return;
        }

        SourceFilesSummaryText.FontWeight = FontWeights.SemiBold;
        SourceFilesSummaryText.Text = hasUrlSource
            ? _fetchedUrlContent!.FinalUrl
            : initialIsMulti
                ? loc.Format("Import.MultiFilesSummary", _selectedFilePaths.Count, Path.GetFileName(_selectedFilePaths[0]))
                : Path.GetFileName(_selectedFilePaths[0]);

        try
        {
            var preview = hasUrlSource
                ? NovelImportService.ParseBytes(
                    _fetchedUrlContent!.RawBytes,
                    _fetchedUrlContent.SuggestedFileName,
                    options,
                    _fetchedUrlContent.HttpCharset,
                    _fetchedUrlContent.FinalUrl)
                : NovelImportService.BuildPreview(_selectedFilePaths, options);

            // Reflect actual single-vs-multi state (e.g. a 1-entry ZIP supports full single-file splitting; a multi-entry ZIP uses multi-file mode)
            var effectiveMulti = preview.IsMultiFileMode;
            SingleFileSplitPanel.Visibility = effectiveMulti ? Visibility.Collapsed : Visibility.Visible;
            MultiFileBadge.Visibility = effectiveMulti ? Visibility.Visible : Visibility.Collapsed;
            CustomDelimiterPanel.Visibility = !effectiveMulti && options.SplitMode == ImportSplitMode.CustomDelimiter
                ? Visibility.Visible
                : Visibility.Collapsed;

            var formatName = preview.DetectedFormat switch
            {
                ImportSourceFormat.AozoraBunko => loc.Get("Import.Format.Aozora"),
                ImportSourceFormat.Markdown => "Markdown",
                ImportSourceFormat.Html => loc.Get("Import.Format.Html"),
                _ => loc.Get("Import.Format.PlainText")
            };
            DetectedInfoText.Text = $"{preview.DetectedEncodingName} · {formatName}";
            DetectedInfoBadge.Visibility = Visibility.Visible;

            NovelTitleTextBox.Text = preview.ExtractedTitle;
            NovelAuthorTextBox.Text = preview.ExtractedAuthor;

            for (var i = 0; i < preview.Episodes.Count; i++)
            {
                _episodeItems.Add(new ImportedEpisodeDraftItemViewModel(preview.Episodes[i], i));
            }

            if (preview.Warnings.Count > 0)
            {
                WarningBannerText.Text = string.Join(" / ", preview.Warnings);
                WarningBannerText.Visibility = Visibility.Visible;
            }

            if (_episodeItems.Count > 0)
            {
                EpisodesListBox.SelectedIndex = 0;
            }
        }
        catch (Exception ex)
        {
            WarningBannerText.Text = ex.Message;
            WarningBannerText.Visibility = Visibility.Visible;
        }

        UpdateSummaryAndButtons();
    }

    private void UpdateSummaryAndButtons()
    {
        var loc = LocalizationService.Instance;
        var included = _episodeItems.Where(e => e.IsIncluded).ToList();
        var totalChars = included.Sum(e => e.Model.ReadableCharCount);
        var totalRuby = included.Sum(e => e.Model.RubyCount);

        ImportSummaryStatsText.Text = loc.Format(
            "Import.SummaryStatsFormat",
            included.Count,
            _episodeItems.Count,
            totalChars,
            totalRuby);

        ExecuteImportButton.IsEnabled = !_isFetchingUrl && included.Count > 0;
        MergeWithPrevButton.IsEnabled = !_isFetchingUrl && EpisodesListBox.SelectedIndex > 0;
        SourceDropZone.IsEnabled = !_isFetchingUrl;
        SourceDropZone.Opacity = _isFetchingUrl ? 0.65 : 1.0;
        FetchUrlButton.IsEnabled = !_isFetchingUrl;
        SourceUrlTextBox.IsEnabled = !_isFetchingUrl;
        UpdateDropZoneVisualState();
    }

    private void RefreshSelectedEpisodePreview()
    {
        _previewLines.Clear();
        SplitAtSelectedLineButton.IsEnabled = false;

        if (EpisodesListBox.SelectedItem is not ImportedEpisodeDraftItemViewModel selected)
        {
            PreviewEpisodeHeaderText.Text = string.Empty;
            return;
        }

        PreviewEpisodeHeaderText.Text = $"{selected.IndexBadge}  {selected.EpisodeTitle}";
        var lines = ParagraphLockDocument.NormalizeLineEndings(selected.Model.BodyText).Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            _previewLines.Add(new ImportPreviewLineViewModel
            {
                LineIndex = i,
                Text = lines[i],
                BodyFontFamily = _bodyFontFamily
            });
        }
    }

    private void OpenFilePickerDialog()
    {
        if (_isFetchingUrl) return;
        var loc = LocalizationService.Instance;
        var dlg = new OpenFileDialog
        {
            Title = loc.Get("Import.FileDialog.Title"),
            Filter = loc.Get("Import.FileDialog.Filter"),
            Multiselect = true
        };
        if (dlg.ShowDialog(this) == true && dlg.FileNames.Length > 0)
        {
            ApplyDroppedOrSelectedFiles(dlg.FileNames);
        }
    }

    private void ApplyDroppedOrSelectedFiles(IReadOnlyList<string> filePaths)
    {
        var validFiles = filePaths.Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p)).ToList();
        if (validFiles.Count == 0) return;

        _fetchedUrlContent = null;
        _selectedFilePaths = validFiles;
        RebuildPreviewFromFiles();
    }

    private void UpdateDropZoneVisualState()
    {
        var loc = LocalizationService.Instance;
        if (_isDragOverDropZone)
        {
            SourceDropZone.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
            SourceDropZoneOutline.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "AccentBrush");
            SourceDropZoneOutline.StrokeThickness = 2.4;
            SourceDropZoneOutline.StrokeDashArray = null;
            DropZoneHeadlineText.Text = loc.Get("Import.DropZone.ActiveHeadline");
        }
        else if (_isHoveringDropZone && !_isFetchingUrl)
        {
            SourceDropZone.SetResourceReference(Border.BackgroundProperty, "HoverBgBrush");
            SourceDropZoneOutline.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "AccentBrush");
            SourceDropZoneOutline.StrokeThickness = 1.8;
            SourceDropZoneOutline.StrokeDashArray = new DoubleCollection { 5, 3 };
            DropZoneHeadlineText.Text = loc.Get("Import.DropZone.Headline");
        }
        else
        {
            SourceDropZone.SetResourceReference(Border.BackgroundProperty, "SurfaceSubtleBrush");
            SourceDropZoneOutline.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "TreeSelectedBorderBrush");
            SourceDropZoneOutline.StrokeThickness = 1.8;
            SourceDropZoneOutline.StrokeDashArray = new DoubleCollection { 5, 3 };
            DropZoneHeadlineText.Text = loc.Get("Import.DropZone.Headline");
        }
    }

    private void SourceDropZone_MouseEnter(object sender, MouseEventArgs e)
    {
        _isHoveringDropZone = true;
        UpdateDropZoneVisualState();
    }

    private void SourceDropZone_MouseLeave(object sender, MouseEventArgs e)
    {
        _isHoveringDropZone = false;
        UpdateDropZoneVisualState();
    }

    private void SourceDropZone_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        OpenFilePickerDialog();
    }

    private void SourceDropZone_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space)
        {
            e.Handled = true;
            OpenFilePickerDialog();
        }
    }

    private void SourceDropZone_DragEnter(object sender, DragEventArgs e)
    {
        HandleSourceDragOver(e);
    }

    private void SourceDropZone_DragOver(object sender, DragEventArgs e)
    {
        HandleSourceDragOver(e);
    }

    private void SourceDropZone_DragLeave(object sender, DragEventArgs e)
    {
        _isDragOverDropZone = false;
        UpdateDropZoneVisualState();
    }

    private void HandleSourceDragOver(DragEventArgs e)
    {
        if (_isFetchingUrl)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var canDrop = TryExtractDroppedSource(e.Data, out _, out _);
        e.Effects = canDrop ? DragDropEffects.Copy : DragDropEffects.None;
        _isDragOverDropZone = canDrop;
        UpdateDropZoneVisualState();
        e.Handled = true;
    }

    private void SourceDropZone_Drop(object sender, DragEventArgs e)
    {
        _isDragOverDropZone = false;
        UpdateDropZoneVisualState();
        e.Handled = true;

        if (_isFetchingUrl) return;

        if (!TryExtractDroppedSource(e.Data, out var droppedFiles, out var droppedUrl))
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(droppedUrl))
        {
            SourceUrlTextBox.Text = droppedUrl;
            _ = FetchUrlAsync();
        }
        else if (droppedFiles.Count > 0)
        {
            ApplyDroppedOrSelectedFiles(droppedFiles);
        }
    }

    /// <summary>
    /// Extracts either local file paths (single/multi) or a browser-dragged HTTP/HTTPS URL
    /// (supporting FileDrop, .url shortcuts, UniformResourceLocatorW, UniformResourceLocator, UnicodeText, Text).
    /// </summary>
    internal static bool TryExtractDroppedSource(
        IDataObject? data,
        out List<string> filePaths,
        out string? url)
    {
        filePaths = [];
        url = null;
        if (data is null) return false;

        // 1. Local file drop (single / multi-file, plus Windows .url shortcut handling)
        if (data.GetDataPresent(DataFormats.FileDrop))
        {
            if (data.GetData(DataFormats.FileDrop) is string[] rawPaths && rawPaths.Length > 0)
            {
                var existingFiles = rawPaths
                    .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
                    .ToList();

                if (existingFiles.Count == 1 &&
                    NovelHtmlImportParser.TryExtractUrlFromInternetShortcutFile(existingFiles[0], out var shortcutUrl))
                {
                    url = shortcutUrl;
                    return true;
                }

                if (existingFiles.Count > 0)
                {
                    filePaths = existingFiles;
                    return true;
                }
            }
        }

        // 2. Browser URL drag formats: UniformResourceLocatorW (UTF-16LE), UniformResourceLocator (ANSI/UTF-8)
        if (TryReadStreamOrStringFormat(data, "UniformResourceLocatorW", Encoding.Unicode, out var wideUrlRaw) &&
            NovelHtmlImportParser.TryExtractHttpUrlFromDropText(wideUrlRaw, out var wideUrl))
        {
            url = wideUrl;
            return true;
        }

        if (TryReadStreamOrStringFormat(data, "UniformResourceLocator", Encoding.UTF8, out var narrowUrlRaw) &&
            NovelHtmlImportParser.TryExtractHttpUrlFromDropText(narrowUrlRaw, out var narrowUrl))
        {
            url = narrowUrl;
            return true;
        }

        // 3. Plain UnicodeText / Text URL dragged from browser address bar, link, or tab
        if (TryReadStreamOrStringFormat(data, DataFormats.UnicodeText, Encoding.UTF8, out var uniText) &&
            NovelHtmlImportParser.TryExtractHttpUrlFromDropText(uniText, out var uniUrl))
        {
            url = uniUrl;
            return true;
        }

        if (TryReadStreamOrStringFormat(data, DataFormats.Text, Encoding.UTF8, out var plainText) &&
            NovelHtmlImportParser.TryExtractHttpUrlFromDropText(plainText, out var plainUrl))
        {
            url = plainUrl;
            return true;
        }

        return false;
    }

    private static bool TryReadStreamOrStringFormat(IDataObject data, string format, Encoding streamEncoding, out string text)
    {
        text = string.Empty;
        try
        {
            if (!data.GetDataPresent(format)) return false;
            var obj = data.GetData(format);
            if (obj is string s)
            {
                text = s;
                return !string.IsNullOrWhiteSpace(s);
            }
            if (obj is MemoryStream ms)
            {
                var bytes = ms.ToArray();
                text = streamEncoding.GetString(bytes).TrimEnd('\0');
                return !string.IsNullOrWhiteSpace(text);
            }
        }
        catch
        {
            // Ignore malformed clipboard/drop payload
        }
        return false;
    }

    private void SourceUrlTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !_isFetchingUrl)
        {
            e.Handled = true;
            _ = FetchUrlAsync();
        }
    }

    private void FetchUrlButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isFetchingUrl)
        {
            _ = FetchUrlAsync();
        }
    }

    private async Task FetchUrlAsync()
    {
        var loc = LocalizationService.Instance;
        var url = SourceUrlTextBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(url))
        {
            WarningBannerText.Text = loc.Get("Import.Error.InvalidUrl");
            WarningBannerText.Visibility = Visibility.Visible;
            return;
        }

        _fetchCts?.Cancel();
        _fetchCts?.Dispose();
        _fetchCts = new CancellationTokenSource();
        var ct = _fetchCts.Token;

        _isFetchingUrl = true;
        WarningBannerText.Visibility = Visibility.Collapsed;
        SourceFilesSummaryText.Text = loc.Get("Import.Status.FetchingUrl");
        DetectedInfoBadge.Visibility = Visibility.Collapsed;
        UpdateSummaryAndButtons();

        try
        {
            var fetched = await NovelHtmlImportParser.FetchUrlStaticAsync(url, ct);
            _fetchedUrlContent = fetched;
            _selectedFilePaths.Clear();
            SourceUrlTextBox.Text = fetched.FinalUrl;
            RebuildPreviewFromFiles();
        }
        catch (OperationCanceledException)
        {
            // Window closed or superseded
        }
        catch (Exception ex)
        {
            WarningBannerText.Text = loc.Format("Import.Error.UrlFetchFailed", ex.Message);
            WarningBannerText.Visibility = Visibility.Visible;
            if (_fetchedUrlContent is null && _selectedFilePaths.Count == 0)
            {
                SourceFilesSummaryText.Text = loc.Get("Import.DropZone.SubHint");
                SourceFilesSummaryText.FontWeight = FontWeights.Normal;
            }
        }
        finally
        {
            _isFetchingUrl = false;
            UpdateSummaryAndButtons();
        }
    }

    private void DestinationKindComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        UpdateDestinationPanelsVisibility();
    }

    private void TargetNovelComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        RebuildChapterTargetsForSelectedNovel(preferredChapterId: null, preferUncategorized: false);
    }

    private void TargetChapterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Selection consumed on execute
    }

    private void ParseOptionChanged(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        RebuildPreviewFromFiles();
    }

    private void ReparseButton_Click(object sender, RoutedEventArgs e)
    {
        RebuildPreviewFromFiles();
    }

    private void SelectAllButton_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _episodeItems) item.IsIncluded = true;
        UpdateSummaryAndButtons();
    }

    private void DeselectAllButton_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _episodeItems) item.IsIncluded = false;
        UpdateSummaryAndButtons();
    }

    private void EpisodeIncludeCheckChanged(object sender, RoutedEventArgs e)
    {
        UpdateSummaryAndButtons();
    }

    private void EpisodesListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        RefreshSelectedEpisodePreview();
        UpdateSummaryAndButtons();
    }

    private void PreviewLinesListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var idx = PreviewLinesListBox.SelectedIndex;
        SplitAtSelectedLineButton.IsEnabled = idx > 0 && idx < _previewLines.Count;
    }

    private void SplitAtSelectedLineButton_Click(object sender, RoutedEventArgs e)
    {
        var epIdx = EpisodesListBox.SelectedIndex;
        var lineIdx = PreviewLinesListBox.SelectedIndex;
        if (epIdx < 0 || lineIdx <= 0) return;

        var rawList = _episodeItems.Select(x => x.Model).ToList();
        if (!NovelImportService.SplitEpisodeDraftAtLine(rawList, epIdx, lineIdx))
        {
            return;
        }

        _episodeItems.Clear();
        for (var i = 0; i < rawList.Count; i++)
        {
            _episodeItems.Add(new ImportedEpisodeDraftItemViewModel(rawList[i], i));
        }

        EpisodesListBox.SelectedIndex = Math.Min(epIdx + 1, _episodeItems.Count - 1);
        UpdateSummaryAndButtons();
    }

    private void MergeWithPreviousButton_Click(object sender, RoutedEventArgs e)
    {
        var epIdx = EpisodesListBox.SelectedIndex;
        if (epIdx <= 0) return;

        var rawList = _episodeItems.Select(x => x.Model).ToList();
        if (!NovelImportService.MergeEpisodeDraftWithPrevious(rawList, epIdx))
        {
            return;
        }

        _episodeItems.Clear();
        for (var i = 0; i < rawList.Count; i++)
        {
            _episodeItems.Add(new ImportedEpisodeDraftItemViewModel(rawList[i], i));
        }

        EpisodesListBox.SelectedIndex = epIdx - 1;
        UpdateSummaryAndButtons();
    }

    private void ExecuteImportButton_Click(object sender, RoutedEventArgs e)
    {
        var baseDest = DestinationKindComboBox.SelectedValue is ImportDestinationKind k ? k : ImportDestinationKind.NewNovel;
        if (baseDest == ImportDestinationKind.ExistingNovel)
        {
            ResultTargetNovel = TargetNovelComboBox.SelectedItem as NovelProject;
            var chTarget = TargetChapterComboBox.SelectedItem as ImportChapterTargetOption;
            if (chTarget is { IsUncategorized: true })
            {
                ResultDestinationKind = ImportDestinationKind.ExistingNovelUncategorized;
                ResultTargetChapterId = string.Empty;
            }
            else if (!string.IsNullOrWhiteSpace(chTarget?.ChapterId))
            {
                ResultDestinationKind = ImportDestinationKind.ExistingChapter;
                ResultTargetChapterId = chTarget.ChapterId;
            }
            else
            {
                ResultDestinationKind = ImportDestinationKind.ExistingNovel;
                ResultTargetChapterId = null;
            }
        }
        else
        {
            ResultDestinationKind = baseDest;
            ResultTargetNovel = null;
            ResultTargetChapterId = null;
        }

        ResultNovelTitle = NovelTitleTextBox.Text?.Trim() ?? string.Empty;
        ResultAuthor = NovelAuthorTextBox.Text?.Trim() ?? string.Empty;
        ResultDrafts = _episodeItems.Select(x => x.Model).ToList();
        ResultInitialLockAllParagraphs = InitialLockAllParagraphsCheckBox.IsChecked == true;

        DialogResult = true;
        Close();
    }
}
