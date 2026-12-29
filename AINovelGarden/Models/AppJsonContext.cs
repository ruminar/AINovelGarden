using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AINovelGarden.Models;

/// <summary>
/// Source-generated System.Text.Json context for startup-critical workspace and settings models,
/// avoiding runtime reflection serializer generation overhead on cold startup.
/// </summary>
[JsonSourceGenerationOptions(WriteIndented = true, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(List<ReferenceAsset>))]
[JsonSerializable(typeof(NovelProject))]
[JsonSerializable(typeof(NovelEpisode))]
[JsonSerializable(typeof(BatchPlanDraft))]
[JsonSerializable(typeof(BatchRunState))]
[JsonSerializable(typeof(BatchQueueState))]
[JsonSerializable(typeof(BatchTimingHistory))]
[JsonSerializable(typeof(ConsultationSession))]
[JsonSerializable(typeof(PlotGrowthSession))]
[JsonSerializable(typeof(EpisodeRevisionState))]
[JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class AppJsonContext : JsonSerializerContext
{
    public static AppJsonContext Pretty { get; } = new(new JsonSerializerOptions
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true
    });

    public static AppJsonContext Compact { get; } = new(new JsonSerializerOptions
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true
    });
}
