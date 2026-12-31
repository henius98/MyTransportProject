using Microsoft.AspNetCore.Components.Web;

namespace MyTransportAppWASM.Core.Layout;

public partial class ApiKeySettingsModal : IDisposable
{
  [Inject] private IJSRuntime JS { get; set; } = default!;
  [Inject] private AppStateService AppState { get; set; } = default!;
  [Inject] private NavigationManager Navigation { get; set; } = default!;
  [Inject] private IServiceProvider Services { get; set; } = default!;
  [CascadingParameter] private AuthSessionState? AuthState { get; set; }
  [CascadingParameter] private LanguageService? Language { get; set; }

  private IApiKeyRotationService? ApiKeyRotation => (IApiKeyRotationService?)Services.GetService(typeof(IApiKeyRotationService));
  private IUserSettingsService? UserSettings => (IUserSettingsService?)Services.GetService(typeof(IUserSettingsService));

  private sealed record ProviderTab(ApiKeyProvider Provider, string LabelKey, string FallbackLabel);
  private static readonly ProviderTab[] ProviderTabs =
  [
    new(ApiKeyProvider.GoogleMaps, "ApiKeyProviderGoogleMaps", "Google Maps"),
    new(ApiKeyProvider.OpenWeatherMap, "ApiKeyProviderOpenWeatherMap", "OpenWeatherMap"),
    new(ApiKeyProvider.MetMalaysia, "ApiKeyProviderMetMalaysia", "MetMalaysia"),
    new(ApiKeyProvider.SingaporeNea, "ApiKeyProviderSingaporeNea", "Singapore NEA")
  ];

  private ApiKeyProvider SelectedProvider { get; set; } = ApiKeyProvider.GoogleMaps;
  private ApiKeyProviderSnapshot? _snapshot;
  private readonly HashSet<string> _revealedIds = new(StringComparer.Ordinal);

  private string _newLabel = string.Empty;
  private string _newKey = string.Empty;
  private bool _showNewKey;

  private string? _editingEntryId;
  private string _editLabel = string.Empty;
  private string _editKey = string.Empty;

  private string? _statusMessage;
  private bool _isErrorStatus;
  private bool _showGuestImportBanner;
  private bool _showGoogleMapsReloadBanner;
  private bool _isBusy;
  private bool _disposed;

  protected override void OnInitialized()
  {
    AppState.OnShowApiKeysRequested += HandleShowRequested;
    if (ApiKeyRotation is not null)
    {
      ApiKeyRotation.KeysChanged += HandleKeysChanged;
    }
  }

  protected override async Task OnAfterRenderAsync(bool firstRender)
  {
    if (firstRender && AppState.IsApiKeysModalRequested)
    {
      await ShowModalAsync();
    }
  }

  private void HandleShowRequested()
  {
    if (!_disposed) _ = InvokeAsync(ShowModalAsync);
  }

  private void HandleKeysChanged(ApiKeyProvider? provider)
  {
    if (!_disposed && (provider is null || provider == SelectedProvider))
    {
      _ = InvokeAsync(RefreshSnapshotAsync);
    }
  }

  private async Task ShowModalAsync()
  {
    if (_disposed) return;
    if (AppState.RequestedApiKeyProvider is { } requested)
    {
      SelectedProvider = requested;
    }

    _statusMessage = null;
    _isErrorStatus = false;
    CancelEdit();
    await RefreshSnapshotAsync();
    if (_disposed) return;
    await JS.TryShowModalAsync("apiKeySettingsModal");
  }

  private async Task SelectProviderAsync(ApiKeyProvider provider)
  {
    if (SelectedProvider == provider) return;
    SelectedProvider = provider;
    _statusMessage = null;
    _isErrorStatus = false;
    _revealedIds.Clear();
    CancelEdit();
    await RefreshSnapshotAsync();
  }

  private async Task RefreshSnapshotAsync()
  {
    if (_disposed || ApiKeyRotation is null) return;
    _snapshot = await ApiKeyRotation.GetProviderSnapshotAsync(SelectedProvider);
    if (_disposed) return;

    var gmActive = await ApiKeyRotation.GetActiveKeyAsync(ApiKeyProvider.GoogleMaps);
    if (_disposed) return;
    _showGoogleMapsReloadBanner = SelectedProvider == ApiKeyProvider.GoogleMaps
      && ApiKeyRotation.RequiresGoogleMapsReload(gmActive);

    _showGuestImportBanner = AuthState?.IsAuthenticated == true
      && UserSettings is not null
      && await UserSettings.HasGuestApiKeysAsync();

    if (!_disposed) StateHasChanged();
  }

  private async Task AddKeyAsync()
  {
    if (_isBusy || _disposed || ApiKeyRotation is null) return;
    _isBusy = true;
    _statusMessage = null;
    _isErrorStatus = false;
    try
    {
      var errorKey = await ApiKeyRotation.AddKeyAsync(SelectedProvider, _newLabel, _newKey);
      if (errorKey is not null)
      {
        _statusMessage = TranslateValidationError(errorKey);
        _isErrorStatus = true;
      }
      else
      {
        _newLabel = string.Empty;
        _newKey = string.Empty;
        _showNewKey = false;
        await RefreshSnapshotAsync();
      }
    }
    finally
    {
      _isBusy = false;
      if (!_disposed) StateHasChanged();
    }
  }

  private void BeginEdit(ApiKeyEntryView entry)
  {
    _editingEntryId = entry.Id;
    _editLabel = entry.Label;
    _editKey = entry.Key;
    _statusMessage = null;
    _isErrorStatus = false;
  }

  private void CancelEdit()
  {
    _editingEntryId = null;
    _editLabel = string.Empty;
    _editKey = string.Empty;
  }

  private async Task SaveEditAsync()
  {
    if (_isBusy || _disposed || ApiKeyRotation is null || string.IsNullOrEmpty(_editingEntryId)) return;
    _isBusy = true;
    _statusMessage = null;
    _isErrorStatus = false;
    try
    {
      var errorKey = await ApiKeyRotation.UpdateKeyAsync(SelectedProvider, _editingEntryId, _editLabel, _editKey);
      if (errorKey is not null)
      {
        _statusMessage = TranslateValidationError(errorKey);
        _isErrorStatus = true;
      }
      else
      {
        CancelEdit();
        await RefreshSnapshotAsync();
      }
    }
    finally
    {
      _isBusy = false;
      if (!_disposed) StateHasChanged();
    }
  }

  private async Task ToggleEnabledAsync(string entryId, bool enabled)
  {
    if (_isBusy || _disposed || ApiKeyRotation is null) return;
    _isBusy = true;
    try
    {
      await ApiKeyRotation.SetKeyEnabledAsync(SelectedProvider, entryId, enabled);
      await RefreshSnapshotAsync();
    }
    finally
    {
      _isBusy = false;
      if (!_disposed) StateHasChanged();
    }
  }

  private async Task MoveKeyAsync(string entryId, int delta)
  {
    if (_isBusy || _disposed || ApiKeyRotation is null) return;
    _isBusy = true;
    try
    {
      await ApiKeyRotation.MoveKeyAsync(SelectedProvider, entryId, delta);
      await RefreshSnapshotAsync();
    }
    finally
    {
      _isBusy = false;
      if (!_disposed) StateHasChanged();
    }
  }

  private async Task RemoveKeyAsync(string entryId)
  {
    if (_isBusy || _disposed || ApiKeyRotation is null) return;
    _isBusy = true;
    try
    {
      _revealedIds.Remove(entryId);
      await ApiKeyRotation.RemoveKeyAsync(SelectedProvider, entryId);
      await RefreshSnapshotAsync();
    }
    finally
    {
      _isBusy = false;
      if (!_disposed) StateHasChanged();
    }
  }

  private async Task RotateNextAsync()
  {
    if (_isBusy || _disposed || ApiKeyRotation is null) return;
    _isBusy = true;
    try
    {
      await ApiKeyRotation.RotateNextAsync(SelectedProvider);
      await RefreshSnapshotAsync();
    }
    finally
    {
      _isBusy = false;
      if (!_disposed) StateHasChanged();
    }
  }

  private async Task ResetStatusAsync(string? entryId)
  {
    if (_isBusy || _disposed || ApiKeyRotation is null) return;
    _isBusy = true;
    try
    {
      await ApiKeyRotation.ResetKeyStatusAsync(SelectedProvider, entryId);
      await RefreshSnapshotAsync();
    }
    finally
    {
      _isBusy = false;
      if (!_disposed) StateHasChanged();
    }
  }

  private async Task ImportGuestKeysAsync()
  {
    if (_isBusy || _disposed || UserSettings is null) return;
    _isBusy = true;
    try
    {
      var imported = await UserSettings.ImportGuestApiKeysAsync();
      if (imported)
      {
        _statusMessage = T("ApiKeyGuestImported", "Guest API keys imported to your account.");
        _isErrorStatus = false;
        await RefreshSnapshotAsync();
      }
    }
    finally
    {
      _isBusy = false;
      if (!_disposed) StateHasChanged();
    }
  }

  private void ReloadForGoogleMapsAsync() =>
    Navigation.NavigateTo(Navigation.Uri, forceLoad: true);

  private void ToggleReveal(string entryId)
  {
    if (!_revealedIds.Add(entryId))
    {
      _revealedIds.Remove(entryId);
    }
  }

  private async Task CloseAsync()
  {
    _revealedIds.Clear();
    CancelEdit();
    if (!_disposed)
    {
      await JS.TryCloseModalAsync("apiKeySettingsModal");
    }
    AppState.DismissApiKeysRequest();
  }

  private Task HandleBackdropClick(MouseEventArgs e) => CloseAsync();

  private void HandleCancel(EventArgs e)
  {
    _revealedIds.Clear();
    CancelEdit();
    AppState.DismissApiKeysRequest();
  }

  private string GetStatusLabel(ApiKeyEntryView entry) => entry.Status switch
  {
    ApiKeyEntryStatus.Active => T("ApiKeyStatusActive", "Active"),
    ApiKeyEntryStatus.Standby => T("ApiKeyStatusStandby", "Standby"),
    ApiKeyEntryStatus.AuthFailed => T("ApiKeyStatusAuthFailed", "Auth Failed"),
    ApiKeyEntryStatus.Disabled => T("ApiKeyStatusDisabled", "Disabled"),
    ApiKeyEntryStatus.Cooldown => FormatCooldownLabel(entry.CooldownUntilUnixSeconds),
    _ => string.Empty
  };

  private string FormatCooldownLabel(long? untilUnix)
  {
    if (untilUnix is null) return T("ApiKeyStatusCooldown", "Cooldown");
    var remaining = Math.Max(1, (int)Math.Ceiling((untilUnix.Value - DateTimeOffset.UtcNow.ToUnixTimeSeconds()) / 60.0));
    return string.Format(T("ApiKeyStatusCooldownFormat", "Cooldown {0}m"), remaining);
  }

  private static string GetBadgeClass(ApiKeyEntryStatus status) => status switch
  {
    ApiKeyEntryStatus.Active => "apikey-badge--active",
    ApiKeyEntryStatus.AuthFailed => "apikey-badge--danger",
    ApiKeyEntryStatus.Cooldown => "apikey-badge--warning",
    ApiKeyEntryStatus.Disabled => "apikey-badge--muted",
    _ => "apikey-badge--standby"
  };

  private string GetDefaultFallbackDescription(ApiKeyProviderSnapshot snapshot)
  {
    if (snapshot.HasDefaultKey)
    {
      return snapshot.IsDefaultOnCooldown
        ? T("ApiKeyDefaultConfiguredCooldown", "Configured in appsettings (currently rate-limited or rejected)")
        : T("ApiKeyDefaultConfigured", "Configured in appsettings (hidden)");
    }

    if (snapshot.SupportsPublicFallback)
    {
      return T("ApiKeyDefaultPublicTier", "Public anonymous tier (no key required)");
    }

    return T("ApiKeyDefaultNotConfigured", "Not configured in appsettings");
  }

  private string TranslateValidationError(string errorKey) => errorKey switch
  {
    "ApiKeyValidationDuplicate" => T(errorKey, "This API key is already in the list."),
    "ApiKeyValidationMaxReached" => T(errorKey, "Maximum number of keys reached for this provider."),
    _ => T("ApiKeyValidationInvalid", "Enter a valid API key (1–256 characters, no line breaks).")
  };

  private string T(string key, string fallback) =>
    Language?.GetOrDefault(key, fallback) ?? fallback;

  public void Dispose()
  {
    _disposed = true;
    AppState.OnShowApiKeysRequested -= HandleShowRequested;
    if (ApiKeyRotation is not null)
    {
      ApiKeyRotation.KeysChanged -= HandleKeysChanged;
    }
    GC.SuppressFinalize(this);
  }
}
