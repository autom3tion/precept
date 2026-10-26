using System.Text.Json;
using System.Text.Json.Serialization;

namespace Precept.Dashboard.Client.Wire;

/// <summary>
/// Serialization for everything on the page's socket, generated at build time. The published page is
/// trimmed, and reflection-based serialization loses the members the trimmer cannot see being used.
/// </summary>
[JsonSourceGenerationOptions(
    JsonSerializerDefaults.Web,
    UseStringEnumConverter = true,
    AllowOutOfOrderMetadataProperties = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(UiMessage))]
[JsonSerializable(typeof(RunMessage))]
[JsonSerializable(typeof(UiCommand))]
[JsonSerializable(typeof(FrameMeta))]
internal sealed partial class WireJson : JsonSerializerContext;
