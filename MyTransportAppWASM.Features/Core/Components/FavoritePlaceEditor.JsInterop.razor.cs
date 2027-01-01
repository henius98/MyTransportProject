using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace MyTransportAppWASM.Features.Core.Components;

public partial class FavoritePlaceEditor
{
  protected override async Task OnAfterRenderAsync(bool firstRender)
  {
    if (_isDisposed || !firstRender) return;

    _dotNetRef = DotNetObjectReference.Create(this);
    var apiKeyRotation = GetOptionalService<IApiKeyRotationService>();
    var apiKey = apiKeyRotation is not null
      ? await apiKeyRotation.GetActiveKeyAsync(ApiKeyProvider.GoogleMaps, _cts.Token)
      : FeatureOptionsBinder.NormalizeConfiguredApiKey(Config["GoogleMaps:ApiKey"]);
    if (_isDisposed) return;
    apiKeyRotation?.RecordGoogleMapsBootstrapped(apiKey);
    try
    {
      _autocompleteModule ??= new JsModuleLoader(JS, "./js/google-maps-autocomplete.js", passCancellationToken: true);
      var module = await _autocompleteModule.TryGetAsync(_cts.Token);
      if (_isDisposed || module is null) return;
      await module.InvokeVoidAsync(
        "initAutocomplete",
        _cts.Token,
        SearchInputId,
        _dotNetRef,
        nameof(OnAddressChanged),
        apiKey);
      if (_isDisposed) return;
      if (!string.IsNullOrEmpty(_searchText))
      {
        await SyncAutocompleteValueAsync(_searchText, _selectedLat, _selectedLng);
      }
    }
    catch (Exception ex) when (ex is JSException or JSDisconnectedException or ObjectDisposedException or OperationCanceledException)
    {
      if (!_isDisposed && ex is JSException && Logger.IsEnabled(LogLevel.Debug))
      {
        Logger.LogDebug("Favorite place autocomplete init failed: {Message}", ex.Message);
      }
    }
  }

  [JSInvokable]
  public Task OnAddressChanged(string value)
  {
    if (_isDisposed) return Task.CompletedTask;
    _searchText = value ?? string.Empty;
    _selectedLat = null;
    _selectedLng = null;
    _selectedAddress = null;
    _validationError = null;
    return InvokeAsync(StateHasChanged);
  }

  private async Task SyncAutocompleteValueAsync(string value, double? lat, double? lng)
  {
    if (_isDisposed || _autocompleteModule?.LoadedModule is not { } module) return;
    try
    {
      if (lat.HasValue && lng.HasValue && GeoMath.IsValidCoordinates(lat.Value, lng.Value))
      {
        await module.InvokeVoidAsync("setAutocompleteValue", SearchInputId, value, new LatLngCoordinates(lat.Value, lng.Value));
      }
      else
      {
        await module.InvokeVoidAsync("setAutocompleteValue", SearchInputId, value);
      }
    }
    catch (Exception ex) when (ex is JSException or JSDisconnectedException or ObjectDisposedException or OperationCanceledException)
    {
      if (!_isDisposed && ex is JSException && Logger.IsEnabled(LogLevel.Debug))
      {
        Logger.LogDebug("Favorite place autocomplete sync failed: {Message}", ex.Message);
      }
    }
  }

  private async Task<LatLngCoordinates?> TryGetAutocompleteLocationAsync()
  {
    if (_isDisposed || _autocompleteModule?.LoadedModule is not { } module) return null;
    try
    {
      var coords = await module.InvokeAsync<LatLngCoordinates?>("getAutocompleteLocation", SearchInputId, _searchText);
      return coords is not null && GeoMath.IsValidCoordinates(coords.Lat, coords.Lng) ? coords : null;
    }
    catch (Exception ex) when (ex is JSException or JSDisconnectedException or ObjectDisposedException or OperationCanceledException)
    {
      if (!_isDisposed && ex is JSException && Logger.IsEnabled(LogLevel.Debug))
      {
        Logger.LogDebug("Favorite place autocomplete location lookup failed: {Message}", ex.Message);
      }
      return null;
    }
  }

  public async ValueTask DisposeAsync()
  {
    if (_isDisposed) return;
    _isDisposed = true;
    _cts.Cancel();
    if (_autocompleteModule?.LoadedModule is { } module)
    {
      try
      {
        await module.InvokeVoidAsync("disposeAutocomplete", SearchInputId);
      }
      catch (Exception ex) when (ex is JSException or JSDisconnectedException or ObjectDisposedException or OperationCanceledException)
      {
      }
    }
    if (_autocompleteModule is not null)
    {
      await _autocompleteModule.DisposeAsync();
    }
    _dotNetRef?.Dispose();
    _cts.Dispose();
    GC.SuppressFinalize(this);
  }
}
