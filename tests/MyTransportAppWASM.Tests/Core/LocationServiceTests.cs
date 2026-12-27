using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;
using Moq;

namespace MyTransportAppWASM.Tests;

public class LocationServiceTests
{
  private sealed class OffsetTimeProvider : TimeProvider
  {
    private long _timestamp;
    public OffsetTimeProvider(long initialTimestamp = 1_000_000) => _timestamp = initialTimestamp;
    public override long GetTimestamp() => _timestamp;
    public void Advance(TimeSpan duration) => _timestamp += (long)(duration.TotalSeconds * TimestampFrequency);
  }

  [Fact]
  public async Task GetCurrentLocationAsync_ReturnsCachedLocation_WhenWithinMaxAge()
  {
    var (service, js, _) = CreateService();
    service.UpdateLocation(3.139, 101.6869, 10.0);

    var loc = await service.GetCurrentLocationAsync(forceRefresh: false);

    Assert.NotNull(loc);
    Assert.Equal(3.139, loc.Latitude);
    Assert.Equal(101.6869, loc.Longitude);
    js.Verify(j => j.InvokeAsync<IJSObjectReference>(It.IsAny<string>(), It.IsAny<object[]>()), Times.Never);
  }

  [Fact]
  public async Task GetCurrentLocationAsync_ReFetches_WhenCacheExpired()
  {
    var timeProvider = new OffsetTimeProvider();
    var (service, _, geoModule) = CreateService(timeProvider: timeProvider, fetchedLocation: new Location(3.150, 101.700, 5.0));
    service.UpdateLocation(3.139, 101.6869, 10.0);

    // Advance 61 seconds (exceeding 60-second cache max age)
    timeProvider.Advance(TimeSpan.FromSeconds(61));

    var loc = await service.GetCurrentLocationAsync(forceRefresh: false);

    Assert.NotNull(loc);
    Assert.Equal(3.150, loc.Latitude);
    Assert.Equal(101.700, loc.Longitude);
    VerifyGetUserLocationCalledWith(geoModule, new GeolocationRequestOptions
    {
      CacheMaxAge = 60_000,
      UseCache = true,
      EnableHighAccuracy = false
    });
  }

  [Fact]
  public async Task GetCurrentLocationAsync_WithForceRefresh_BypassesCacheEvenWhenFresh()
  {
    var (service, _, geoModule) = CreateService(fetchedLocation: new Location(3.200, 101.750, 8.0));
    service.UpdateLocation(3.139, 101.6869, 10.0);

    var loc = await service.GetCurrentLocationAsync(forceRefresh: true);

    Assert.NotNull(loc);
    Assert.Equal(3.200, loc.Latitude);
    Assert.Equal(101.750, loc.Longitude);
    VerifyGetUserLocationCalledWith(geoModule, new GeolocationRequestOptions
    {
      CacheMaxAge = 0,
      UseCache = false,
      EnableHighAccuracy = true
    });
  }

  [Fact]
  public async Task GetCurrentLocationAsync_HydratesLastKnownLocationFromCachedStorage_BeforeLiveLookupCompletes()
  {
    var liveTcs = new TaskCompletionSource<Location?>(TaskCreationOptions.RunContinuationsAsynchronously);
    var (service, _, geoModule) = CreateService(importModule: true);
    geoModule.Setup(m => m.InvokeAsync<Location?>("getCachedLocation", It.IsAny<object[]>()))
        .ReturnsAsync(new Location(5.4141, 100.3288, 25.0));
    geoModule.Setup(m => m.InvokeAsync<Location?>("getUserLocation", It.IsAny<object[]>()))
        .Returns(() => new ValueTask<Location?>(liveTcs.Task));

    var pendingTask = service.GetCurrentLocationAsync(forceRefresh: false);

    // Even while live GPS is still pending, LastKnownLocation is already hydrated from localStorage cache
    Assert.NotNull(service.LastKnownLocation);
    Assert.Equal(5.4141, service.LastKnownLocation.Latitude);
    Assert.Equal(100.3288, service.LastKnownLocation.Longitude);

    liveTcs.SetResult(null);
    Assert.Null(await pendingTask);
    Assert.Equal(5.4141, service.LastKnownLocation.Latitude);
  }

  [Fact]
  public void LocationService_Throws_WhenGeolocationSecondsIsZeroOrNegative() =>
      Assert.Throws<InvalidOperationException>(() => CreateService(geolocationSeconds: 0));

  [Theory]
  [InlineData(typeof(GeolocationRequestOptions))]
  [InlineData(typeof(LatLngCoordinates))]
  [InlineData(typeof(Location))]
  public void JsInteropDto_HasPublicParameterlessConstructor_ForTrimmedJsonSerialization(Type dtoType)
  {
    Assert.NotNull(dtoType.GetConstructor(Type.EmptyTypes));
  }

  [Fact]
  public void GeolocationDtos_RoundTrip_WithWebJsonOptions()
  {
    var webOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
    var request = new GeolocationRequestOptions
    {
      CacheMaxAge = 60_000,
      UseCache = true,
      EnableHighAccuracy = false
    };

    var requestJson = JsonSerializer.Serialize<object>(request, webOptions);
    Assert.Equal("""{"cacheMaxAge":60000,"useCache":true,"enableHighAccuracy":false}""", requestJson);

    var location = JsonSerializer.Deserialize<Location>(
      """{"latitude":3.139,"longitude":101.6869,"accuracy":12.5}""",
      webOptions);
    Assert.Equal(new Location(3.139, 101.6869, 12.5), location);

    var coordsJson = JsonSerializer.Serialize<object>(new LatLngCoordinates(3.139, 101.6869), webOptions);
    Assert.Equal("""{"lat":3.139,"lng":101.6869}""", coordsJson);
    var coords = JsonSerializer.Deserialize<LatLngCoordinates>(coordsJson, webOptions);
    Assert.Equal(new LatLngCoordinates(3.139, 101.6869), coords);
  }

  private static void VerifyGetUserLocationCalledWith(
      Mock<IJSObjectReference> geoModule,
      GeolocationRequestOptions expectedOptions) =>
      geoModule.Verify(
        m => m.InvokeAsync<Location?>(
          "getUserLocation",
          It.Is<object[]>(args => args.Length == 1 && expectedOptions.Equals(args[0]))),
        Times.Once);

  private static (LocationService Service, Mock<IJSRuntime> Js, Mock<IJSObjectReference> Module) CreateService(
      int geolocationSeconds = 60,
      TimeProvider? timeProvider = null,
      bool importModule = false,
      Location? fetchedLocation = null)
  {
    var js = new Mock<IJSRuntime>();
    var module = new Mock<IJSObjectReference>();
    if (importModule || fetchedLocation is not null)
    {
      js.Setup(j => j.InvokeAsync<IJSObjectReference>("import", It.IsAny<object[]>()))
          .ReturnsAsync(module.Object);
    }
    if (fetchedLocation is not null)
    {
      module.Setup(m => m.InvokeAsync<Location?>("getUserLocation", It.IsAny<object[]>()))
          .ReturnsAsync(fetchedLocation);
    }

    var options = Options.Create(new CacheExpirationOptions
    {
      Map = new MapCacheExpirationOptions { GeolocationSeconds = geolocationSeconds }
    });
    return (new LocationService(js.Object, options, timeProvider), js, module);
  }
}
