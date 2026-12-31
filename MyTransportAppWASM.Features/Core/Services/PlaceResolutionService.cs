using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;

namespace MyTransportAppWASM.Core.Services
{
  /// <summary>
  /// Unified place resolution service: resolves coordinate inputs,
  /// searches the weather station catalog, and queries Google Geocoding via JS.
  /// </summary>
  public sealed class PlaceResolutionService : IPlaceResolutionService, IAsyncDisposable
  {
    private readonly IWeatherStationCatalogService _stationCatalog;
    private readonly JsModuleLoader? _mapModule;
    private readonly ILogger<PlaceResolutionService> _logger;
    private readonly IApiKeyRotationService? _apiKeyRotation;
    private readonly string _configuredApiKey;

    public PlaceResolutionService(
      IConfiguration configuration,
      IWeatherStationCatalogService stationCatalog,
      IJSRuntime? jsRuntime = null,
      ILogger<PlaceResolutionService>? logger = null,
      IApiKeyRotationService? apiKeyRotation = null)
    {
      _stationCatalog = stationCatalog;
      _configuredApiKey = FeatureOptionsBinder.NormalizeConfiguredApiKey(configuration["GoogleMaps:ApiKey"]);
      _mapModule = jsRuntime is null ? null : new JsModuleLoader(jsRuntime, "./js/google-maps-core.js", passCancellationToken: true);
      _logger = logger ?? NullLogger<PlaceResolutionService>.Instance;
      _apiKeyRotation = apiKeyRotation;
    }

    private ValueTask<string> ResolveApiKeyAsync(CancellationToken cancellationToken) =>
      _apiKeyRotation is not null
        ? _apiKeyRotation.GetActiveKeyAsync(ApiKeyProvider.GoogleMaps, cancellationToken)
        : ValueTask.FromResult(_configuredApiKey);

    public async Task<(double Lat, double Lng, string FormattedAddress)?> GeocodeAsync(string address, CancellationToken cancellationToken = default)
    {
      cancellationToken.ThrowIfCancellationRequested();

      if (string.IsNullOrWhiteSpace(address))
        return null;

      var apiKey = await ResolveApiKeyAsync(cancellationToken);
      var trimmed = address.Trim();
      if (TryParseCoordinatePair(trimmed, out var lat, out var lng))
      {
        if (!GeoMath.IsValidCoordinates(lat, lng))
          return null;

        var formatted = !string.IsNullOrWhiteSpace(apiKey)
          ? await ReverseGeocodeAsync(lat, lng, cancellationToken)
          : null;
        return (lat, lng, !string.IsNullOrWhiteSpace(formatted)
          ? formatted
          : FormattableString.Invariant($"{lat:F5}, {lng:F5}"));
      }

      if (string.IsNullOrWhiteSpace(apiKey))
        return null;

      // Geocode address via Google Maps JavaScript Geocoder to avoid browser CORS restrictions
      _apiKeyRotation?.RecordGoogleMapsBootstrapped(apiKey);
      var runningKey = _apiKeyRotation?.LoadedGoogleMapsKey ?? apiKey;
      var place = await InvokeMapModuleAsync<GeocodeResult>("geocodePlaceName", "Geocoding", runningKey, cancellationToken, trimmed, apiKey);
      if (place != null && GeoMath.IsValidCoordinates(place.Lat, place.Lng))
      {
        return (place.Lat, place.Lng, place.FormattedAddress ?? string.Empty);
      }

      return null;
    }

    public async Task<List<PlaceSuggestion>> GetSuggestionsAsync(string address, CancellationToken cancellationToken = default)
    {
      if (string.IsNullOrWhiteSpace(address))
        return new();

      address = address.Trim();
      if (TryParseCoordinatePair(address, out var latitude, out var longitude))
      {
        if (!GeoMath.IsValidCoordinates(latitude, longitude))
          return new();

        return [new PlaceSuggestion(latitude, longitude, "Latitude, longitude", FormattableString.Invariant($"{latitude}, {longitude}"))];
      }

      try
      {
        var stations = await _stationCatalog.SearchStationsAsync(address, cancellationToken: cancellationToken);
        if (stations.Count > 0)
        {
          return stations
            .Select(l => new PlaceSuggestion(
              l.Latitude,
              l.Longitude,
              l.LocationName ?? l.LocationId ?? string.Empty,
              l.LocationName ?? l.LocationId!,
              l.LocationId))
            .ToList();
        }
      }
      catch (OperationCanceledException)
      {
        throw;
      }
      catch (Exception ex)
      {
        if (_logger.IsEnabled(LogLevel.Debug))
        {
          _logger.LogDebug("Failed to query weather stations for suggestions: {Message}", ex.Message);
        }
      }

      // If no static station matched and API key is present, resolve real place via Google Geocoding
      var apiKey = await ResolveApiKeyAsync(cancellationToken);
      if (!string.IsNullOrWhiteSpace(apiKey))
      {
        var place = await GeocodeAsync(address, cancellationToken);
        if (place != null)
        {
          return [new PlaceSuggestion(place.Value.Lat, place.Value.Lng, place.Value.FormattedAddress, address)];
        }
      }

      return new();
    }

    public async Task<string?> ReverseGeocodeAsync(double lat, double lng, CancellationToken cancellationToken = default)
    {
      cancellationToken.ThrowIfCancellationRequested();

      var apiKey = await ResolveApiKeyAsync(cancellationToken);
      if (string.IsNullOrWhiteSpace(apiKey) || !GeoMath.IsValidCoordinates(lat, lng))
      {
        return null;
      }

      _apiKeyRotation?.RecordGoogleMapsBootstrapped(apiKey);
      var runningKey = _apiKeyRotation?.LoadedGoogleMapsKey ?? apiKey;
      return await InvokeMapModuleAsync<string>("reverseGeocode", "Reverse Geocoding", runningKey, cancellationToken, lat, lng, apiKey);
    }

    private async Task<T?> InvokeMapModuleAsync<
      [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors |
        DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties)] T>(
      string identifier,
      string failureAction,
      string apiKey,
      CancellationToken cancellationToken,
      params object?[] args)
    {
      if (_mapModule is null) return default;

      try
      {
        var module = await _mapModule.TryGetAsync(cancellationToken);
        if (module is not null)
        {
          return await module.InvokeAsync<T?>(identifier, cancellationToken, args);
        }
      }
      catch (OperationCanceledException)
      {
        throw;
      }
      catch (Exception ex)
      {
        if (ex is JSException jsEx && _apiKeyRotation is not null)
        {
          if (TryClassifyGoogleMapsFailure(jsEx.Message, out var failureKind))
          {
            await _apiKeyRotation.ReportFailureAsync(ApiKeyProvider.GoogleMaps, apiKey, failureKind, CancellationToken.None);
          }
        }
        if (_logger.IsEnabled(LogLevel.Debug))
        {
          _logger.LogDebug("{Action} via JS failed: {Message}", failureAction, ex.Message);
        }
      }

      return default;
    }

    internal static bool TryClassifyGoogleMapsFailure(string? message, out ApiKeyFailureKind failureKind)
    {
      if (string.IsNullOrWhiteSpace(message))
      {
        failureKind = default;
        return false;
      }

      if (message.Contains("OVER_QUERY_LIMIT", StringComparison.OrdinalIgnoreCase)
          || message.Contains("RESOURCE_EXHAUSTED", StringComparison.OrdinalIgnoreCase))
      {
        failureKind = ApiKeyFailureKind.QuotaCooldown;
        return true;
      }

      if (message.Contains("REQUEST_DENIED", StringComparison.OrdinalIgnoreCase)
          || message.Contains("PERMISSION_DENIED", StringComparison.OrdinalIgnoreCase)
          || message.Contains("API_KEY", StringComparison.OrdinalIgnoreCase))
      {
        failureKind = ApiKeyFailureKind.AuthQuarantine;
        return true;
      }

      failureKind = default;
      return false;
    }

    private static bool TryParseCoordinatePair(ReadOnlySpan<char> input, out double latitude, out double longitude)
    {
      latitude = 0;
      longitude = 0;
      Span<Range> ranges = stackalloc Range[3];
      int count = input.Contains(',')
        ? input.Split(ranges, ',', StringSplitOptions.TrimEntries)
        : input.SplitAny(ranges, " \t\r\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

      return count == 2
        && double.TryParse(input[ranges[0]], NumberStyles.Float, CultureInfo.InvariantCulture, out latitude)
        && double.TryParse(input[ranges[1]], NumberStyles.Float, CultureInfo.InvariantCulture, out longitude);
    }

    public ValueTask DisposeAsync() => _mapModule?.DisposeAsync() ?? ValueTask.CompletedTask;
  }
}

