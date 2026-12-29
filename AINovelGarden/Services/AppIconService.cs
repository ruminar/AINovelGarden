using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AINovelGarden.Services;

/// <summary>
/// Manages the portable application icon (app.ico placed next to AINovelGarden.exe).
/// - On first launch, seeds the default embedded app.ico to &lt;PortableRoot&gt;\app.ico ONLY if absent.
/// - Never overwrites an existing app.ico, so user-customized icons survive all auto-updates.
/// - Loads app.ico into memory (never locking the file on disk) and falls back cleanly to the
///   embedded default icon if app.ico is missing or corrupted.
/// </summary>
public static class AppIconService
{
    public const string IconFileName = "app.ico";
    private const string EmbeddedResourceName = "AINovelGarden.Assets.app.ico";

    private static ImageSource? _cachedIcon;

    public static ImageSource? CurrentIcon => _cachedIcon;

    public static string GetPortableIconPath(string portableRootDirectory) =>
        Path.Combine(portableRootDirectory, IconFileName);

    /// <summary>
    /// Extracts the built-in default app.ico bytes from the assembly's embedded resources.
    /// </summary>
    public static byte[]? ReadEmbeddedDefaultIconBytes()
    {
        var asm = typeof(AppIconService).Assembly;
        using var stream = asm.GetManifestResourceStream(EmbeddedResourceName);
        if (stream is null) return null;
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>
    /// Seeds &lt;PortableRoot&gt;\app.ico with the default icon ONLY if the file does not already exist.
    /// Existing files (including user-customized icons) are strictly preserved.
    /// </summary>
    public static bool EnsureDefaultAppIconFile(string portableRootDirectory, bool readOnly = false)
    {
        if (readOnly || string.IsNullOrWhiteSpace(portableRootDirectory))
        {
            return false;
        }

        try
        {
            var targetPath = GetPortableIconPath(portableRootDirectory);
            if (File.Exists(targetPath) || Directory.Exists(targetPath))
            {
                return false;
            }

            var bytes = ReadEmbeddedDefaultIconBytes();
            if (bytes is not { Length: > 0 })
            {
                return false;
            }

            Directory.CreateDirectory(portableRootDirectory);
            var tmpPath = Path.Combine(portableRootDirectory, $".app.ico.{Guid.NewGuid():N}.tmp");
            try
            {
                File.WriteAllBytes(tmpPath, bytes);
                File.Move(tmpPath, targetPath, overwrite: false);
                return true;
            }
            catch (IOException)
            {
                // Race condition or already created by another process
                return false;
            }
            finally
            {
                try
                {
                    if (File.Exists(tmpPath)) File.Delete(tmpPath);
                }
                catch
                {
                    // Ignore cleanup errors
                }
            }
        }
        catch
        {
            // Never block startup if portable root is read-only
            return false;
        }
    }

    /// <summary>
    /// Loads the effective window/taskbar icon from &lt;PortableRoot&gt;\app.ico (if present and valid),
    /// falling back to the embedded default icon. Reads entirely via MemoryStream so app.ico is never locked.
    /// </summary>
    public static ImageSource? LoadEffectiveIcon(string portableRootDirectory)
    {
        if (!string.IsNullOrWhiteSpace(portableRootDirectory))
        {
            var externalPath = GetPortableIconPath(portableRootDirectory);
            if (File.Exists(externalPath))
            {
                try
                {
                    var externalBytes = File.ReadAllBytes(externalPath);
                    var decoded = DecodeIconBytes(externalBytes);
                    if (decoded is not null)
                    {
                        return decoded;
                    }
                }
                catch
                {
                    // Fall back to embedded default icon if user's file is invalid or unreadable
                }
            }
        }

        var embedded = ReadEmbeddedDefaultIconBytes();
        return embedded is { Length: > 0 } ? DecodeIconBytes(embedded) : null;
    }

    public static void Initialize(string portableRootDirectory, bool readOnly = false)
    {
        EnsureDefaultAppIconFile(portableRootDirectory, readOnly);
        _cachedIcon = LoadEffectiveIcon(portableRootDirectory);
    }

    public static void ApplyToWindow(Window? window)
    {
        if (window is null || _cachedIcon is null) return;
        if (window.Icon is null)
        {
            window.Icon = _cachedIcon;
        }
    }

    private static ImageSource? DecodeIconBytes(byte[] bytes)
    {
        if (bytes.Length == 0) return null;
        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            var decoder = BitmapDecoder.Create(
                ms,
                BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);

            if (decoder.Frames.Count == 0) return null;

            // Choose the highest-resolution frame (best for crisp taskbar & titlebar scaling)
            var bestFrame = decoder.Frames
                .OrderByDescending(f => f.PixelWidth * f.PixelHeight)
                .First();
            bestFrame.Freeze();
            return bestFrame;
        }
        catch
        {
            return null;
        }
    }
}
