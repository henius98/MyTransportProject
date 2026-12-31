namespace MyTransportAppWASM.Core.Models;

public enum ApiKeyProvider
{
  GoogleMaps,
  OpenWeatherMap,
  MetMalaysia,
  SingaporeNea
}

public enum ApiKeyFailureKind
{
  QuotaCooldown,
  AuthQuarantine
}

public enum ApiKeyEntryStatus
{
  Active,
  Standby,
  Cooldown,
  AuthFailed,
  Disabled
}

public sealed record ApiKeyEntryView(
  string Id,
  string Label,
  string Key,
  string MaskedKey,
  bool Enabled,
  ApiKeyEntryStatus Status,
  long? CooldownUntilUnixSeconds);

public sealed record ApiKeyProviderSnapshot(
  ApiKeyProvider Provider,
  IReadOnlyList<ApiKeyEntryView> Entries,
  bool HasDefaultKey,
  bool SupportsPublicFallback,
  bool IsUsingDefaultFallback,
  bool IsDefaultOnCooldown,
  string ActiveKey,
  string? ActiveEntryId,
  int MaxEntries);

public sealed record MapRouteReloadStash
{
  public string Origin { get; set; } = string.Empty;
  public string Destination { get; set; } = string.Empty;
  public string TravelMode { get; set; } = "TRANSIT";
  public string DepartureMode { get; set; } = "now";
  public string? DepartureDateTimeIso { get; set; }
}
