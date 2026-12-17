using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AINovelGarden.Infrastructure;
using AINovelGarden.Models;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;
using Microsoft.Web.WebView2.Core;

namespace AINovelGarden.Views;

public partial class PreviewExportView : UserControl
{
    private const string PreviewVirtualHost = "ainovelgarden.preview";

    private bool _webViewInitialized;
    private bool _initializing;
    private PreviewNavigationTarget? _pendingTarget;

    public PreviewExportView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        IsVisibleChanged += OnIsVisibleChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is MainViewModel oldVm)
        {
            oldVm.PreviewTargetUpdated -= OnPreviewTargetUpdated;
            oldVm.PreviewAppearanceChanged -= OnPreviewAppearanceChanged;
        }

        if (e.NewValue is MainViewModel newVm)
        {
            newVm.PreviewTargetUpdated += OnPreviewTargetUpdated;
            newVm.PreviewAppearanceChanged += OnPreviewAppearanceChanged;
            _pendingTarget = newVm.CurrentPreviewTarget;
            if (IsVisible)
            {
                _ = EnsureInitializedAndRenderAsync(newVm);
            }
        }
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible && DataContext is MainViewModel vm)
        {
            if (vm.CurrentPreviewTarget is null)
            {
                vm.RefreshPreview();
            }
            else
            {
                _pendingTarget = vm.CurrentPreviewTarget;
                _ = EnsureInitializedAndRenderAsync(vm);
            }
        }
    }

    private void OnPreviewTargetUpdated(object? sender, PreviewNavigationTarget target)
    {
        _pendingTarget = target;
        if (_webViewInitialized && PreviewWebView.CoreWebView2 is not null)
        {
            NavigateToTargetSafely(target);
        }
        else if (IsVisible && DataContext is MainViewModel vm)
        {
            _ = EnsureInitializedAndRenderAsync(vm);
        }
    }

    private void OnPreviewAppearanceChanged(object? sender, PreviewAppearanceState appearance)
    {
        if (_webViewInitialized && PreviewWebView.CoreWebView2 is not null)
        {
            _ = PushAppearanceToWebViewAsync(appearance);
        }
    }

    private async Task EnsureInitializedAndRenderAsync(MainViewModel vm)
    {
        if (_webViewInitialized && PreviewWebView.CoreWebView2 is not null)
        {
            var target = _pendingTarget ?? vm.CurrentPreviewTarget;
            if (target is not null)
            {
                NavigateToTargetSafely(target);
            }
            return;
        }

        if (_initializing) return;
        _initializing = true;

        try
        {
            var env = await WebView2EnvironmentProvider.GetOrCreateAsync(vm.Paths.WebView2UserDataDirectory);
            await PreviewWebView.EnsureCoreWebView2Async(env);

            if (PreviewWebView.CoreWebView2 is null)
            {
                ShowFallback(LocalizationService.Instance.Get("Preview.WebViewInitIncomplete"));
                return;
            }

            // Disable browser-level Ctrl+Wheel zoom so our JS CSS font-size zoom takes full clean control
            PreviewWebView.CoreWebView2.Settings.IsZoomControlEnabled = false;
            PreviewWebView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
            PreviewWebView.CoreWebView2.NavigationCompleted += async (_, _) =>
            {
                if (DataContext is MainViewModel currentVm)
                {
                    await PushAppearanceToWebViewAsync(currentVm.GetCurrentPreviewAppearance());
                }
            };

            PreviewWebView.CoreWebView2.ProcessFailed += (_, args) =>
            {
                Dispatcher.Invoke(() =>
                {
                    ShowFallback(LocalizationService.Instance.Format("Preview.WebViewProcessFailed", args.ProcessFailedKind));
                });
            };

            _webViewInitialized = true;
            FallbackNotice.Visibility = Visibility.Collapsed;

            var target = _pendingTarget ?? vm.CurrentPreviewTarget;
            if (target is not null)
            {
                NavigateToTargetSafely(target);
            }
        }
        catch (Exception ex)
        {
            ShowFallback(LocalizationService.Instance.Format("Preview.WebViewInitFailed", ex.Message));
        }
        finally
        {
            _initializing = false;
        }
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;

        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("type", out var typeProp) &&
                string.Equals(typeProp.GetString(), "previewFontSizeChanged", StringComparison.Ordinal) &&
                root.TryGetProperty("size", out var sizeProp) &&
                sizeProp.TryGetDouble(out var size))
            {
                Dispatcher.Invoke(() => vm.SetPreviewFontSizeFromWebView(size));
            }
        }
        catch
        {
            // Ignore malformed messages
        }
    }

    private async Task PushAppearanceToWebViewAsync(PreviewAppearanceState appearance)
    {
        try
        {
            if (PreviewWebView.CoreWebView2 is null) return;
            var cssFont = JsonSerializer.Serialize(ThemeService.ResolvePreviewCssFontFamily(appearance.FontKind));
            var fontSize = appearance.FontSize.ToString("0.#", CultureInfo.InvariantCulture);
            var isDark = appearance.IsDark ? "true" : "false";
            var hIndent = appearance.HorizontalIndentFirstChar ? "true" : "false";
            var hDialogue = appearance.HorizontalIndentDialogue ? "true" : "false";
            var vIndent = appearance.VerticalIndentFirstChar ? "true" : "false";
            var vDialogue = appearance.VerticalIndentDialogue ? "true" : "false";
            await PreviewWebView.CoreWebView2.ExecuteScriptAsync(
                $"if (window.ainovelApplyAppearance) window.ainovelApplyAppearance({cssFont}, {fontSize}, {isDark}, {hIndent}, {hDialogue}, {vIndent}, {vDialogue});");
        }
        catch
        {
            // Ignore if page is mid-navigation
        }
    }

    private void NavigateToTargetSafely(PreviewNavigationTarget target)
    {
        try
        {
            if (PreviewWebView.CoreWebView2 is null)
                return;

            if (!Directory.Exists(target.BaseDirectory) || !File.Exists(target.PreviewHtmlPath))
            {
                ShowFallback(LocalizationService.Instance.Get("Preview.FileNotFound"));
                return;
            }

            FallbackNotice.Visibility = Visibility.Collapsed;
            PreviewWebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                PreviewVirtualHost,
                target.BaseDirectory,
                CoreWebView2HostResourceAccessKind.Allow);

            var fileName = Uri.EscapeDataString(Path.GetFileName(target.PreviewHtmlPath));
            var url = $"https://{PreviewVirtualHost}/{fileName}?v={target.VersionTicks}";
            PreviewWebView.CoreWebView2.Navigate(url);
        }
        catch (Exception ex)
        {
            try
            {
                var fileUri = new Uri(target.PreviewHtmlPath, UriKind.Absolute).AbsoluteUri;
                PreviewWebView.CoreWebView2?.Navigate(fileUri);
            }
            catch
            {
                ShowFallback(LocalizationService.Instance.Format("Preview.NavigationError", ex.Message));
            }
        }
    }

    private void AozoraPreviewTextBox_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && DataContext is MainViewModel vm)
        {
            var step = ConsultationInputHelper.ComputeZoomStep(e.Delta);
            if (step != 0)
            {
                vm.AdjustConsultationFontSize(step);
                e.Handled = true;
            }
        }
    }

    private void ShowFallback(string message)
    {
        FallbackNoticeText.Text = message;
        FallbackNotice.Visibility = Visibility.Visible;
    }
}
