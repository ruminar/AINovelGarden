using System.Text.Json;
using System.Text.Json.Serialization;

namespace AINovelGarden.Update;

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(UpdateProfile))]
[JsonSerializable(typeof(UpdateManifest))]
[JsonSerializable(typeof(UpdateSignature[]))]
[JsonSerializable(typeof(InstallationState))]
[JsonSerializable(typeof(PendingUpdate))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class UpdateJsonContext : JsonSerializerContext
{
    public static UpdateJsonContext Web { get; } = new(new JsonSerializerOptions(JsonSerializerDefaults.Web));
}
