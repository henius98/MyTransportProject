using System.Net;
using System.Text;
using Microsoft.Extensions.Options;
using Moq;

namespace MyTransportAppWASM.Tests;

public class WeatherPlannerServiceTests
{
  private static readonly Uri Endpoint = new("https://weather.example.test/forecast");

  [Fact]
  public async Task GetPlanAsync_CoalescesConcurrentRequestsAndLabelsCachedRealtimeForecasts()
  {
    var (service, handler) = CreateHarness(delay: TimeSpan.FromMilliseconds(50));
    var query = KlQuery();

    var plans = await Task.WhenAll(service.GetPlanAsync(query), service.GetPlanAsync(query));
    var cachedPlan = await service.GetPlanAsync(query);

    var first = plans[0].GetRealtime("Open-Meteo")!;
    var second = plans[1].GetRealtime("Open-Meteo")!;
    var cached = cachedPlan.GetRealtime("Open-Meteo")!;

    Assert.Equal(1, handler.RequestCount);
    Assert.Same(first.Periods, second.Periods);
    Assert.Same(first.Periods, cached.Periods);
    Assert.Equal("LIVE", first.Status);
    Assert.Equal("LIVE (Cached)", second.Status);
    Assert.Equal("LIVE (Cached)", cached.Status);
    Assert.Equal(WeatherBadgeTone.Live, first.Tone);
    Assert.Equal(WeatherBadgeTone.Live, cached.Tone);
    Assert.False(first.IsCached);
    Assert.True(second.IsCached);
    Assert.True(cached.IsCached);
  }

  [Fact]
  public async Task GetPlanAsync_PreservesFailureStatusAndCachesBriefly()
  {
    var clock = new TestClock();
    var (service, handler) = CreateHarness(
        status: HttpStatusCode.ServiceUnavailable,
        json: "{}",
        utcNow: () => clock.UtcNow);
    var query = KlQuery();

    var first = (await service.GetPlanAsync(query)).GetRealtime("Open-Meteo")!;
    clock.Advance(TimeSpan.FromSeconds(20));
    var second = (await service.GetPlanAsync(query)).GetRealtime("Open-Meteo")!;
    clock.Advance(TimeSpan.FromSeconds(11));
    var refreshed = (await service.GetPlanAsync(query)).GetRealtime("Open-Meteo")!;

    Assert.Equal(2, handler.RequestCount);
    Assert.Equal("HTTP 503", first.Status);
    Assert.Equal("HTTP 503 (Cached)", second.Status);
    Assert.Equal("HTTP 503", refreshed.Status);
    Assert.Equal(WeatherBadgeTone.Error, first.Tone);
    Assert.Equal(WeatherBadgeTone.Error, second.Tone);
    Assert.False(refreshed.IsCached);
  }

  [Fact]
  public async Task GetPlanAsync_ExpiresRealtimeAfterLiveTtl()
  {
    var clock = new TestClock();
    var (service, handler) = CreateHarness(utcNow: () => clock.UtcNow);
    var query = KlQuery();

    var initial = (await service.GetPlanAsync(query)).GetRealtime("Open-Meteo")!;
    clock.Advance(TimeSpan.FromSeconds(599));
    var cached = (await service.GetPlanAsync(query)).GetRealtime("Open-Meteo")!;
    clock.Advance(TimeSpan.FromSeconds(1));
    var refreshed = (await service.GetPlanAsync(query)).GetRealtime("Open-Meteo")!;

    Assert.Equal(2, handler.RequestCount);
    Assert.False(initial.IsCached);
    Assert.True(cached.IsCached);
    Assert.False(refreshed.IsCached);
  }

  [Fact]
  public async Task GetNextHoursForecastAsync_SharesSingleOpenMeteoRequestWithGetPlanAsync()
  {
    var options = new WeatherOptions
    {
      OpenMeteo = new()
      {
        Enabled = true,
        Name = "Open-Meteo",
        Source = "open-meteo.com",
        BaseUrl = "https://weather.example.test/open-meteo",
        Endpoints = new()
        {
          ["Realtime"] = "?latitude={lat}&longitude={lon}&forecast_hours={forecast_hours}"
        }
      }
    };
    const string fourHourJson = """
      {
        "hourly": {
          "time": ["2026-12-14T10:00:00+08:00", "2026-12-14T11:00:00+08:00", "2026-12-14T12:00:00+08:00", "2026-12-14T13:00:00+08:00"],
          "temperature_2m": [30, 31, 32, 29],
          "precipitation_probability": [10, 20, 60, 80],
          "weather_code": [1, 2, 61, 95]
        }
      }
      """;
    var handler = new CountingHandler(HttpStatusCode.OK, fourHourJson);
    using var client = new HttpClient(handler);
    var service = CreateService(client, options);
    var query = KlQuery();

    var plan = await service.GetPlanAsync(query);
    var nextHours = await service.GetNextHoursForecastAsync(query, hours: 4);

    Assert.Equal(1, handler.RequestCount);
    Assert.Single(plan.GetRealtime("Open-Meteo")!.Periods);
    Assert.Equal(4, nextHours.Periods.Count);
    Assert.True(nextHours.IsCached);
  }

  [Fact]
  public async Task GetPlanAsync_SingaporeNea_SharesOneHttpFetchAcrossAreas()
  {
    var options = new WeatherOptions
    {
      SingaporeNEA = new()
      {
        Enabled = true,
        Name = "Singapore NEA",
        Source = "data.gov.sg",
        BaseUrl = "https://weather.example.test/singapore",
        Endpoints = new()
        {
          ["Realtime"] = "/two-hr-forecast"
        }
      }
    };
    const string neaJson = """
      {
        "data": {
          "area_metadata": [
            { "name": "Jurong West", "label_location": { "latitude": 1.3404, "longitude": 103.7090 } },
            { "name": "Changi", "label_location": { "latitude": 1.3570, "longitude": 103.9870 } }
          ],
          "items": [
            {
              "valid_period": { "start": "2026-12-14T10:00:00+08:00", "end": "2026-12-14T12:00:00+08:00" },
              "forecasts": [
                { "area": "Jurong West", "forecast": "Thundery Showers" },
                { "area": "Changi", "forecast": "Fair (Day)" }
              ]
            }
          ]
        }
      }
      """;
    var handler = new CountingHandler(HttpStatusCode.OK, neaJson);
    using var client = new HttpClient(handler);
    var service = CreateService(client, options);

    var jurong = (await service.GetPlanAsync(new WeatherQuery { Latitude = 1.34, Longitude = 103.71 })).GetRealtime("Singapore NEA")!;
    var changi = (await service.GetPlanAsync(new WeatherQuery { Latitude = 1.36, Longitude = 103.99 })).GetRealtime("Singapore NEA")!;

    Assert.Equal(1, handler.RequestCount);
    Assert.Equal("Jurong West", Assert.Single(jurong.Periods).Label);
    Assert.Equal("Thundery Showers", jurong.Periods[0].Summary);
    Assert.Equal("Changi", Assert.Single(changi.Periods).Label);
    Assert.Equal("Fair (Day)", changi.Periods[0].Summary);
  }

  [Theory]
  [InlineData(false, "?current_weather=true", "LIVE")]
  [InlineData(false, "", "LIVE")]
  [InlineData(true, "", "FORECAST")]
  public async Task GetPlanAsync_AssignsStatusForWeatherType(
      bool isOutlook,
      string querySuffix,
      string expectedStatus)
  {
    var (service, _) = CreateHarness(BuildSingleProviderOptions(querySuffix));
    var query = KlQuery(@return: isOutlook ? MalaysiaTime.At(MalaysiaTime.Today.AddDays(1)) : null);

    var plan = await service.GetPlanAsync(query);
    var result = isOutlook ? plan.GetOutlook("Open-Meteo")! : plan.GetRealtime("Open-Meteo")!;

    Assert.Equal(expectedStatus, result.Status);
  }

  [Fact]
  public async Task GetPlanAsync_CachesOutlookSeparatelyFromRealtime()
  {
    var (service, handler) = CreateHarness();
    var fullQuery = KlQuery(@return: MalaysiaTime.At(MalaysiaTime.Today.AddDays(1)));

    await service.GetPlanAsync(KlQuery());
    var outlook = (await service.GetPlanAsync(fullQuery)).GetOutlook("Open-Meteo")!;
    var cachedOutlook = (await service.GetPlanAsync(fullQuery)).GetOutlook("Open-Meteo")!;

    Assert.Equal(2, handler.RequestCount);
    Assert.Equal("FORECAST", outlook.Status);
    Assert.False(outlook.IsCached);
    Assert.Equal("FORECAST (Cached)", cachedOutlook.Status);
    Assert.True(cachedOutlook.IsCached);
  }

  [Fact]
  public async Task GetPlanAsync_PreservesMetMalaysiaDayPartLabels()
  {
    var (service, _) = CreateHarness(BuildMetMalaysiaOptions(), "[" + BuildMetMalaysiaDayJson(0) + "]");

    var plan = await service.GetPlanAsync(KlQuery("Ds001", @return: MalaysiaTime.At(MalaysiaTime.Today.AddDays(1))));
    var outlook = plan.GetOutlook("MetMalaysia")!;

    Assert.Collection(
        outlook.Periods,
        morning => Assert.Equal("Pagi", morning.Label),
        afternoon => Assert.Equal("Petang", afternoon.Label),
        night => Assert.Equal("Malam", night.Label));
  }

  [Fact]
  public async Task GetPlanAsync_RetainsAll14DaysOfMetMalaysiaPeriodsWhenThreePeriodsPerDay()
  {
    var metJson = "[" + string.Join(",", Enumerable.Range(0, 15).Select(BuildMetMalaysiaDayJson)) + "]";
    var (service, _) = CreateHarness(BuildMetMalaysiaOptions(), metJson);

    var plan = await service.GetPlanAsync(KlQuery("Ds001", @return: MalaysiaTime.At(MalaysiaTime.Today.AddDays(13))));
    var outlook = plan.GetOutlook("MetMalaysia")!;

    Assert.Equal(42, outlook.Periods.Count);
    Assert.Equal(14, outlook.Periods.Select(p => MalaysiaTime.Convert(p.Time).Date).Distinct().Count());
  }

  [Fact]
  public async Task GetHourlyForecastAsync_ExpiresOutlookAfterThreeHours()
  {
    var clock = new TestClock();
    var (service, handler) = CreateHarness(utcNow: () => clock.UtcNow);
    var query = KlQuery();
    var date = new DateTime(2026, 8, 26);

    await service.GetHourlyForecastAsync(query, date);
    clock.Advance(TimeSpan.FromHours(2) + TimeSpan.FromMinutes(59));
    var cached = await service.GetHourlyForecastAsync(query, date);
    clock.Advance(TimeSpan.FromMinutes(2));
    var refreshed = await service.GetHourlyForecastAsync(query, date);

    Assert.Equal(2, handler.RequestCount);
    Assert.True(cached.IsCached);
    Assert.False(refreshed.IsCached);
  }

  [Fact]
  public async Task GetPlanAsync_UsesCanonicalAdapterName_WhenOptionsNameIsBlank()
  {
    var options = BuildTestWeatherOptions();
    options.OpenMeteo.Name = "";
    var (service, _) = CreateHarness(options);
    var query = KlQuery(@return: MalaysiaTime.At(MalaysiaTime.Today.AddDays(1)));

    var plan = await service.GetPlanAsync(query);

    Assert.NotNull(plan.GetRealtime("Open-Meteo"));
    Assert.NotNull(plan.GetOutlook("Open-Meteo"));
    var refreshed = await service.RefreshProviderAsync("Open-Meteo", query, isOutlook: false);
    Assert.Equal("Open-Meteo", refreshed.Provider);
  }

  [Fact]
  public async Task GetHourlyForecastAsync_ForceRefreshBypassesCachedProviderResult()
  {
    var (service, handler) = CreateHarness();
    var query = KlQuery();
    var date = new DateTime(2026, 8, 26);

    var initial = await service.GetHourlyForecastAsync(query, date);
    var cached = await service.GetHourlyForecastAsync(query, date);
    var refreshed = await service.GetHourlyForecastAsync(query, date, forceRefresh: true);

    Assert.Equal(2, handler.RequestCount);
    Assert.False(initial.IsCached);
    Assert.True(cached.IsCached);
    Assert.False(refreshed.IsCached);
    Assert.Equal("FORECAST", refreshed.Status);
  }

  [Fact]
  public async Task GetPlanAsync_TimesOutWhileReadingResponseBody()
  {
    using var client = new HttpClient(new HangingContentHandler())
    {
      Timeout = TimeSpan.FromMilliseconds(50)
    };
    var service = CreateService(client, BuildSingleProviderOptions());

    var plan = await service
        .GetPlanAsync(KlQuery())
        .WaitAsync(TimeSpan.FromSeconds(2));

    Assert.Equal("Unavailable", plan.GetRealtime("Open-Meteo")!.Status);
  }

  [Fact]
  public async Task GetPlanAsync_ReturnsConsolidatedPlan_WithRealtimeAndOutlooks()
  {
    var (service, _) = CreateHarness(BuildTestWeatherOptions());
    var query = KlQuery(
        "Ds001",
        MalaysiaTime.At(MalaysiaTime.Today),
        MalaysiaTime.At(MalaysiaTime.Today.AddDays(3)));

    var plan = await service.GetPlanAsync(query);

    Assert.NotNull(plan);
    Assert.Equal(query, plan.Query);
    Assert.Equal(2, plan.Realtime.Count);
    Assert.Equal(2, plan.Outlooks.Count);
    Assert.NotNull(plan.GetRealtime("MetMalaysia"));
    Assert.NotNull(plan.GetRealtime("Open-Meteo"));
    Assert.Null(plan.GetRealtime("Singapore NEA"));
    Assert.NotNull(plan.GetOutlook("MetMalaysia"));
    Assert.NotNull(plan.GetOutlook("Open-Meteo"));
    Assert.Null(plan.GetOutlook("Singapore NEA"));
  }

  [Fact]
  public async Task GetPlanAsync_GeoBoundsSingaporeNea_IncludedWhenInBounds_ExcludedWhenOutside()
  {
    var (service, _) = CreateHarness(BuildTestWeatherOptions());
    var nextDay = MalaysiaTime.At(MalaysiaTime.Today.AddDays(1));
    var singaporeQuery = new WeatherQuery { Latitude = 1.3521, Longitude = 103.8198, Return = nextDay };

    var singaporePlan = await service.GetPlanAsync(singaporeQuery);
    var klPlan = await service.GetPlanAsync(KlQuery(@return: nextDay));

    Assert.NotNull(singaporePlan.GetRealtime("Singapore NEA"));
    Assert.NotNull(singaporePlan.GetOutlook("Singapore NEA"));
    Assert.Null(klPlan.GetRealtime("Singapore NEA"));
    Assert.Null(klPlan.GetOutlook("Singapore NEA"));
  }

  [Fact]
  public async Task GetHourlyForecastAsync_FiltersAndSortsPeriodsForRequestedDate()
  {
    const string hourlyJson = """
            {
              "hourly": {
                "time": [
                  "2026-08-26T10:00:00+08:00",
                  "2026-08-26T08:00:00+08:00",
                  "2026-08-27T08:00:00+08:00"
                ],
                "temperature_2m": [31.5, 28.0, 29.0],
                "precipitation_probability": [50, 10, 0],
                "weather_code": [2, 1, 0]
              }
            }
            """;
    var (service, _) = CreateHarness(BuildTestWeatherOptions(), hourlyJson);
    var targetDate = new DateTime(2026, 8, 26);

    var result = await service.GetHourlyForecastAsync(KlQuery(), targetDate);
    var slices = result.Periods;

    Assert.Equal(2, slices.Count);
    Assert.Equal(28.0, slices[0].TemperatureC);
    Assert.Equal(31.5, slices[1].TemperatureC);
    Assert.All(slices, s => Assert.Equal(targetDate.Date, MalaysiaTime.Convert(s.Time).Date));
  }

  [Fact]
  public async Task RefreshProviderAsync_RefreshesOnlySpecifiedProvider()
  {
    var (service, handler) = CreateHarness(BuildTestWeatherOptions());
    var query = KlQuery();

    var result = await service.RefreshProviderAsync("Open-Meteo", query, isOutlook: false);

    Assert.Equal("Open-Meteo", result.Provider);
    Assert.Equal(1, handler.RequestCount);

    await Assert.ThrowsAsync<ArgumentException>(() =>
        service.RefreshProviderAsync("UnknownProvider", query, isOutlook: false));
  }

  [Fact]
  public async Task GetPlanAsync_EvictsExpiredBeforeOldestLiveEntryAtCacheCapacity()
  {
    var clock = new TestClock();
    var (service, handler) = CreateHarness(
        BuildSingleProviderOptions("?lat={lat}&lon={lon}"),
        utcNow: () => clock.UtcNow);
    var cap = WeatherPlannerService.MaxCacheEntries;
    static WeatherQuery QueryAt(int index) => new() { Latitude = 3.0 + index * 0.01, Longitude = 101.0 };

    // Entry 0 is an outlook (3h TTL); entry 1 is realtime (10m TTL); entries 2..cap-1 are outlooks (3h TTL).
    var baseDate = new DateTime(2026, 8, 26);
    await service.GetHourlyForecastAsync(QueryAt(0), baseDate);
    await service.GetPlanAsync(QueryAt(1));
    for (var i = 2; i < cap; i++)
    {
      await service.GetHourlyForecastAsync(QueryAt(i), baseDate);
    }
    Assert.Equal(cap, handler.RequestCount);

    // Advance 11 minutes so only realtime entry 1 expires, then insert a new entry.
    clock.Advance(TimeSpan.FromMinutes(11));
    await service.GetHourlyForecastAsync(QueryAt(cap), baseDate);
    Assert.Equal(cap + 1, handler.RequestCount);

    // Entry 0 must still be cached because expired entry 1 was evicted instead of oldest live entry 0.
    var entry0Cached = await service.GetHourlyForecastAsync(QueryAt(0), baseDate);
    Assert.True(entry0Cached.IsCached);
    Assert.Equal(cap + 1, handler.RequestCount);

    // Now all entries are live; adding one more evicts the oldest live entry (entry 0).
    await service.GetHourlyForecastAsync(QueryAt(cap + 1), baseDate);
    Assert.Equal(cap + 2, handler.RequestCount);

    var entry0Reloaded = await service.GetHourlyForecastAsync(QueryAt(0), baseDate);
    Assert.False(entry0Reloaded.IsCached);
    Assert.Equal(cap + 3, handler.RequestCount);
  }

  private static WeatherQuery KlQuery(
      string? locationId = null,
      DateTimeOffset? departure = null,
      DateTimeOffset? @return = null) => new()
      {
        Latitude = 3.139,
        Longitude = 101.6869,
        LocationId = locationId,
        Departure = departure,
        Return = @return
      };

  private static string BuildMetMalaysiaDayJson(int offset) => $$"""
        {
          "date": "{{MalaysiaTime.Today.AddDays(offset):yyyy-MM-dd}}T00:00:00Z",
          "morning_forecast": "Tiada hujan",
          "afternoon_forecast": "Ribut petir di beberapa tempat",
          "night_forecast": "Tiada hujan"
        }
        """;

  private static WeatherOptions BuildMetMalaysiaOptions() => new()
  {
    MetMalaysia = new()
    {
      Enabled = true,
      Name = "MetMalaysia",
      Source = "data.gov.my",
      BaseUrl = Endpoint.AbsoluteUri,
      Endpoints = string.Empty
    }
  };

  private static (WeatherPlannerService Service, CountingHandler Handler) CreateHarness(
      WeatherOptions? weatherOptions = null,
      string json = WeatherJson,
      HttpStatusCode status = HttpStatusCode.OK,
      TimeSpan delay = default,
      Func<DateTimeOffset>? utcNow = null)
  {
    var handler = new CountingHandler(status, json, delay);
    var service = CreateService(new HttpClient(handler), weatherOptions ?? BuildSingleProviderOptions(), utcNow);
    return (service, handler);
  }

  private static WeatherOptions BuildSingleProviderOptions(string endpointSuffix = "") => new()
  {
    OpenMeteo = new()
    {
      Enabled = true,
      Name = "Open-Meteo",
      Source = "test",
      BaseUrl = Endpoint.AbsoluteUri,
      Endpoints = new()
      {
        ["Realtime"] = endpointSuffix,
        ["Outlook"] = endpointSuffix,
        ["Hourly"] = endpointSuffix
      }
    }
  };

  private static WeatherOptions BuildTestWeatherOptions() => new()
  {
    MetMalaysia = new()
    {
      Enabled = true,
      Name = "MetMalaysia",
      Source = "data.gov.my",
      BaseUrl = "https://weather.example.test/met",
      Endpoints = "?contains={location_id}"
    },
    OpenMeteo = new()
    {
      Enabled = true,
      Name = "Open-Meteo",
      Source = "open-meteo.com",
      BaseUrl = "https://weather.example.test/openmeteo",
      Endpoints = new()
      {
        ["Realtime"] = "?lat={lat}&lon={lon}",
        ["Outlook"] = "?lat={lat}&lon={lon}&daily=true",
        ["Hourly"] = "?lat={lat}&lon={lon}&start_date={date}&end_date={date}&timezone={timezone}"
      }
    },
    SingaporeNEA = new()
    {
      Enabled = true,
      Name = "Singapore NEA",
      Source = "data.gov.sg",
      BaseUrl = "https://weather.example.test/singapore",
      Endpoints = new()
      {
        ["Realtime"] = "/two-hr-forecast",
        ["Outlook"] = "/four-day-outlook"
      }
    }
  };

  private static WeatherPlannerService CreateService(
      HttpClient client,
      WeatherOptions? weatherOptions = null,
      Func<DateTimeOffset>? utcNow = null) =>
      new(client, Options.Create(new CacheExpirationOptions
      {
        Weather = new()
        {
          LiveSeconds = 600,
          OutlookSeconds = 10800,
          FallbackSeconds = 30
        }
      }), Options.Create(weatherOptions ?? new WeatherOptions()), utcNow: utcNow);

  private const string WeatherJson = """
        {
          "hourly": {
            "time": ["2026-08-26T00:00:00Z"],
            "temperature_2m": [30],
            "precipitation_probability": [40],
            "weather_code": [2]
          }
        }
        """;

  private sealed class CountingHandler(
      HttpStatusCode statusCode,
      string responseBody,
      TimeSpan delay = default) : HttpMessageHandler
  {
    private int _requestCount;

    public int RequestCount => Volatile.Read(ref _requestCount);

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
      Interlocked.Increment(ref _requestCount);
      if (delay > TimeSpan.Zero)
      {
        await Task.Delay(delay, cancellationToken);
      }

      return new HttpResponseMessage(statusCode)
      {
        Content = new StringContent(responseBody, Encoding.UTF8, "application/json")
      };
    }
  }

  private sealed class TestClock
  {
    public DateTimeOffset UtcNow { get; private set; } =
        new(2026, 9, 20, 0, 0, 0, TimeSpan.Zero);

    public void Advance(TimeSpan duration) => UtcNow += duration;
  }

  private sealed class HangingContentHandler : HttpMessageHandler
  {
    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
          Content = new StreamContent(new HangingReadStream())
        });
  }

  [Fact]
  public async Task GetPlanAsync_WeatherProviders_RotateApiKeysOnAuthOrQuotaErrorAndFallbackToPublic()
  {
    var seenNeaHeaders = new List<string?>();
    var seenMetHeaders = new List<string?>();
    var handler = new DelegateHttpHandler(request =>
    {
      var uri = request.RequestUri!.AbsoluteUri;
      if (uri.Contains("nea.example.test"))
      {
        var key = request.Headers.TryGetValues("x-api-key", out var vals) ? vals.FirstOrDefault() : null;
        seenNeaHeaders.Add(key);
        if (key == "nea-bad-401") return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        if (key == "nea-quota-429") return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
          Content = new StringContent("""{"data":{"area_metadata":[{"name":"Woodlands","label_location":{"latitude":1.43,"longitude":103.78}}],"items":[{"update_timestamp":"2026-12-29T10:00:00+08:00","forecasts":[{"area":"Woodlands","forecast":"Fair"}]}]}}""")
        };
      }

      if (uri.Contains("met.example.test"))
      {
        var auth = request.Headers.TryGetValues("Authorization", out var vals) ? vals.FirstOrDefault() : null;
        seenMetHeaders.Add(auth);
        if (auth == "Token met-bad-403") return new HttpResponseMessage(HttpStatusCode.Forbidden);
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
          Content = new StringContent("""[{"date":"2026-12-29","morning_forecast":"Cerah","afternoon_forecast":"Cerah","night_forecast":"Cerah","min_temp":25,"max_temp":33}]""")
        };
      }

      return new HttpResponseMessage(HttpStatusCode.NotFound);
    });

    var userSettings = new Mock<IUserSettingsService>();
    var stored = new UserSettings();
    userSettings.Setup(s => s.GetSettingsAsync()).ReturnsAsync(() => stored);
    userSettings.Setup(s => s.UpdateApiKeysAsync(It.IsAny<ApiKeyRotationSettings>()))
      .Callback<ApiKeyRotationSettings>(keys => stored = stored with { ApiKeys = ApiKeyRotationSettings.DeepCopy(keys) })
      .Returns(Task.CompletedTask);

    var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build();
    using var rotation = new ApiKeyRotationService(config, userSettings.Object);
    await rotation.AddKeyAsync(ApiKeyProvider.SingaporeNea, "NEA Bad", "nea-bad-401");
    await rotation.AddKeyAsync(ApiKeyProvider.SingaporeNea, "NEA Quota", "nea-quota-429");
    await rotation.AddKeyAsync(ApiKeyProvider.MetMalaysia, "Met Bad", "met-bad-403");

    var options = new WeatherOptions
    {
      MetMalaysia = new()
      {
        Enabled = true,
        Name = "MetMalaysia",
        Source = "data.gov.my",
        BaseUrl = "https://met.example.test/forecast",
        Endpoints = "?loc={location_id}"
      },
      SingaporeNEA = new()
      {
        Enabled = true,
        Name = "Singapore NEA",
        Source = "data.gov.sg",
        BaseUrl = "https://nea.example.test",
        Endpoints = new() { ["Realtime"] = "/two-hr" }
      }
    };

    using var client = new HttpClient(handler);
    var cache = Options.Create(new CacheExpirationOptions
    {
      Weather = new WeatherCacheExpirationOptions
      {
        LiveSeconds = 600,
        OutlookSeconds = 10800,
        FallbackSeconds = 30
      }
    });
    var service = new WeatherPlannerService(client, cache, Options.Create(options), apiKeyRotation: rotation);

    var plan = await service.GetPlanAsync(new WeatherQuery { Latitude = 1.43, Longitude = 103.78, LocationId = "Ds058" });

    Assert.Equal(["nea-bad-401", "nea-quota-429", null], seenNeaHeaders);
    Assert.Equal(["Token met-bad-403", null], seenMetHeaders);
    Assert.Equal(WeatherBadgeTone.Live, plan.GetRealtime("Singapore NEA")!.Tone);
    Assert.Equal(WeatherBadgeTone.Live, plan.GetRealtime("MetMalaysia")!.Tone);
  }

  private sealed class DelegateHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
  {
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
      Task.FromResult(responder(request));
  }

  private sealed class HangingReadStream : Stream
  {
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
      get => throw new NotSupportedException();
      set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException();

    public override Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken) =>
        WaitForCancellationAsync(cancellationToken);

    public override ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default) =>
        new(WaitForCancellationAsync(cancellationToken));

    private static async Task<int> WaitForCancellationAsync(CancellationToken cancellationToken)
    {
      await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
      return 0;
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
  }
}
