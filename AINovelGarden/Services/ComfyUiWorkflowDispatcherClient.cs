using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace AINovelGarden.Services;

/// <summary>
/// Payload emitted to ComfyUI-WorkflowDispatcher/data/.
/// Deliberately omits "apply_lora" so ComfyUI WorkflowDispatcher node UI defaults apply.
/// </summary>
public sealed class WorkflowDispatcherInstruction
{
    [JsonPropertyName("prompt")]
    public required string Prompt { get; init; }

    [JsonPropertyName("output_folder")]
    public required string OutputFolder { get; init; }

    [JsonPropertyName("filename")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Filename { get; init; }

    [JsonPropertyName("direct_output")]
    public bool DirectOutput { get; init; } = true;
}

public sealed class PublishedDispatcherInstruction
{
    public required ulong SequenceNumber { get; init; }
    public required string PublishedFilePath { get; init; }
    public required string OutputFolder { get; init; }
    public required string Filename { get; init; }
}

public sealed class ComfyUiDiagnosticResult
{
    public bool Success { get; init; }
    public string Summary { get; init; } = string.Empty;
    public int PendingQueueCount { get; init; }
    public string SampleOutputFolder { get; init; } = string.Empty;
}

/// <summary>
/// Implements the exact inter-process file queue publishing protocol defined in
/// ComfyUI-WorkflowDispatcher Basic Design Chapter 5.4 and instruction_queue.py:
/// 1) Write UTF-8 (no BOM) JSON to a unique .tmp file in the target data directory.
/// 2) Open queue.lock with FileShare.ReadWrite and acquire FileStream.Lock(0, 1) (5s retry).
/// 3) Increment ASCII integer in queue.seq via atomic temp-file replacement.
/// 4) Atomically rename .tmp to &lt;20-digit seq&gt;_&lt;32-char lowercase hex uuid&gt;.json without overwrite.
/// 5) Release lock.
/// </summary>
public static partial class ComfyUiWorkflowDispatcherClient
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static readonly TimeSpan DefaultLockTimeout = TimeSpan.FromSeconds(5);

    public static PublishedDispatcherInstruction Publish(
        string dispatcherDataDirectory,
        WorkflowDispatcherInstruction instruction,
        TimeSpan? lockTimeout = null)
    {
        var loc = LocalizationService.Instance;
        if (string.IsNullOrWhiteSpace(dispatcherDataDirectory))
        {
            throw new InvalidOperationException(loc.Get("ComfyUi.Error.DispatcherDirNotConfigured"));
        }

        ArgumentNullException.ThrowIfNull(instruction);
        if (string.IsNullOrWhiteSpace(instruction.OutputFolder))
        {
            throw new ArgumentException("output_folder is required.", nameof(instruction));
        }

        var dir = dispatcherDataDirectory.Trim();
        PreparePlainDirectory(dir);

        var jsonText = JsonSerializer.Serialize(instruction, JsonOptions);
        var stagedJsonPath = Path.Combine(dir, $".ainovel_{Guid.NewGuid():N}.tmp");

        try
        {
            // Step 1: Write and close staged JSON temp file outside queue.lock
            File.WriteAllText(stagedJsonPath, jsonText, Utf8NoBom);

            // Step 2: Acquire inter-process byte-range lock on queue.lock (byte 0, length 1)
            using var lockHandle = AcquireQueueLock(dir, lockTimeout ?? DefaultLockTimeout);

            // Step 3: Reserve next sequence number atomically in queue.seq
            var seqNumber = ReserveNextSequenceNumber(dir);

            // Step 4: Atomically publish <20-digit>_<32-hex>.json without overwriting
            var targetFileName = $"{seqNumber:D20}_{Guid.NewGuid():N}.json";
            var targetPath = Path.Combine(dir, targetFileName);
            File.Move(stagedJsonPath, targetPath, overwrite: false);

            return new PublishedDispatcherInstruction
            {
                SequenceNumber = seqNumber,
                PublishedFilePath = targetPath,
                OutputFolder = instruction.OutputFolder,
                Filename = instruction.Filename ?? string.Empty
            };
        }
        finally
        {
            TryDeleteQuietly(stagedJsonPath);
        }
    }

    /// <summary>
    /// Validates the configured WorkflowDispatcher directory (existence/writability/not reparse point),
    /// counts currently queued instructions, and previews a sample resolved output_folder path.
    /// </summary>
    public static ComfyUiDiagnosticResult Diagnose(
        string dispatcherDataDirectory,
        string localDataDirectory,
        string? remoteDataRootPath)
    {
        var loc = LocalizationService.Instance;
        if (string.IsNullOrWhiteSpace(dispatcherDataDirectory))
        {
            return new ComfyUiDiagnosticResult
            {
                Success = false,
                Summary = loc.Get("ComfyUi.Error.DispatcherDirNotConfigured")
            };
        }

        try
        {
            var dir = dispatcherDataDirectory.Trim();
            PreparePlainDirectory(dir);

            // Verify write permission with a harmless probe temp file
            var probePath = Path.Combine(dir, $".probe_{Guid.NewGuid():N}.tmp");
            try
            {
                File.WriteAllText(probePath, string.Empty, Utf8NoBom);
            }
            finally
            {
                TryDeleteQuietly(probePath);
            }

            // Count pending published instruction files
            var pending = Directory.EnumerateFiles(dir)
                .Count(p => InstructionFileNameRegex().IsMatch(Path.GetFileName(p)));

            // Validate remote output path mapping with a sample episode images path
            var sampleLocalImages = Path.Combine(localDataDirectory, "novels", "sample_novel", "episodes", "ep001", "images");
            var sampleOutput = ComfyUiIllustrationService.ResolveOutputFolderPath(
                sampleLocalImages,
                localDataDirectory,
                remoteDataRootPath);

            return new ComfyUiDiagnosticResult
            {
                Success = true,
                PendingQueueCount = pending,
                SampleOutputFolder = sampleOutput,
                Summary = loc.Format("ComfyUi.Diag.Success", dir, pending, sampleOutput)
            };
        }
        catch (Exception ex)
        {
            return new ComfyUiDiagnosticResult
            {
                Success = false,
                Summary = loc.Format("ComfyUi.Diag.Failed", ex.Message)
            };
        }
    }

    private static void PreparePlainDirectory(string directoryPath)
    {
        var info = Directory.CreateDirectory(directoryPath);
        EnsureNotReparsePoint(info.FullName, expectedDirectory: true);
    }

    private static void EnsureNotReparsePoint(string path, bool expectedDirectory)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            return;
        }

        var attrs = File.GetAttributes(path);
        if ((attrs & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException(LocalizationService.Instance.Format("ComfyUi.Error.ReparsePointRejected", path));
        }

        var isDir = (attrs & FileAttributes.Directory) != 0;
        if (isDir != expectedDirectory)
        {
            throw new IOException($"Unexpected file system entry type: {path}");
        }
    }

    private static QueueLockScope AcquireQueueLock(string directory, TimeSpan timeout)
    {
        var lockPath = Path.Combine(directory, "queue.lock");
        if (File.Exists(lockPath) || Directory.Exists(lockPath))
        {
            EnsureNotReparsePoint(lockPath, expectedDirectory: false);
        }

        var stream = new FileStream(
            lockPath,
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.ReadWrite,
            bufferSize: 1,
            FileOptions.None);

        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            try
            {
                stream.Lock(0, 1);
                return new QueueLockScope(stream);
            }
            catch (IOException)
            {
                if (DateTime.UtcNow >= deadline)
                {
                    stream.Dispose();
                    throw new TimeoutException(LocalizationService.Instance.Get("ComfyUi.Error.QueueLockTimeout"));
                }
                Thread.Sleep(15);
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }
    }

    private static ulong ReserveNextSequenceNumber(string directory)
    {
        var seqPath = Path.Combine(directory, "queue.seq");
        ulong previous;

        if (!File.Exists(seqPath))
        {
            if (Directory.Exists(seqPath))
            {
                throw new IOException($"Unexpected directory at {seqPath}");
            }

            // Per spec §5.4: fail safely if published instructions exist without queue.seq
            var hasPending = Directory.EnumerateFiles(directory)
                .Any(p => InstructionFileNameRegex().IsMatch(Path.GetFileName(p)));
            if (hasPending)
            {
                throw new InvalidOperationException(LocalizationService.Instance.Get("ComfyUi.Error.MissingQueueSeq"));
            }

            previous = 0;
        }
        else
        {
            EnsureNotReparsePoint(seqPath, expectedDirectory: false);
            var raw = File.ReadAllText(seqPath, Encoding.ASCII).Trim();
            if (!SequenceTextRegex().IsMatch(raw) ||
                !ulong.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out previous))
            {
                throw new InvalidOperationException(LocalizationService.Instance.Get("ComfyUi.Error.InvalidQueueSeq"));
            }
        }

        if (previous >= ulong.MaxValue - 1)
        {
            throw new OverflowException("WorkflowDispatcher queue sequence exhausted.");
        }

        var next = previous + 1;
        var seqTmpPath = Path.Combine(directory, $".seq_{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(seqTmpPath, next.ToString(CultureInfo.InvariantCulture), Encoding.ASCII);
            File.Move(seqTmpPath, seqPath, overwrite: true);
        }
        finally
        {
            TryDeleteQuietly(seqTmpPath);
        }

        return next;
    }

    private static void TryDeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort temp cleanup
        }
    }

    private sealed class QueueLockScope(FileStream stream) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                stream.Unlock(0, 1);
            }
            catch
            {
                // OS automatically releases lock when handle closes
            }
            finally
            {
                stream.Dispose();
            }
        }
    }

    [GeneratedRegex(@"^[0-9]{20}_[0-9a-f]{32}\.json$", RegexOptions.CultureInvariant)]
    internal static partial Regex InstructionFileNameRegex();

    [GeneratedRegex(@"^[0-9]{1,20}$", RegexOptions.CultureInvariant)]
    private static partial Regex SequenceTextRegex();
}
