using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;

namespace MyTransportAppWASM.Features.Weather;

public partial class Weather : FeatureComponentBase, IDisposable
{
  [Inject] private ILocationService LocationService { get; set; } = default!;
  [Inject] private IUserSettingsService UserSettings { get; set; } = default!;
  [Inject] private ILogger<Weather> Logger { get; set; } = default!;
  [Inject] private IOptions<DefaultLocationOptions> DefaultLocation { get; set; } = default!;
  [Inject] private IJSRuntime JS { get; set; } = default!;

  private IPlaceResolutionService PlaceResolutionService => GetFeatureService<IPlaceResolutionService>();
  private IWeatherPlannerService WeatherPlannerService => GetFeatureService<IWeatherPlannerService>();

  [CascadingParameter] private LanguageService Language { get; set; } = default!;
  [CascadingParameter] private AuthSessionState? AuthState { get; set; }

  [SupplyParameterFromQuery(Name = "lat")]
  public double? QueryLat { get; set; }

  [SupplyParameterFromQuery(Name = "lon")]
  public double? QueryLon { get; set; }

  [SupplyParameterFromQuery(Name = "depart")]
  public string? QueryDepart { get; set; }

  [SupplyParameterFromQuery(Name = "return")]
  public string? QueryReturn { get; set; }

  private (double Lat, double Lon, string? Depart, string? Return)? _appliedQueryKey;
  private WeatherQuery query = new();
  private WeatherPlanResult? plan;
  private readonly HashSet<string> refreshingProviders = new(StringComparer.OrdinalIgnoreCase);
  private DateTime? departureDate = MalaysiaTime.Today;
  private DateTime? returnDate = MalaysiaTime.Today.AddDays(3);
  private bool isLoading, isFetched;
  private bool isLocationPanelExpanded = true;
  private bool isCoordinatesExpanded;
  private bool isSummaryLocationExpanded;
  private string? errorMessage;
  private string locationSearchText = string.Empty;
  private List<FavoritePlace> favoritePlaces = [];
  private UserSettingsSubscription? _favoritePlacesSubscription;
  private bool _isSelectingFavoritePlace;
  private bool _isResettingLocation;
  private bool _isDisposed;
  private readonly CancellationTokenSource _cts = new();

  private static DateTime MinimumForecastDate => MalaysiaTime.Today;
  private static DateTime MaximumForecastDate =>
    MinimumForecastDate.AddDays(WeatherForecastLimits.OpenMeteoForecastDays - 1);
  private DateTime MinimumReturnDate => departureDate?.Date > MinimumForecastDate
    ? departureDate.Value.Date
    : MinimumForecastDate;
  private static string MinimumForecastDateValue => FormatDateInputValue(MinimumForecastDate);
  private static string MaximumForecastDateValue => FormatDateInputValue(MaximumForecastDate);
  private string MinimumReturnDateValue => FormatDateInputValue(MinimumReturnDate);
  private string LocationSourceHint => Language["LocationSourceHintPrefix"]
    + (string.IsNullOrWhiteSpace(query.LocationId) ? string.Empty : $" {Language["MetMalaysiaLocationIdPrefix"]} {query.LocationId}");

  private Task ShowHelpDialog() =>
    _isDisposed ? Task.CompletedTask : JS.TryShowModalAsync("helpDialog");

  public void Dispose()
  {
    _isDisposed = true;
    _favoritePlacesSubscription?.Dispose();
    _cts.Cancel();
    _cts.Dispose();
    GC.SuppressFinalize(this);
  }

  private bool HasValidDeepLinkCoordinates =>
    QueryLat.HasValue && QueryLon.HasValue && GeoMath.IsValidCoordinates(QueryLat.Value, QueryLon.Value);

  protected override async Task OnInitializedAsync()
  {
    InitializeFavoritePlacesSubscription();

    if (HasValidDeepLinkCoordinates)
    {
      return;
    }

    var (initialLat, initialLng) = DefaultLocation.Value.ResolveCoordinates();
    (query.Latitude, query.Longitude) = (initialLat, initialLng);
    try
    {
      var initialQuery = new WeatherQuery { Latitude = initialLat, Longitude = initialLng };
      await WeatherPlannerService.ResolveNearestLocationAsync(initialQuery, updatePlaceName: true, _cts.Token);
      if (_isDisposed || !string.IsNullOrEmpty(locationSearchText) || query.PendingSearchText is not null)
      {
        return;
      }
      query.LocationId = initialQuery.LocationId;
      query.PlaceName = initialQuery.PlaceName;
      locationSearchText = query.PlaceName ?? string.Empty;
    }
    catch (OperationCanceledException)
    {
    }
  }

  protected override async Task OnParametersSetAsync()
  {
    if (_isDisposed)
    {
      return;
    }

    await EnsureFavoritePlacesLoadedAsync();
    if (_isDisposed)
    {
      return;
    }

    await ApplyDeepLinkParametersAsync();
  }

  private async Task LoadPlanAsync()
  {
    if (isLoading) return;

    errorMessage = null;
    isLoading = true;
    StateHasChanged();

    try
    {
      query.Departure = departureDate.HasValue ? MalaysiaTime.At(departureDate.Value) : null;
      query.Return = returnDate.HasValue ? MalaysiaTime.At(returnDate.Value) : null;

      var result = await WeatherPlannerService.GetPlanAsync(query, cancellationToken: _cts.Token);
      if (_isDisposed) return;

      if (!result.IsValid)
      {
        errorMessage = result.ValidationError;
        return;
      }

      // Query parameters updated. Child components will trigger OnParametersSetAsync natively
      plan = result;
      query = result.Query with { };
      // Plan updated. Child components receive pre-shaped results as presentational components.
      locationSearchText = query.PlaceName ?? locationSearchText;
      isFetched = true;
      isLocationPanelExpanded = false;
      isSummaryLocationExpanded = false;
    }
    catch (OperationCanceledException)
    {
    }
    catch (Exception ex)
    {
      Logger.LogWarning(ex, "Failed to load weather forecast plan.");
      if (!_isDisposed)
      {
        errorMessage = Language.GetOrDefault("MapWeatherUnavailable", "Weather unavailable");
      }
    }
    finally
    {
      isLoading = false;
      if (!_isDisposed)
      {
        StateHasChanged();
      }
    }
  }

  private static string ProviderKey(string provider, bool isOutlook) =>
    $"{provider}:{(isOutlook ? "Outlook" : "Realtime")}";

  private static List<WeatherProviderResult> ReplaceProvider(
    IReadOnlyList<WeatherProviderResult> items,
    string provider,
    WeatherProviderResult updated)
  {
    var replaced = false;
    var result = new List<WeatherProviderResult>(items.Count + 1);
    foreach (var item in items)
    {
      if (!replaced && string.Equals(item.Provider, provider, StringComparison.OrdinalIgnoreCase))
      {
        result.Add(updated);
        replaced = true;
      }
      else
      {
        result.Add(item);
      }
    }

    if (!replaced)
    {
      result.Add(updated);
    }

    return result;
  }

  private bool IsRefreshing(string provider, bool isOutlook) =>
    refreshingProviders.Contains(ProviderKey(provider, isOutlook));

  private async Task RefreshProviderAsync(string provider, bool isOutlook)
  {
    if (plan == null) return;
    var targetPlan = plan;
    var key = ProviderKey(provider, isOutlook);
    if (!refreshingProviders.Add(key)) return;
    try
    {
      var updated = await WeatherPlannerService.RefreshProviderAsync(provider, targetPlan.Query, isOutlook, _cts.Token);
      if (_isDisposed) return;
      if (ReferenceEquals(plan, targetPlan))
      {
        plan = isOutlook
          ? targetPlan with { Outlooks = ReplaceProvider(targetPlan.Outlooks, provider, updated) }
          : targetPlan with { Realtime = ReplaceProvider(targetPlan.Realtime, provider, updated) };
      }
    }
    catch (OperationCanceledException)
    {
    }
    catch (Exception ex)
    {
      Logger.LogWarning(ex, "Failed to refresh weather provider {Provider}.", provider);
    }
    finally
    {
      refreshingProviders.Remove(key);
      if (!_isDisposed)
      {
        StateHasChanged();
      }
    }
  }

  private static string FormatDateInputValue(DateTime value) =>
    value.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

  private string DisplayLocation(WeatherQuery value)
  {
    string location = string.IsNullOrWhiteSpace(value.PlaceName) ? Language["CustomLocationLabel"] : value.PlaceName;
    return $"{location} ({value.Latitude:F3}, {value.Longitude:F3})";
  }

  private static string DisplayDateRange(DateTimeOffset? start, DateTimeOffset? end)
  {
    string startText = start.HasValue ? start.Value.ToString("dd MMM", System.Globalization.CultureInfo.CurrentCulture) : "?";
    string endText = end.HasValue ? end.Value.ToString("dd MMM", System.Globalization.CultureInfo.CurrentCulture) : "?";
    return (startText == "?" && endText == "?") ? string.Empty : $"{startText} → {endText}";
  }
}
