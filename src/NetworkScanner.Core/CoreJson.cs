using System.Text.Json;
using System.Text.Json.Serialization;

namespace NetworkScanner.Core;

/// <summary>Source-generated JSON, so that trimming on Android does not remove what is needed.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(List<FingerprintRule>))]
[JsonSerializable(typeof(Device))]
[JsonSerializable(typeof(List<Device>))]
[JsonSerializable(typeof(List<NetEvent>))]
[JsonSerializable(typeof(AgentSettings))]
[JsonSerializable(typeof(PairRequest))]
[JsonSerializable(typeof(PairReply))]
[JsonSerializable(typeof(AgentInfo))]
[JsonSerializable(typeof(PortScanRequest))]
[JsonSerializable(typeof(MergeRequest))]
[JsonSerializable(typeof(BackendMessage))]
[JsonSerializable(typeof(List<Person>))]
public sealed partial class CoreJson : JsonSerializerContext;
