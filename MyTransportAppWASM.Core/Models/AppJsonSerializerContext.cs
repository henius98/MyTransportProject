using System.Text.Json.Serialization;

namespace MyTransportAppWASM.Core.Models
{
  [JsonSourceGenerationOptions(
      WriteIndented = false,
      PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
      DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
  [JsonSerializable(typeof(UserSettings))]
  [JsonSerializable(typeof(WeatherComfortSettings))]
  [JsonSerializable(typeof(ApiKeyRotationSettings))]
  [JsonSerializable(typeof(MapRouteReloadStash))]
  [JsonSerializable(typeof(Dictionary<string, string>))]
  [JsonSerializable(typeof(List<string>))]
  internal partial class AppJsonSerializerContext : JsonSerializerContext
  {
  }
}
