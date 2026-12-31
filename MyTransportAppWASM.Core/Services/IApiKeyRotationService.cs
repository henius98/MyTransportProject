namespace MyTransportAppWASM.Core.Services;

public interface IApiKeyRotationService
{
  event Action<ApiKeyProvider?>? KeysChanged;

  string? LoadedGoogleMapsKey { get; }

  void RecordGoogleMapsBootstrapped(string? apiKey);
  bool RequiresGoogleMapsReload(string? activeKey);

  ValueTask<string> GetActiveKeyAsync(ApiKeyProvider provider, CancellationToken cancellationToken = default);
  ValueTask<IReadOnlyList<string>> GetOrderedCandidatesAsync(ApiKeyProvider provider, CancellationToken cancellationToken = default);
  ValueTask<ApiKeyProviderSnapshot> GetProviderSnapshotAsync(ApiKeyProvider provider, CancellationToken cancellationToken = default);

  ValueTask<bool> ReportFailureAsync(
    ApiKeyProvider provider,
    string? failedKey,
    ApiKeyFailureKind failureKind,
    CancellationToken cancellationToken = default);

  Task<string?> AddKeyAsync(ApiKeyProvider provider, string? label, string key, CancellationToken cancellationToken = default);
  Task<string?> UpdateKeyAsync(ApiKeyProvider provider, string entryId, string? label, string key, CancellationToken cancellationToken = default);
  Task SetKeyEnabledAsync(ApiKeyProvider provider, string entryId, bool enabled, CancellationToken cancellationToken = default);
  Task MoveKeyAsync(ApiKeyProvider provider, string entryId, int delta, CancellationToken cancellationToken = default);
  Task RemoveKeyAsync(ApiKeyProvider provider, string entryId, CancellationToken cancellationToken = default);
  Task RotateNextAsync(ApiKeyProvider provider, CancellationToken cancellationToken = default);
  Task ResetKeyStatusAsync(ApiKeyProvider provider, string? entryId = null, CancellationToken cancellationToken = default);

  ValueTask<bool> TryConsumeBootAutoReloadSlotAsync(string? failedKey, string? nextKey, CancellationToken cancellationToken = default);
  ValueTask StashMapRouteInputsAsync(MapRouteReloadStash stash, CancellationToken cancellationToken = default);
  ValueTask<MapRouteReloadStash?> ConsumeMapRouteInputsAsync(CancellationToken cancellationToken = default);
}
