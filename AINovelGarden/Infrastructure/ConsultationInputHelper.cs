using System.Windows.Input;

namespace AINovelGarden.Infrastructure;

/// <summary>
/// Pure helper for determining whether a key event in the AI consultation input box should send the message,
/// safely ignoring standalone Enter (newline), IME conversion confirmation keys, and in-flight requests.
/// </summary>
public static class ConsultationInputHelper
{
    public static bool ShouldSendOnPreviewKeyDown(
        Key key,
        ModifierKeys modifiers,
        bool isImeComposing,
        bool isSendingOrBusy,
        string? inputText)
    {
        if (isImeComposing || isSendingOrBusy)
        {
            return false;
        }

        if (key == Key.ImeProcessed)
        {
            return false;
        }

        if (key is not (Key.Return or Key.Enter))
        {
            return false;
        }

        if (modifiers != ModifierKeys.Control)
        {
            return false;
        }

        return !string.IsNullOrWhiteSpace(inputText);
    }

    public static double ComputeZoomStep(int wheelDelta, double step = 1.0)
    {
        if (wheelDelta == 0) return 0;
        return wheelDelta > 0 ? step : -step;
    }
}
