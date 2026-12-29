using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AINovelGarden.Services;

public sealed class ClipboardImagePayload
{
    public List<string> FilePaths { get; init; } = [];
    public byte[]? PngBytes { get; init; }
    public string FileExtension { get; init; } = ".png";
    public bool HasAny => FilePaths.Count > 0 || (PngBytes is { Length: > 0 });
}

/// <summary>
/// Extracts images safely from the Windows clipboard without interfering with text paste:
/// 1) Explorer copied image files (FileDrop)
/// 2) Raw encoded image streams placed by browsers/apps ("PNG", "image/png", "JFIF", "image/jpeg")
/// 3) WPF BitmapSource fallback (CF_DIB / CF_DIBV5) with automatic repair for WPF's notorious
///    all-zero-alpha 32-bit BGRX clipboard bug that otherwise produces invisible transparent PNGs.
/// </summary>
public static class ClipboardImageService
{
    private static readonly HashSet<string> SupportedImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif"
    };

    private static readonly (string Format, string Extension, byte[] Magic)[] EncodedStreamFormats =
    [
        ("PNG", ".png", [0x89, 0x50, 0x4E, 0x47]),
        ("image/png", ".png", [0x89, 0x50, 0x4E, 0x47]),
        ("JFIF", ".jpg", [0xFF, 0xD8, 0xFF]),
        ("image/jpeg", ".jpg", [0xFF, 0xD8, 0xFF])
    ];

    public static bool IsSupportedImageFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var ext = Path.GetExtension(path);
        return !string.IsNullOrWhiteSpace(ext) && SupportedImageExtensions.Contains(ext);
    }

    /// <summary>
    /// Returns true if the clipboard currently contains image data or copied image files,
    /// and does NOT contain plain text when <paramref name="ignoreIfTextPresent"/> is true
    /// (so Ctrl+V inside a TextBox preserves normal text paste).
    /// </summary>
    public static bool HasPasteableImage(bool ignoreIfTextPresent = false)
    {
        try
        {
            if (ignoreIfTextPresent && Clipboard.ContainsText())
            {
                return false;
            }

            if (Clipboard.ContainsImage())
            {
                return true;
            }

            var dataObj = Clipboard.GetDataObject();
            if (dataObj is not null)
            {
                foreach (var (fmt, _, _) in EncodedStreamFormats)
                {
                    if (dataObj.GetDataPresent(fmt))
                    {
                        return true;
                    }
                }
            }

            if (Clipboard.ContainsFileDropList())
            {
                var files = Clipboard.GetFileDropList();
                for (var i = 0; i < files.Count; i++)
                {
                    var f = files[i];
                    if (!string.IsNullOrWhiteSpace(f) && IsSupportedImageFile(f) && File.Exists(f))
                    {
                        return true;
                    }
                }
            }
        }
        catch
        {
            // Clipboard may be temporarily locked by another process
        }

        return false;
    }

    /// <summary>
    /// Reads image file paths, raw browser PNG/JPEG clipboard streams, or repaired BitmapSource.
    /// Returns null if the clipboard contains no supported image.
    /// </summary>
    public static ClipboardImagePayload? TryReadImageFromClipboard()
    {
        try
        {
            // 1. Copied image files from Explorer
            if (Clipboard.ContainsFileDropList())
            {
                var files = Clipboard.GetFileDropList();
                var validFiles = new List<string>();
                for (var i = 0; i < files.Count; i++)
                {
                    var f = files[i];
                    if (!string.IsNullOrWhiteSpace(f) && IsSupportedImageFile(f) && File.Exists(f))
                    {
                        validFiles.Add(f);
                    }
                }

                if (validFiles.Count > 0)
                {
                    return new ClipboardImagePayload { FilePaths = validFiles };
                }
            }

            // 2. Native encoded PNG/JPEG streams (Chrome, Edge, Firefox, Electron apps)
            // Avoids WPF's CF_DIB zero-alpha bug completely and preserves original lossless data!
            var dataObj = Clipboard.GetDataObject();
            if (dataObj is not null)
            {
                foreach (var (fmt, ext, magic) in EncodedStreamFormats)
                {
                    if (!dataObj.GetDataPresent(fmt)) continue;
                    var rawBytes = ExtractBytes(dataObj.GetData(fmt));
                    if (rawBytes is not null && StartsWithMagic(rawBytes, magic))
                    {
                        return new ClipboardImagePayload
                        {
                            PngBytes = rawBytes,
                            FileExtension = ext
                        };
                    }
                }
            }

            // 3. WPF BitmapSource fallback (Snipping Tool, Paint, CF_DIB / CF_DIBV5)
            // Repair all-zero-alpha Bgra32 buffers so images are never saved completely transparent!
            if (Clipboard.ContainsImage())
            {
                var bitmap = Clipboard.GetImage();
                if (bitmap is not null && bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0)
                {
                    var pngBytes = EncodeBitmapToPngSafely(bitmap);
                    if (pngBytes.Length > 0)
                    {
                        return new ClipboardImagePayload
                        {
                            PngBytes = pngBytes,
                            FileExtension = ".png"
                        };
                    }
                }
            }
        }
        catch
        {
            // Clipboard temporarily unavailable
        }

        return null;
    }

    /// <summary>
    /// Encodes a WPF BitmapSource to PNG bytes while detecting and repairing the classic WPF
    /// CF_DIB 32-bit zero-alpha bug (where BGRX clipboard images decode with alpha=0 everywhere,
    /// rendering completely invisible).
    /// </summary>
    public static byte[] EncodeBitmapToPngSafely(BitmapSource source)
    {
        var repaired = RepairZeroAlphaIfNeeded(source);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(repaired));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    public static BitmapSource RepairZeroAlphaIfNeeded(BitmapSource source)
    {
        if (source.PixelWidth <= 0 || source.PixelHeight <= 0)
        {
            return source;
        }

        // Convert to Bgra32 so we can inspect pixel layout uniformly
        BitmapSource bgra = source.Format == PixelFormats.Bgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

        var width = bgra.PixelWidth;
        var height = bgra.PixelHeight;
        var stride = width * 4;
        var pixels = new byte[stride * height];
        bgra.CopyPixels(pixels, stride, 0);

        var hasAnyNonZeroAlpha = false;
        var hasAnyNonZeroRgb = false;

        for (var i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i + 3] != 0)
            {
                hasAnyNonZeroAlpha = true;
                break;
            }
            if (!hasAnyNonZeroRgb && (pixels[i] != 0 || pixels[i + 1] != 0 || pixels[i + 2] != 0))
            {
                hasAnyNonZeroRgb = true;
            }
        }

        if (!hasAnyNonZeroAlpha && hasAnyNonZeroRgb)
        {
            // Classic WPF CF_DIB BGRX bug: all alpha bytes are 0 despite real RGB content!
            // Force full opacity (255) and return an opaque Bgr32 bitmap.
            for (var i = 3; i < pixels.Length; i += 4)
            {
                pixels[i] = 255;
            }

            var fixedBitmap = BitmapSource.Create(
                width,
                height,
                source.DpiX > 0 ? source.DpiX : 96.0,
                source.DpiY > 0 ? source.DpiY : 96.0,
                PixelFormats.Bgr32,
                null,
                pixels,
                stride);
            fixedBitmap.Freeze();
            return fixedBitmap;
        }

        return source;
    }

    private static byte[]? ExtractBytes(object? data)
    {
        switch (data)
        {
            case byte[] bytes when bytes.Length > 0:
                return bytes;
            case MemoryStream ms:
                return ms.ToArray();
            case Stream stream:
            {
                if (stream.CanSeek) stream.Position = 0;
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                return copy.ToArray();
            }
            default:
                return null;
        }
    }

    private static bool StartsWithMagic(byte[] data, byte[] magic)
    {
        if (data.Length < magic.Length) return false;
        for (var i = 0; i < magic.Length; i++)
        {
            if (data[i] != magic[i]) return false;
        }
        return true;
    }

    /// <summary>
    /// Materializes a ClipboardImagePayload into temporary/source file paths on disk,
    /// returning a list of file paths and an optional temp file path that the caller should delete after import.
    /// </summary>
    public static (List<string> SourcePaths, string? TempFileToCleanup) MaterializeToFiles(
        ClipboardImagePayload payload,
        string tempDirectory,
        string filePrefix = "clipboard")
    {
        if (payload.FilePaths.Count > 0)
        {
            return (payload.FilePaths, null);
        }

        if (payload.PngBytes is { Length: > 0 })
        {
            Directory.CreateDirectory(tempDirectory);
            var safePrefix = string.IsNullOrWhiteSpace(filePrefix) ? "clipboard" : filePrefix;
            var ext = string.IsNullOrWhiteSpace(payload.FileExtension) ? ".png" : payload.FileExtension;
            if (!ext.StartsWith('.')) ext = "." + ext;
            var tempFile = Path.Combine(tempDirectory, $"{safePrefix}_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}{ext}");
            File.WriteAllBytes(tempFile, payload.PngBytes);
            return ([tempFile], tempFile);
        }

        return ([], null);
    }
}
