
namespace MyTransportAppWASM.Features.Weather.Services
{
  public interface IWeatherPlannerService
  {
    Task<WeatherPlanResult> GetPlanAsync(
      WeatherQuery query,
      bool forceRefresh = false,
      CancellationToken cancellationToken = default);

    Task<WeatherProviderResult> RefreshProviderAsync(
      string providerName,
      WeatherQuery query,
      bool isOutlook,
      CancellationToken cancellationToken = default);

    Task<WeatherProviderResult> GetHourlyForecastAsync(
      WeatherQuery query,
      DateTime targetDate,
      bool forceRefresh = false,
      CancellationToken cancellationToken = default);

    Task<WeatherProviderResult> GetNextHoursForecastAsync(
      WeatherQuery query,
      int hours = 4,
      bool forceRefresh = false,
      CancellationToken cancellationToken = default);

    Task ResolveNearestLocationAsync(
      WeatherQuery query,
      bool updatePlaceName = false,
      CancellationToken cancellationToken = default);
  }
}
