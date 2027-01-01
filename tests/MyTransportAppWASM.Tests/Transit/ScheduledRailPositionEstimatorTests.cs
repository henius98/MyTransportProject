namespace MyTransportAppWASM.Tests;

public sealed class ScheduledRailPositionEstimatorTests
{
  private static readonly TransportProvider RapidRail = new(
    "Rapid Rail KL",
    "",
    3.139,
    101.6869,
    60.0,
    "Rail",
    new TransportStaticData("https://worker.example/rapid-rail-kl", "/data/routes", "/map", "/data/frequencies"));

  [Fact]
  public void EstimateVehicles_FollowsCurvedShapeAndComputesBearingAndSpeed()
  {
    // L-shaped track: (3.00, 101.00) -> (3.00, 101.02) -> (3.02, 101.02)
    // Halfway in time should sit near the corner (3.00, 101.02), NOT on the straight diagonal (3.01, 101.01).
    const string mapGeoJson = """
      {
        "type": "FeatureCollection",
        "features": [
          {
            "type": "Feature",
            "geometry": {
              "type": "LineString",
              "coordinates": [[101.00, 3.00], [101.02, 3.00], [101.02, 3.02]]
            },
            "properties": {
              "kind": "route",
              "route_id": "KJ",
              "shape_id": "shp_KJ_0",
              "trip_ids": ["KJL_MonFri_0"],
              "route_short_name": "KJL"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.00, 3.00] },
            "properties": {
              "kind": "stop", "route_id": "KJ", "stop_id": "S1",
              "trip_ids": ["KJL_MonFri_0"],
              "arrival_times": "06:00:00"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.02, 3.02] },
            "properties": {
              "kind": "stop", "route_id": "KJ", "stop_id": "S2",
              "trip_ids": ["KJL_MonFri_0"],
              "arrival_times": "06:03:20"
            }
          }
        ]
      }
      """;

    IReadOnlyList<StaticFrequency> frequencies =
    [
      new("KJL_MonFri_0", "6:00:00", "7:00:00", 600)
    ];

    var network = ScheduledRailPositionEstimator.CompileForServiceDay(mapGeoJson, frequencies);

    // Wednesday 2026-06-03 at 06:01:40 MYT (100s after 06:00:00 departure = 50% of 200s segment)
    var now = new DateTimeOffset(2026, 6, 3, 6, 1, 40, MalaysiaTime.Offset);
    var vehicles = ScheduledRailPositionEstimator.EstimateVehicles(network, RapidRail, now);

    var train = Assert.Single(vehicles);
    Assert.True(train.IsEstimated);
    Assert.Equal("Rapid Rail KL", train.ProviderName);
    Assert.Equal("LRT", train.TransportType);
    Assert.Equal("KJ", train.RouteId);
    Assert.Equal("KJL", train.RouteShortName);
    Assert.Equal("KJL-0-0600", train.VehicleId);
    Assert.InRange(train.Lat, 2.999f, 3.002f);
    Assert.InRange(train.Lng, 101.019f, 101.021f);
    Assert.True(train.Speed > 15f);
  }

  [Fact]
  public void EstimateVehicles_RespectsOffsetStopStartAlongShapeAndStopAtStation()
  {
    // Track starts at 101.00, while S1 is halfway along at 101.01 (like KGL starting past old terminus).
    // Stop features omit trip_ids to also verify symmetric fallback alignment with sorted route trip_ids.
    const string mapGeoJson = """
      {
        "type": "FeatureCollection",
        "features": [
          {
            "type": "Feature",
            "geometry": {
              "type": "LineString",
              "coordinates": [[101.00, 3.10], [101.01, 3.10], [101.02, 3.10]]
            },
            "properties": {
              "kind": "route",
              "route_id": "KGL",
              "shape_id": "shp_MRT_0",
              "trip_ids": ["KGL_MonFri_0"],
              "route_short_name": "KGL"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.01, 3.10] },
            "properties": {
              "kind": "stop", "route_id": "KGL", "stop_id": "S1",
              "arrival_times": "06:00:00"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.02, 3.10] },
            "properties": {
              "kind": "stop", "route_id": "KGL", "stop_id": "S2",
              "arrival_times": "06:02:00"
            }
          }
        ]
      }
      """;

    IReadOnlyList<StaticFrequency> frequencies =
    [
      new("KGL_MonFri_0", "8:00:00", "9:00:00", 600)
    ];

    var network = ScheduledRailPositionEstimator.CompileForServiceDay(mapGeoJson, frequencies);

    // At 07:59:50 MYT: train has not started yet; at 08:00:00 MYT: train is at S1
    Assert.Empty(ScheduledRailPositionEstimator.EstimateVehicles(
      network, RapidRail, new DateTimeOffset(2026, 6, 3, 7, 59, 50, MalaysiaTime.Offset)));

    var atOrigin = Assert.Single(ScheduledRailPositionEstimator.EstimateVehicles(
      network, RapidRail, new DateTimeOffset(2026, 6, 3, 8, 0, 0, MalaysiaTime.Offset)));
    Assert.Equal("MRT", atOrigin.TransportType);
    Assert.Equal(0f, atOrigin.Speed);
    Assert.InRange(atOrigin.Lng, 101.0099f, 101.0101f);
    Assert.InRange(atOrigin.Bearing, 88f, 92f);

    var atTerminus = Assert.Single(ScheduledRailPositionEstimator.EstimateVehicles(
      network, RapidRail, new DateTimeOffset(2026, 6, 3, 8, 2, 0, MalaysiaTime.Offset)));
    Assert.Equal(0f, atTerminus.Speed);
    Assert.InRange(atTerminus.Lng, 101.0199f, 101.0201f);
  }

  [Fact]
  public void EstimateVehicles_HandlesAsymmetricExpressTripsUsingPerStopTripIds()
  {
    // Route AG has two trips: regular stops at S1->S2->S3; express skips S2 (S1->S3).
    const string mapGeoJson = """
      {
        "type": "FeatureCollection",
        "features": [
          {
            "type": "Feature",
            "geometry": { "type": "LineString", "coordinates": [[101.70, 3.10], [101.70, 3.12], [101.70, 3.14]] },
            "properties": {
              "kind": "route", "route_id": "AG", "shape_id": "shp_AG_0",
              "trip_ids": ["AGL_Exp_0", "AGL_Reg_0"],
              "route_short_name": "AGL"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.70, 3.10] },
            "properties": {
              "kind": "stop", "route_id": "AG", "stop_id": "S1",
              "trip_ids": ["AGL_Exp_0", "AGL_Reg_0"],
              "arrival_times": "06:00:00, 06:00:00"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.70, 3.12] },
            "properties": {
              "kind": "stop", "route_id": "AG", "stop_id": "S2",
              "trip_ids": ["AGL_Reg_0"],
              "arrival_times": "06:05:00"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.70, 3.14] },
            "properties": {
              "kind": "stop", "route_id": "AG", "stop_id": "S3",
              "trip_ids": ["AGL_Exp_0", "AGL_Reg_0"],
              "arrival_times": "06:05:00, 06:10:00"
            }
          }
        ]
      }
      """;

    IReadOnlyList<StaticFrequency> frequencies =
    [
      new("AGL_Exp_0", "8:00:00", "8:01:00", 600),
      new("AGL_Reg_0", "8:00:00", "8:01:00", 600)
    ];

    var network = ScheduledRailPositionEstimator.CompileForServiceDay(mapGeoJson, frequencies);
    // At 08:02:30 (150s): Express is 50% of S1->S3 (lat ~3.12), Regular is 50% of S1->S2 (lat ~3.11)
    var vehicles = ScheduledRailPositionEstimator.EstimateVehicles(
      network, RapidRail, new DateTimeOffset(2026, 6, 3, 8, 2, 30, MalaysiaTime.Offset));

    Assert.Equal(2, vehicles.Count);
    var lats = vehicles.Select(v => v.Lat).OrderBy(lat => lat).ToArray();
    Assert.InRange(lats[0], 3.109f, 3.111f);
    Assert.InRange(lats[1], 3.119f, 3.121f);
  }

  [Fact]
  public void EstimateVehicles_DeduplicatesHalfOpenWindowsAndStopsAfterMidnight()
  {
    const string fridayMapGeoJson = """
      {
        "type": "FeatureCollection",
        "features": [
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.68, 3.13] },
            "properties": {
              "kind": "stop", "route_id": "BRT", "stop_id": "BRT1",
              "trip_ids": ["BRT_MonFri_0"],
              "arrival_times": "06:00:00"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.70, 3.17] },
            "properties": {
              "kind": "stop", "route_id": "BRT", "stop_id": "BRT2",
              "trip_ids": ["BRT_MonFri_0"],
              "arrival_times": "06:16:00"
            }
          }
        ]
      }
      """;

    IReadOnlyList<StaticFrequency> frequencies =
    [
      new("BRT_MonFri_0", "6:00:00", "7:00:00", 480),
      new("BRT_MonFri_0", "7:00:00", "9:00:00", 240),
      new("BRT_MonFri_0", "9:00:00", "17:00:00", 480),
      new("BRT_MonFri_0", "17:00:00", "19:00:00", 240),
      new("BRT_MonFri_0", "19:00:00", "24:00:00", 480)
    ];

    var fridayNetwork = ScheduledRailPositionEstimator.CompileForServiceDay(fridayMapGeoJson, frequencies);

    // At 09:00:00: adjacent windows [07:00, 09:00) and [09:00, 17:00) do not duplicate 09:00
    var boundaryVehicles = ScheduledRailPositionEstimator.EstimateVehicles(
      fridayNetwork, RapidRail, new DateTimeOffset(2026, 6, 5, 9, 0, 0, MalaysiaTime.Offset));
    Assert.Equal(5, boundaryVehicles.Count);
    Assert.Single(boundaryVehicles, v => v.VehicleId == "BRT-0-0900");

    // At 23:58:00 (before midnight): late evening trips are active
    var beforeMidnight = ScheduledRailPositionEstimator.EstimateVehicles(
      fridayNetwork, RapidRail, new DateTimeOffset(2026, 6, 5, 23, 58, 0, MalaysiaTime.Offset));
    Assert.NotEmpty(beforeMidnight);

    // After 12:00 AM (00:00:00 and 00:10:59): active late-night trips stay visible until arrival, then clear
    Assert.NotEmpty(ScheduledRailPositionEstimator.EstimateVehicles(
      fridayNetwork, RapidRail, new DateTimeOffset(2026, 6, 6, 0, 0, 0, MalaysiaTime.Offset)));
    Assert.Empty(ScheduledRailPositionEstimator.EstimateVehicles(
      fridayNetwork, RapidRail, new DateTimeOffset(2026, 6, 6, 1, 0, 0, MalaysiaTime.Offset)));
  }

  [Fact]
  public void EnrichMapGeoJsonWithFrequencies_ShiftsWindowsByStopOffsetAndUsesHalfOpenEnd()
  {
    const string mapGeoJson = """
      {
        "type": "FeatureCollection",
        "features": [
          {
            "type": "Feature",
            "geometry": { "type": "LineString", "coordinates": [[101.00, 3.00], [101.02, 3.02]] },
            "properties": {
              "kind": "route", "route_id": "KJ", "shape_id": "shp_KJ_0",
              "trip_ids": ["KJL_MonFri_0"], "route_short_name": "KJL"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.00, 3.00] },
            "properties": {
              "kind": "stop", "route_id": "KJ", "stop_id": "S1", "stop_name": "Gombak",
              "trip_ids": ["KJL_MonFri_0"],
              "arrival_times": "06:00:00"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.02, 3.02] },
            "properties": {
              "kind": "stop", "route_id": "KJ", "stop_id": "S2", "stop_name": "Taman Melati",
              "trip_ids": ["KJL_MonFri_0"],
              "arrival_times": "06:03:20"
            }
          }
        ]
      }
      """;

    IReadOnlyList<StaticFrequency> frequencies =
    [
      new("KJL_MonFri_0", "06:00:00", "07:00:00", 600)
    ];

    var enriched = ScheduledRailMapEnricher.Enrich(mapGeoJson, frequencies);
    using var doc = System.Text.Json.JsonDocument.Parse(enriched);
    var features = doc.RootElement.GetProperty("features");
    Assert.Equal(3, features.GetArrayLength());

    // Route feature remains unchanged without frequency properties.
    Assert.False(features[0].GetProperty("properties").TryGetProperty("frequency_arrivals", out _));

    // S1 (origin): arrival offset = 0s; last trip in [21600, 25200) at 600s is 24600.
    var s1Props = features[1].GetProperty("properties");
    Assert.Equal("Gombak", s1Props.GetProperty("stop_name").GetString());
    var s1Arr = s1Props.GetProperty("frequency_arrivals")[0];
    Assert.Equal(21600, s1Arr.GetProperty("start").GetInt32());
    Assert.Equal(24600, s1Arr.GetProperty("end").GetInt32());
    Assert.Equal(600, s1Arr.GetProperty("headway").GetInt32());

    // S2 (downstream +200s): shifted window is [21800, 24800] step 600.
    var s2Props = features[2].GetProperty("properties");
    var s2Arr = s2Props.GetProperty("frequency_arrivals")[0];
    Assert.Equal(21800, s2Arr.GetProperty("start").GetInt32());
    Assert.Equal(24800, s2Arr.GetProperty("end").GetInt32());
    Assert.Equal(600, s2Arr.GetProperty("headway").GetInt32());
  }

  [Fact]
  public void EnrichMapGeoJsonWithFrequencies_SupportsFallbackRouteTripIdsAndMultiWindowTrips()
  {
    const string mapGeoJson = """
      {
        "type": "FeatureCollection",
        "features": [
          {
            "type": "Feature",
            "geometry": { "type": "LineString", "coordinates": [[101.01, 3.10], [101.02, 3.10]] },
            "properties": {
              "kind": "route", "route_id": "KGL", "shape_id": "shp_MRT_0",
              "trip_ids": ["KGL_MonFri_0"]
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.01, 3.10] },
            "properties": {
              "kind": "stop", "route_id": "KGL", "stop_id": "S1",
              "arrival_times": "06:00:00"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.02, 3.10] },
            "properties": {
              "kind": "stop", "route_id": "KGL", "stop_id": "S2",
              "arrival_times": "06:05:00"
            }
          }
        ]
      }
      """;

    IReadOnlyList<StaticFrequency> frequencies =
    [
      new("KGL_MonFri_0", "06:00:00", "07:00:00", 600),
      new("KGL_MonFri_0", "07:00:00", "08:00:00", 300)
    ];

    var enriched = ScheduledRailMapEnricher.Enrich(mapGeoJson, frequencies);
    using var doc = System.Text.Json.JsonDocument.Parse(enriched);
    var s2Windows = doc.RootElement.GetProperty("features")[2].GetProperty("properties").GetProperty("frequency_arrivals");
    Assert.Equal(2, s2Windows.GetArrayLength());
    Assert.Equal(21900, s2Windows[0].GetProperty("start").GetInt32());
    Assert.Equal(24900, s2Windows[0].GetProperty("end").GetInt32());
    Assert.Equal(600, s2Windows[0].GetProperty("headway").GetInt32());
    Assert.Equal(25500, s2Windows[1].GetProperty("start").GetInt32());
    Assert.Equal(28800, s2Windows[1].GetProperty("end").GetInt32());
    Assert.Equal(300, s2Windows[1].GetProperty("headway").GetInt32());
  }

  [Fact]
  public void EnrichMapGeoJsonWithFrequencies_FiltersToRequestedRouteId()
  {
    const string multiRouteGeoJson = """
      {
        "type": "FeatureCollection",
        "features": [
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.68, 3.13] },
            "properties": {
              "kind": "stop", "route_id": "AG", "stop_id": "AG1",
              "trip_ids": ["AG_0"], "arrival_times": "06:00:00"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.69, 3.14] },
            "properties": {
              "kind": "stop", "route_id": "AG", "stop_id": "AG7",
              "trip_ids": ["AG_0"], "arrival_times": "06:09:00"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.70, 3.15] },
            "properties": {
              "kind": "stop", "route_id": "KJ", "stop_id": "KJ1",
              "trip_ids": ["KJ_0"], "arrival_times": "06:00:00"
            }
          }
        ]
      }
      """;

    IReadOnlyList<StaticFrequency> frequencies =
    [
      new("AG_0", "06:00:00", "07:00:00", 300),
      new("KJ_0", "06:00:00", "07:00:00", 600)
    ];

    var filtered = ScheduledRailMapEnricher.Enrich(multiRouteGeoJson, frequencies, "AG");
    using var doc = System.Text.Json.JsonDocument.Parse(filtered);
    var features = doc.RootElement.GetProperty("features");
    Assert.Equal(2, features.GetArrayLength());
    Assert.All(features.EnumerateArray(), f => Assert.Equal("AG", f.GetProperty("properties").GetProperty("route_id").GetString()));
    var ag7Arr = features[1].GetProperty("properties").GetProperty("frequency_arrivals")[0];
    Assert.Equal(22140, ag7Arr.GetProperty("start").GetInt32());
    Assert.Equal(25440, ag7Arr.GetProperty("end").GetInt32());

    // Filtering still isolates the selected route when frequencies are empty.
    var filteredWithoutFreq = ScheduledRailMapEnricher.Enrich(multiRouteGeoJson, [], "KJ");
    using var docNoFreq = System.Text.Json.JsonDocument.Parse(filteredWithoutFreq);
    var kjFeatures = docNoFreq.RootElement.GetProperty("features");
    Assert.Equal(1, kjFeatures.GetArrayLength());
    Assert.Equal("KJ", kjFeatures[0].GetProperty("properties").GetProperty("route_id").GetString());
  }

  [Fact]
  public void EnrichMapGeoJsonWithFrequencies_SeparatesTwoDirectionsAndMarksTerminus()
  {
    const string mapGeoJson = """
      {
        "type": "FeatureCollection",
        "features": [
          {
            "type": "Feature",
            "geometry": { "type": "LineString", "coordinates": [[101.76, 3.15], [101.71, 3.13], [101.69, 3.18]] },
            "properties": {
              "kind": "route", "route_id": "AG", "shape_id": "shp_AG_0",
              "trip_ids": ["AGL_Sun_0"], "route_short_name": "AGL"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "LineString", "coordinates": [[101.69, 3.18], [101.71, 3.13], [101.76, 3.15]] },
            "properties": {
              "kind": "route", "route_id": "AG", "shape_id": "shp_AG_1",
              "trip_ids": ["AGL_Sun_1"], "route_short_name": "AGL"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.76, 3.15] },
            "properties": {
              "kind": "stop", "route_id": "AG", "stop_id": "AG18", "stop_name": "AMPANG",
              "trip_ids": ["AGL_Sun_0", "AGL_Sun_1"],
              "arrival_times": "06:00:00, 06:28:00"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.71, 3.13] },
            "properties": {
              "kind": "stop", "route_id": "AG", "stop_id": "AG10", "stop_name": "PUDU",
              "trip_ids": ["AGL_Sun_0", "AGL_Sun_1"],
              "arrival_times": "06:14:00, 06:14:00"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.69, 3.18] },
            "properties": {
              "kind": "stop", "route_id": "AG", "stop_id": "AG1", "stop_name": "SENTUL TIMUR",
              "trip_ids": ["AGL_Sun_0", "AGL_Sun_1"],
              "arrival_times": "06:28:00, 06:00:00"
            }
          }
        ]
      }
      """;

    IReadOnlyList<StaticFrequency> frequencies =
    [
      new("AGL_Sun_0", "6:00:00", "23:25:00", 300),
      new("AGL_Sun_1", "6:00:00", "23:25:00", 300)
    ];

    var enriched = ScheduledRailMapEnricher.Enrich(mapGeoJson, frequencies, "AG");
    using var doc = System.Text.Json.JsonDocument.Parse(enriched);
    var features = doc.RootElement.GetProperty("features");

    // AMPANG (AG18): outbound direction 0 first, terminus arrival direction 1 second.
    var ampangWindows = features[2].GetProperty("properties").GetProperty("frequency_arrivals");
    Assert.Equal(2, ampangWindows.GetArrayLength());
    Assert.Equal(0, ampangWindows[0].GetProperty("direction").GetInt32());
    Assert.Equal("SENTUL TIMUR", ampangWindows[0].GetProperty("endpoint").GetString());
    Assert.False(ampangWindows[0].GetProperty("is_terminus").GetBoolean());
    Assert.Equal(21600, ampangWindows[0].GetProperty("start").GetInt32());
    Assert.Equal(84000, ampangWindows[0].GetProperty("end").GetInt32());

    Assert.Equal(1, ampangWindows[1].GetProperty("direction").GetInt32());
    Assert.Equal("SENTUL TIMUR", ampangWindows[1].GetProperty("endpoint").GetString());
    Assert.True(ampangWindows[1].GetProperty("is_terminus").GetBoolean());
    Assert.Equal(23280, ampangWindows[1].GetProperty("start").GetInt32());
    Assert.Equal(85680, ampangWindows[1].GetProperty("end").GetInt32());

    // PUDU (AG10): midpoint keeps both directions distinct even with identical arrival windows.
    var puduWindows = features[3].GetProperty("properties").GetProperty("frequency_arrivals");
    Assert.Equal(2, puduWindows.GetArrayLength());
    Assert.Equal(0, puduWindows[0].GetProperty("direction").GetInt32());
    Assert.Equal("SENTUL TIMUR", puduWindows[0].GetProperty("endpoint").GetString());
    Assert.False(puduWindows[0].GetProperty("is_terminus").GetBoolean());
    Assert.Equal(1, puduWindows[1].GetProperty("direction").GetInt32());
    Assert.Equal("AMPANG", puduWindows[1].GetProperty("endpoint").GetString());
    Assert.False(puduWindows[1].GetProperty("is_terminus").GetBoolean());

    // SENTUL TIMUR (AG1): outbound direction 1 sorted before terminus arrival direction 0.
    var sentulWindows = features[4].GetProperty("properties").GetProperty("frequency_arrivals");
    Assert.Equal(2, sentulWindows.GetArrayLength());
    Assert.Equal(1, sentulWindows[0].GetProperty("direction").GetInt32());
    Assert.Equal("AMPANG", sentulWindows[0].GetProperty("endpoint").GetString());
    Assert.False(sentulWindows[0].GetProperty("is_terminus").GetBoolean());
    Assert.Equal(0, sentulWindows[1].GetProperty("direction").GetInt32());
    Assert.Equal("AMPANG", sentulWindows[1].GetProperty("endpoint").GetString());
    Assert.True(sentulWindows[1].GetProperty("is_terminus").GetBoolean());
  }

  [Fact]
  public void EnrichMapGeoJsonWithFrequencies_FallsBackToStopIdWhenStopNameIsBlank()
  {
    const string mapGeoJson = """
      {
        "type": "FeatureCollection",
        "features": [
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.76, 3.15] },
            "properties": {
              "kind": "stop", "route_id": "AG", "stop_id": "AG18", "stop_name": "   ",
              "trip_ids": ["AGL_Sun_0"],
              "arrival_times": "06:00:00"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.69, 3.18] },
            "properties": {
              "kind": "stop", "route_id": "AG", "stop_id": "AG1", "stop_name": "",
              "trip_ids": ["AGL_Sun_0"],
              "arrival_times": "06:28:00"
            }
          }
        ]
      }
      """;

    IReadOnlyList<StaticFrequency> frequencies =
    [
      new("AGL_Sun_0", "6:00:00", "7:00:00", 300)
    ];

    var enriched = ScheduledRailMapEnricher.Enrich(mapGeoJson, frequencies, "AG");
    using var doc = System.Text.Json.JsonDocument.Parse(enriched);
    var features = doc.RootElement.GetProperty("features");

    var originWindow = features[0].GetProperty("properties").GetProperty("frequency_arrivals")[0];
    Assert.Equal("AG1", originWindow.GetProperty("endpoint").GetString());
    Assert.False(originWindow.GetProperty("is_terminus").GetBoolean());

    var terminusWindow = features[1].GetProperty("properties").GetProperty("frequency_arrivals")[0];
    Assert.Equal("AG18", terminusWindow.GetProperty("endpoint").GetString());
    Assert.True(terminusWindow.GetProperty("is_terminus").GetBoolean());
  }

  [Fact]
  public void EnrichMapGeoJsonWithFrequencies_MarksOnlyFinalStopAsTerminusOnTimestampTie()
  {
    const string mapGeoJson = """
      {
        "type": "FeatureCollection",
        "features": [
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.76, 3.15] },
            "properties": {
              "kind": "stop", "route_id": "AG", "stop_id": "AG18", "stop_name": "AMPANG",
              "trip_ids": ["AGL_Sun_0"],
              "arrival_times": "06:00:00"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.70, 3.17] },
            "properties": {
              "kind": "stop", "route_id": "AG", "stop_id": "AG2", "stop_name": "SENTUL",
              "trip_ids": ["AGL_Sun_0"],
              "arrival_times": "06:28:00"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.69, 3.18] },
            "properties": {
              "kind": "stop", "route_id": "AG", "stop_id": "AG1", "stop_name": "SENTUL TIMUR",
              "trip_ids": ["AGL_Sun_0"],
              "arrival_times": "06:28:00"
            }
          }
        ]
      }
      """;

    IReadOnlyList<StaticFrequency> frequencies =
    [
      new("AGL_Sun_0", "6:00:00", "7:00:00", 300)
    ];

    var enriched = ScheduledRailMapEnricher.Enrich(mapGeoJson, frequencies, "AG");
    using var doc = System.Text.Json.JsonDocument.Parse(enriched);
    var features = doc.RootElement.GetProperty("features");

    var originWindow = features[0].GetProperty("properties").GetProperty("frequency_arrivals")[0];
    Assert.Equal("SENTUL TIMUR", originWindow.GetProperty("endpoint").GetString());
    Assert.False(originWindow.GetProperty("is_terminus").GetBoolean());

    var penultimateWindow = features[1].GetProperty("properties").GetProperty("frequency_arrivals")[0];
    Assert.Equal("SENTUL TIMUR", penultimateWindow.GetProperty("endpoint").GetString());
    Assert.False(penultimateWindow.GetProperty("is_terminus").GetBoolean());

    var terminusWindow = features[2].GetProperty("properties").GetProperty("frequency_arrivals")[0];
    Assert.Equal("AMPANG", terminusWindow.GetProperty("endpoint").GetString());
    Assert.True(terminusWindow.GetProperty("is_terminus").GetBoolean());
  }

  [Fact]
  public void EstimateVehicles_HoldsTrainAtStopsDuringDwellTimeAndInterpolatesFromDeparture()
  {
    const string mapGeoJson = """
      {
        "type": "FeatureCollection",
        "features": [
          {
            "type": "Feature",
            "geometry": {
              "type": "LineString",
              "coordinates": [[101.00, 3.00], [101.02, 3.00], [101.02, 3.02]]
            },
            "properties": {
              "kind": "route",
              "route_id": "KJ",
              "shape_id": "shp_KJ_0",
              "trip_ids": ["KJL_MonFri_0"],
              "route_short_name": "KJL"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.00, 3.00] },
            "properties": {
              "kind": "stop", "route_id": "KJ", "stop_id": "S1",
              "trip_ids": ["KJL_MonFri_0"],
              "arrival_times": "06:00:00",
              "departure_times": "06:00:30"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.02, 3.00] },
            "properties": {
              "kind": "stop", "route_id": "KJ", "stop_id": "S2",
              "trip_ids": ["KJL_MonFri_0"],
              "arrival_times": "06:02:30",
              "departure_times": "06:03:00"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.02, 3.02] },
            "properties": {
              "kind": "stop", "route_id": "KJ", "stop_id": "S3",
              "trip_ids": ["KJL_MonFri_0"],
              "arrival_times": "06:05:00",
              "departure_times": "06:05:30"
            }
          }
        ]
      }
      """;

    IReadOnlyList<StaticFrequency> frequencies =
    [
      new("KJL_MonFri_0", "6:00:00", "6:01:00", 600)
    ];

    var network = ScheduledRailPositionEstimator.CompileForServiceDay(mapGeoJson, frequencies);

    // Mid-dwell at origin S1 (06:00:15): stationary at S1.
    var originDwell = Assert.Single(ScheduledRailPositionEstimator.EstimateVehicles(
      network, RapidRail, new DateTimeOffset(2026, 6, 3, 6, 0, 15, MalaysiaTime.Offset)));
    Assert.Equal(0f, originDwell.Speed);
    Assert.InRange(originDwell.Lat, 2.9999f, 3.0001f);
    Assert.InRange(originDwell.Lng, 100.9999f, 101.0001f);

    // Mid-segment S1 -> S2 (06:01:30 = 60s of 120s travel after 06:00:30 departure).
    var leg1Mid = Assert.Single(ScheduledRailPositionEstimator.EstimateVehicles(
      network, RapidRail, new DateTimeOffset(2026, 6, 3, 6, 1, 30, MalaysiaTime.Offset)));
    Assert.True(leg1Mid.Speed > 15f);
    Assert.InRange(leg1Mid.Lat, 2.9999f, 3.0001f);
    Assert.InRange(leg1Mid.Lng, 101.0095f, 101.0105f);

    // Mid-dwell at intermediate stop S2 (06:02:45): stationary at S2.
    var midDwell = Assert.Single(ScheduledRailPositionEstimator.EstimateVehicles(
      network, RapidRail, new DateTimeOffset(2026, 6, 3, 6, 2, 45, MalaysiaTime.Offset)));
    Assert.Equal(0f, midDwell.Speed);
    Assert.InRange(midDwell.Lat, 2.9999f, 3.0001f);
    Assert.InRange(midDwell.Lng, 101.0199f, 101.0201f);

    // Mid-segment S2 -> S3 (06:04:00 = 60s of 120s travel after 06:03:00 departure).
    var leg2Mid = Assert.Single(ScheduledRailPositionEstimator.EstimateVehicles(
      network, RapidRail, new DateTimeOffset(2026, 6, 3, 6, 4, 0, MalaysiaTime.Offset)));
    Assert.True(leg2Mid.Speed > 15f);
    Assert.InRange(leg2Mid.Lat, 3.0095f, 3.0105f);
    Assert.InRange(leg2Mid.Lng, 101.0199f, 101.0201f);

    // Mid-dwell at terminus S3 (06:05:15): stationary at S3, then removed after 06:05:30.
    var terminusDwell = Assert.Single(ScheduledRailPositionEstimator.EstimateVehicles(
      network, RapidRail, new DateTimeOffset(2026, 6, 3, 6, 5, 15, MalaysiaTime.Offset)));
    Assert.Equal(0f, terminusDwell.Speed);
    Assert.InRange(terminusDwell.Lat, 3.0199f, 3.0201f);
    Assert.InRange(terminusDwell.Lng, 101.0199f, 101.0201f);

    Assert.Empty(ScheduledRailPositionEstimator.EstimateVehicles(
      network, RapidRail, new DateTimeOffset(2026, 6, 3, 6, 5, 31, MalaysiaTime.Offset)));
  }

  [Fact]
  public void EstimateVehicles_FallsBackSafelyForMismatchedEarlierOrDepartureOnlyTimes()
  {
    const string mapGeoJson = """
      {
        "type": "FeatureCollection",
        "features": [
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.00, 3.00] },
            "properties": {
              "kind": "stop", "route_id": "KJ", "stop_id": "S1",
              "trip_ids": ["KJL_MonFri_0"],
              "departure_times": "06:00:00"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.02, 3.00] },
            "properties": {
              "kind": "stop", "route_id": "KJ", "stop_id": "S2",
              "trip_ids": ["KJL_MonFri_0"],
              "arrival_times": "06:02:00",
              "departure_times": "06:02:30, 06:03:00"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.04, 3.00] },
            "properties": {
              "kind": "stop", "route_id": "KJ", "stop_id": "S3",
              "trip_ids": ["KJL_MonFri_0"],
              "arrival_times": "06:04:00",
              "departure_times": "06:03:30"
            }
          }
        ]
      }
      """;

    IReadOnlyList<StaticFrequency> frequencies =
    [
      new("KJL_MonFri_0", "6:00:00", "6:01:00", 600)
    ];

    var network = ScheduledRailPositionEstimator.CompileForServiceDay(mapGeoJson, frequencies);

    // Midpoint between S2 (mismatched departure_times ignored -> 0 dwell) and S3 (earlier departure clamped).
    var leg2Mid = Assert.Single(ScheduledRailPositionEstimator.EstimateVehicles(
      network, RapidRail, new DateTimeOffset(2026, 6, 3, 6, 3, 0, MalaysiaTime.Offset)));
    Assert.True(leg2Mid.Speed > 15f);
    Assert.InRange(leg2Mid.Lng, 101.0295f, 101.0305f);
  }

  [Fact]
  public void EnrichMapGeoJsonWithFrequencies_EmitsDwellSecondsOnlyWhenDepartureExceedsArrival()
  {
    const string mapGeoJson = """
      {
        "type": "FeatureCollection",
        "features": [
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.70, 3.10] },
            "properties": {
              "kind": "stop", "route_id": "KJ", "stop_id": "S1", "stop_name": "ORIGIN",
              "trip_ids": ["KJ_0"],
              "arrival_times": "06:00:00",
              "departure_times": "06:00:45"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.72, 3.12] },
            "properties": {
              "kind": "stop", "route_id": "KJ", "stop_id": "S2", "stop_name": "TERMINUS",
              "trip_ids": ["KJ_0"],
              "arrival_times": "06:05:00",
              "departure_times": "06:05:00"
            }
          }
        ]
      }
      """;

    IReadOnlyList<StaticFrequency> frequencies =
    [
      new("KJ_0", "6:00:00", "6:10:00", 300)
    ];

    var enriched = ScheduledRailMapEnricher.Enrich(mapGeoJson, frequencies, "KJ");
    using var doc = System.Text.Json.JsonDocument.Parse(enriched);
    var features = doc.RootElement.GetProperty("features");

    var originWindow = features[0].GetProperty("properties").GetProperty("frequency_arrivals")[0];
    Assert.Equal(45, originWindow.GetProperty("dwell").GetInt32());

    var terminusWindow = features[1].GetProperty("properties").GetProperty("frequency_arrivals")[0];
    Assert.False(terminusWindow.TryGetProperty("dwell", out _));
  }

  [Theory]
  [InlineData(-1)]
  [InlineData(2)]
  public void ResolveDepartureSecs_ReturnsArrival_WhenIndexIsOutOfRange(int index)
  {
    string[] departures = ["06:05:00", "06:15:00"];
    Assert.Equal(21600, ScheduledRailMapParser.ResolveDepartureSecs(departures, index, 21600));
  }

  [Fact]
  public void EstimateVehicles_AppliesPositiveAndNegativeRouteAdjustmentSecsPerRoute()
  {
    // Worker already shifts stop arrival_times by adjustment_secs while /data/frequencies stays unshifted.
    const string mapGeoJson = """
      {
        "type": "FeatureCollection",
        "features": [
          {
            "type": "Feature",
            "geometry": { "type": "LineString", "coordinates": [[101.00, 3.00], [101.02, 3.00]] },
            "properties": {
              "kind": "route", "route_id": "KJ", "shape_id": "shp_KJ_0",
              "trip_ids": ["KJL_MonFri_0"], "route_short_name": "KJL",
              "adjustment_secs": 60
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.00, 3.00] },
            "properties": {
              "kind": "stop", "route_id": "KJ", "stop_id": "KJ1",
              "trip_ids": ["KJL_MonFri_0"], "arrival_times": "06:01:00"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.02, 3.00] },
            "properties": {
              "kind": "stop", "route_id": "KJ", "stop_id": "KJ2",
              "trip_ids": ["KJL_MonFri_0"], "arrival_times": "06:04:20"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "LineString", "coordinates": [[101.10, 3.10], [101.12, 3.10]] },
            "properties": {
              "kind": "route", "route_id": "AG", "shape_id": "shp_AG_0",
              "trip_ids": ["AGL_MonFri_0"], "route_short_name": "AGL",
              "adjustment_secs": -30
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.10, 3.10] },
            "properties": {
              "kind": "stop", "route_id": "AG", "stop_id": "AG1",
              "trip_ids": ["AGL_MonFri_0"], "arrival_times": "05:59:30"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.12, 3.10] },
            "properties": {
              "kind": "stop", "route_id": "AG", "stop_id": "AG2",
              "trip_ids": ["AGL_MonFri_0"], "arrival_times": "06:02:50"
            }
          }
        ]
      }
      """;

    IReadOnlyList<StaticFrequency> frequencies =
    [
      new("KJL_MonFri_0", "6:00:00", "7:00:00", 600),
      new("AGL_MonFri_0", "6:00:00", "7:00:00", 600)
    ];

    var network = ScheduledRailPositionEstimator.CompileForServiceDay(mapGeoJson, frequencies);

    // At 06:00:00: KJ (+60s) has not started; AG (-30s) departed at 05:59:30 and is 30s/200s along.
    var atSix = ScheduledRailPositionEstimator.EstimateVehicles(
      network, RapidRail, new DateTimeOffset(2026, 6, 3, 6, 0, 0, MalaysiaTime.Offset));
    var agTrain = Assert.Single(atSix);
    Assert.Equal("AG", agTrain.RouteId);
    Assert.Equal("AGL-0-055930", agTrain.VehicleId);
    Assert.InRange(agTrain.Lng, 101.1025f, 101.1035f);

    // At 06:01:00: KJ starts at origin; AG is 90s/200s along.
    var atSixOhOne = ScheduledRailPositionEstimator.EstimateVehicles(
      network, RapidRail, new DateTimeOffset(2026, 6, 3, 6, 1, 0, MalaysiaTime.Offset));
    var kjOrigin = Assert.Single(atSixOhOne, v => v.RouteId == "KJ");
    Assert.Equal("KJL-0-0601", kjOrigin.VehicleId);
    Assert.Equal(0f, kjOrigin.Speed);
    Assert.InRange(kjOrigin.Lng, 100.9999f, 101.0001f);

    // At 06:02:40: KJ is 100s/200s (midpoint) after its 06:01:00 adjusted departure.
    var atMidpoint = ScheduledRailPositionEstimator.EstimateVehicles(
      network, RapidRail, new DateTimeOffset(2026, 6, 3, 6, 2, 40, MalaysiaTime.Offset));
    var kjMid = Assert.Single(atMidpoint, v => v.RouteId == "KJ");
    Assert.InRange(kjMid.Lng, 101.0095f, 101.0105f);
  }

  [Fact]
  public void EnrichMapGeoJsonWithFrequencies_AppliesRouteAdjustmentSecsWithoutDoubleShiftingRawStopTimes()
  {
    const string mapGeoJson = """
      {
        "type": "FeatureCollection",
        "features": [
          {
            "type": "Feature",
            "geometry": { "type": "LineString", "coordinates": [[101.00, 3.00], [101.02, 3.02]] },
            "properties": {
              "kind": "route", "route_id": "KJ", "shape_id": "shp_KJ_0",
              "trip_ids": ["KJL_MonFri_0", "KJL_Special_0"], "route_short_name": "KJL",
              "adjustment_secs": 60
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.00, 3.00] },
            "properties": {
              "kind": "stop", "route_id": "KJ", "stop_id": "S1", "stop_name": "Gombak",
              "trip_ids": ["KJL_MonFri_0", "KJL_Special_0"],
              "arrival_times": "06:01:00, 05:31:00"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.02, 3.02] },
            "properties": {
              "kind": "stop", "route_id": "KJ", "stop_id": "S2", "stop_name": "Taman Melati",
              "trip_ids": ["KJL_MonFri_0", "KJL_Special_0"],
              "arrival_times": "06:04:20, 05:34:20"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "LineString", "coordinates": [[101.10, 3.10], [101.12, 3.12]] },
            "properties": {
              "kind": "route", "route_id": "AG", "shape_id": "shp_AG_0",
              "trip_ids": ["AGL_MonFri_0"], "route_short_name": "AGL",
              "adjustment_secs": -30
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.10, 3.10] },
            "properties": {
              "kind": "stop", "route_id": "AG", "stop_id": "AG1", "stop_name": "Ampang",
              "trip_ids": ["AGL_MonFri_0"],
              "arrival_times": "05:59:30"
            }
          },
          {
            "type": "Feature",
            "geometry": { "type": "Point", "coordinates": [101.12, 3.12] },
            "properties": {
              "kind": "stop", "route_id": "AG", "stop_id": "AG2", "stop_name": "Cahaya",
              "trip_ids": ["AGL_MonFri_0"],
              "arrival_times": "06:02:50"
            }
          }
        ]
      }
      """;

    IReadOnlyList<StaticFrequency> frequencies =
    [
      new("KJL_MonFri_0", "06:00:00", "07:00:00", 600),
      new("AGL_MonFri_0", "06:00:00", "07:00:00", 600)
    ];

    var enriched = ScheduledRailMapEnricher.Enrich(mapGeoJson, frequencies);
    using var doc = System.Text.Json.JsonDocument.Parse(enriched);
    var features = doc.RootElement.GetProperty("features");

    // S1 (KJ, +60s): raw non-frequency KJL_Special_0 stays 05:31:00 (19860, already shifted by worker);
    // frequency window shifts to [21660, 24660].
    var s1Windows = features[1].GetProperty("properties").GetProperty("frequency_arrivals");
    Assert.Equal(2, s1Windows.GetArrayLength());
    Assert.Equal(19860, s1Windows[0].GetProperty("start").GetInt32());
    Assert.Equal(19860, s1Windows[0].GetProperty("end").GetInt32());
    Assert.Equal(21660, s1Windows[1].GetProperty("start").GetInt32());
    Assert.Equal(24660, s1Windows[1].GetProperty("end").GetInt32());

    // S2 (KJ, +200s travel, +60s route adjustment): frequency window is [21860, 24860].
    var s2Windows = features[2].GetProperty("properties").GetProperty("frequency_arrivals");
    Assert.Equal(2, s2Windows.GetArrayLength());
    Assert.Equal(20060, s2Windows[0].GetProperty("start").GetInt32());
    Assert.Equal(21860, s2Windows[1].GetProperty("start").GetInt32());
    Assert.Equal(24860, s2Windows[1].GetProperty("end").GetInt32());

    // AG1 (AG, -30s): frequency window shifts to [21570, 24570].
    var ag1Window = features[4].GetProperty("properties").GetProperty("frequency_arrivals")[0];
    Assert.Equal(21570, ag1Window.GetProperty("start").GetInt32());
    Assert.Equal(24570, ag1Window.GetProperty("end").GetInt32());
  }

  [Fact]
  public void RouteAdjustmentHelpers_HandleNegativeWindowStartsAndClampOutOfRangeValues()
  {
    var window = new CompiledFrequencyWindow(0, 600, 300);
    Assert.True(ScheduledRailMapParser.TryComputeShiftedWindowRange(window, -30, out var startSecs, out var endSecs));
    Assert.Equal(270, startSecs);
    Assert.Equal(270, endSecs);

    var shifted = ScheduledRailMapParser.ShiftFrequencyWindows([window], -30);
    var single = Assert.Single(shifted);
    Assert.Equal(270, single.StartSecs);
    Assert.Equal(270, ScheduledRailMapParser.ComputeLastWindowDeparture(single));

    var singleDepartureWindow = new CompiledFrequencyWindow(0, 300, 300);
    Assert.False(ScheduledRailMapParser.TryComputeShiftedWindowRange(singleDepartureWindow, -30, out _, out _));
    Assert.Empty(ScheduledRailMapParser.ShiftFrequencyWindows([singleDepartureWindow], -30));

    using var highDoc = System.Text.Json.JsonDocument.Parse("""{"adjustment_secs": 5000}""");
    Assert.True(ScheduledRailMapParser.TryReadRouteAdjustmentSecs(highDoc.RootElement, out var clampedHigh));
    Assert.Equal(ScheduledRailMapParser.MaxRouteAdjustmentSecs, clampedHigh);

    using var lowDoc = System.Text.Json.JsonDocument.Parse("""{"adjustment_secs": -5000}""");
    Assert.True(ScheduledRailMapParser.TryReadRouteAdjustmentSecs(lowDoc.RootElement, out var clampedLow));
    Assert.Equal(ScheduledRailMapParser.MinRouteAdjustmentSecs, clampedLow);

    using var invalidDoc = System.Text.Json.JsonDocument.Parse("""{"adjustment_secs": null}""");
    Assert.False(ScheduledRailMapParser.TryReadRouteAdjustmentSecs(invalidDoc.RootElement, out _));
  }
}
