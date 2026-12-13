using System.Text.Json.Serialization;

namespace Sancho.Console.Config;

public sealed record SanchoConfig(string? Agent = null, string? Model = null);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SanchoConfig))]
internal partial class SanchoConfigJsonContext : JsonSerializerContext;