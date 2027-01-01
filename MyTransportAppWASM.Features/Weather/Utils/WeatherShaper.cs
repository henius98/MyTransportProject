using System.Globalization;
using System.Text.Json;

namespace MyTransportAppWASM.Features.Weather.Utils
{
  public static class WeatherShaper
  {
    /// <summary>
    /// Maximum recursion depth for JSON traversal to prevent stack overflow on adversarial payloads.
    /// </summary>
    private const int MaxTraversalDepth = 10;

    private static readonly string[] ParallelTemperatureNames = ["temperature_2m_max", "temperature_2m", "temperature"];
    private static readonly string[] WeatherCodeNames = ["weather_code", "weathercode"];
    private static readonly string[] TemperatureNames = ["temperature", "temperature_2m", "temp"];
    private static readonly string[] MaximumTemperatureNames = ["temperature_2m_max", "max_temp"];
    private static readonly string[] MinimumTemperatureNames = ["temperature_2m_min", "min_temp"];
    private static readonly string[] PrecipitationNames = ["precipitation", "precipitation_sum", "rain", "precip_mm", "precip"];
    private static readonly string[] ProbabilityNames = ["probability", "precipitation_probability", "precipitation_probability_max", "pop"];
    private static readonly string[] WindNames = ["wind", "wind_speed", "wind_speed_10m", "wind_speed_10m_max"];
    private static readonly string[] TimeNames = ["time", "datetime", "ob_time", "ts", "date"];
    private static readonly string[] MorningForecastNames = ["morning_forecast"];
    private static readonly string[] AfternoonForecastNames = ["afternoon_forecast"];
    private static readonly string[] NightForecastNames = ["night_forecast"];
    private static readonly string[] SummaryNames = ["summary", "description", "weather", "forecast"];

    public static IReadOnlyList<WeatherTimeSlice> ShapeSlices(JsonDocument document, IReadOnlyList<WeatherTimeSlice> fallback, string label)
    {
      JsonElement root = document.RootElement;
      return ShapeParallelArrays(root, label)
        ?? ShapeForecastArray(root, label)
        ?? ExtractSingleSlice(root, fallback, label);
    }

    internal static IReadOnlyList<WeatherTimeSlice>? ShapeParallelArrays(JsonElement root, string label)
    {
      if (root.ValueKind != JsonValueKind.Object)
      {
        return null;
      }

      bool hasHourly = root.TryGetProperty("hourly", out var hourly) && hourly.ValueKind == JsonValueKind.Object;
      bool hasDaily = root.TryGetProperty("daily", out var daily) && daily.ValueKind == JsonValueKind.Object;

      if (!hasHourly && !hasDaily)
      {
        return null;
      }

      bool isDaily = !hasHourly;
      var node = isDaily ? daily : hourly;
      if (!node.TryGetProperty("time", out var timeArray) || timeArray.ValueKind != JsonValueKind.Array)
      {
        return null;
      }

      TimeSpan? utcOffset = GetUtcOffset(root);
      int count = timeArray.GetArrayLength();
      JsonElement? tempArray = GetPropertyAnyName(node, ParallelTemperatureNames);
      JsonElement? minTempArray = isDaily ? GetPropertyAnyName(node, MinimumTemperatureNames) : null;
      JsonElement? probabilityArray = GetPropertyAnyName(node, ProbabilityNames);
      JsonElement? precipArray = GetPropertyAnyName(node, PrecipitationNames);
      JsonElement? windArray = GetPropertyAnyName(node, WindNames);
      JsonElement? uvArray = isDaily && node.TryGetProperty("uv_index_max", out var uvValues) ? uvValues : null;
      JsonElement? sunriseArray = isDaily && node.TryGetProperty("sunrise", out var sunriseValues) ? sunriseValues : null;
      JsonElement? sunsetArray = isDaily && node.TryGetProperty("sunset", out var sunsetValues) ? sunsetValues : null;
      Dictionary<DateTime, (DateTimeOffset? Sunrise, DateTimeOffset? Sunset)>? dailySunTimes =
        !isDaily && hasDaily ? BuildDailySunTimes(daily, utcOffset) : null;
      JsonElement? weatherCodeArray = GetPropertyAnyName(node, WeatherCodeNames);
      string windUnit = root.TryGetProperty(isDaily ? "daily_units" : "hourly_units", out var units) && units.ValueKind == JsonValueKind.Object
        && units.TryGetProperty(isDaily ? "wind_speed_10m_max" : "wind_speed_10m", out var unit) && unit.ValueKind == JsonValueKind.String
          ? unit.GetString()! : "km/h";
      var fallbackTime = DateTimeOffset.UtcNow;

      var results = new List<WeatherTimeSlice>(count);

      for (int i = 0; i < count; i++)
      {
        DateTimeOffset time = fallbackTime;
        if (TryGetDate(timeArray[i], utcOffset, out var parsedTime)) time = parsedTime;

        double? temp = GetArrayNumber(tempArray, i);
        double? precip = GetArrayNumber(precipArray, i);
        double? wind = GetArrayNumber(windArray, i);
        double? weatherCodeDouble = GetArrayNumber(weatherCodeArray, i);

        string? summary = null;
        string? icon = null;
        if (weatherCodeDouble.HasValue)
        {
          var isNight = utcOffset.HasValue ? IsNightLocalHour(time.Hour) : IsNight(time);
          (summary, icon) = MapWmoCode(weatherCodeDouble.Value, isNight);
        }

        DateTimeOffset? sunrise = isDaily ? GetArrayDate(sunriseArray, i, utcOffset) : null;
        DateTimeOffset? sunset = isDaily ? GetArrayDate(sunsetArray, i, utcOffset) : null;
        var sliceDate = utcOffset.HasValue ? time.Date : MalaysiaTime.Convert(time).Date;
        if (!isDaily && dailySunTimes is not null
            && dailySunTimes.TryGetValue(sliceDate, out var sunTimes))
        {
          sunrise = sunTimes.Sunrise;
          sunset = sunTimes.Sunset;
        }

        results.Add(new WeatherTimeSlice
        {
          Label = label,
          Time = time,
          TemperatureC = temp,
          MaxTemperatureC = isDaily ? temp : null,
          MinTemperatureC = GetArrayNumber(minTempArray, i),
          ProbabilityOfRain = GetArrayNumber(probabilityArray, i) / 100d,
          PrecipitationMm = precip,
          Wind = wind.HasValue ? $"{wind:0.#} {windUnit}" : null,
          UvIndex = GetArrayNumber(uvArray, i),
          Sunrise = sunrise,
          Sunset = sunset,
          Summary = summary,
          Icon = icon
        });
      }

      return results.Count > 0 ? results : null;
    }

    private static Dictionary<DateTime, (DateTimeOffset? Sunrise, DateTimeOffset? Sunset)>? BuildDailySunTimes(
      JsonElement daily,
      TimeSpan? utcOffset)
    {
      JsonElement? sunriseArray = daily.TryGetProperty("sunrise", out var sunriseValues) ? sunriseValues : null;
      JsonElement? sunsetArray = daily.TryGetProperty("sunset", out var sunsetValues) ? sunsetValues : null;
      int sunCount = Math.Max(GetArrayLength(sunriseArray), GetArrayLength(sunsetArray));
      if (sunCount == 0)
      {
        return null;
      }

      JsonElement? timeArray = daily.TryGetProperty("time", out var timeValues) ? timeValues : null;
      var lookup = new Dictionary<DateTime, (DateTimeOffset? Sunrise, DateTimeOffset? Sunset)>(sunCount);

      for (int i = 0; i < sunCount; i++)
      {
        DateTimeOffset? sunrise = GetArrayDate(sunriseArray, i, utcOffset);
        DateTimeOffset? sunset = GetArrayDate(sunsetArray, i, utcOffset);
        if (!sunrise.HasValue && !sunset.HasValue)
        {
          continue;
        }

        DateTimeOffset? dayAnchor = GetArrayDate(timeArray, i, utcOffset) ?? sunrise ?? sunset;
        if (dayAnchor.HasValue)
        {
          var dayDate = utcOffset.HasValue ? dayAnchor.Value.Date : MalaysiaTime.Convert(dayAnchor.Value).Date;
          lookup[dayDate] = (sunrise, sunset);
        }
      }

      return lookup.Count > 0 ? lookup : null;
    }

    internal static IReadOnlyList<WeatherTimeSlice>? ShapeForecastArray(JsonElement root, string label)
    {
      if (root.ValueKind != JsonValueKind.Array)
      {
        return null;
      }

      // MetMalaysia records commonly expand into morning, afternoon, and night
      // slices. Size for that shape so large forecasts do not grow and copy the
      // backing array after two-thirds of the output has already been produced.
      var results = new List<WeatherTimeSlice>(Math.Min(root.GetArrayLength(), 512) * 3);
      foreach (var item in root.EnumerateArray())
      {
        if (item.ValueKind == JsonValueKind.Object)
        {
          AppendSingleSlices(item, results, label);
        }
      }

      return results.Count > 0 ? results : null;
    }

    private static int GetArrayLength(JsonElement? element) =>
      element.HasValue && element.Value.ValueKind == JsonValueKind.Array
        ? element.Value.GetArrayLength()
        : 0;

    private static double? GetArrayNumber(JsonElement? array, int index) =>
      GetArrayLength(array) > index && array!.Value[index].ValueKind == JsonValueKind.Number
        ? array.Value[index].GetDouble()
        : null;

    private static DateTimeOffset? GetArrayDate(JsonElement? array, int index, TimeSpan? utcOffset) =>
      GetArrayLength(array) > index && TryGetDate(array!.Value[index], utcOffset, out var value)
        ? value
        : null;

    private static JsonElement? GetPropertyAnyName(JsonElement element, string[] names)
    {
      foreach (var prop in element.EnumerateObject())
      {
        if (MatchesAnyName(prop, names)) return prop.Value;
      }
      return null;
    }

    internal static IReadOnlyList<WeatherTimeSlice> ExtractSingleSlice(JsonElement root, IReadOnlyList<WeatherTimeSlice>? fallback, string label)
    {
      var slices = new List<WeatherTimeSlice>(3);
      return AppendSingleSlices(root, slices, label)
        ? slices
        : fallback ?? Array.Empty<WeatherTimeSlice>();
    }

    internal static IReadOnlyList<SingaporeNeaAreaForecast> ShapeSingaporeNeaAreas(JsonElement root, string label)
    {
      if (root.ValueKind != JsonValueKind.Object)
      {
        return Array.Empty<SingaporeNeaAreaForecast>();
      }

      var container = root.TryGetProperty("data", out var dataNode) && dataNode.ValueKind == JsonValueKind.Object
        ? dataNode
        : root;

      if (!container.TryGetProperty("area_metadata", out var metadataNode) || metadataNode.ValueKind != JsonValueKind.Array ||
          !container.TryGetProperty("items", out var itemsNode) || itemsNode.ValueKind != JsonValueKind.Array ||
          itemsNode.GetArrayLength() == 0)
      {
        return Array.Empty<SingaporeNeaAreaForecast>();
      }

      var firstItem = itemsNode[0];
      if (firstItem.ValueKind != JsonValueKind.Object ||
          !firstItem.TryGetProperty("forecasts", out var forecastsNode) || forecastsNode.ValueKind != JsonValueKind.Array)
      {
        return Array.Empty<SingaporeNeaAreaForecast>();
      }

      var forecastByArea = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
      foreach (var item in forecastsNode.EnumerateArray())
      {
        if (item.ValueKind != JsonValueKind.Object) continue;
        if (item.TryGetProperty("area", out var areaProp) && areaProp.ValueKind == JsonValueKind.String &&
            item.TryGetProperty("forecast", out var forecastProp) && forecastProp.ValueKind == JsonValueKind.String)
        {
          var areaName = areaProp.GetString();
          var forecastText = forecastProp.GetString();
          if (!string.IsNullOrWhiteSpace(areaName) && !string.IsNullOrWhiteSpace(forecastText))
          {
            forecastByArea[areaName.Trim()] = forecastText.Trim();
          }
        }
      }

      if (forecastByArea.Count == 0)
      {
        return Array.Empty<SingaporeNeaAreaForecast>();
      }

      DateTimeOffset sliceTime = DateTimeOffset.UtcNow;
      if (firstItem.TryGetProperty("valid_period", out var validPeriod) && validPeriod.ValueKind == JsonValueKind.Object &&
          validPeriod.TryGetProperty("start", out var startProp) && TryGetDate(startProp, out var validStart))
      {
        sliceTime = validStart;
      }
      else if (firstItem.TryGetProperty("update_timestamp", out var updateProp) && TryGetDate(updateProp, out var updatedAt))
      {
        sliceTime = updatedAt;
      }
      else if (firstItem.TryGetProperty("timestamp", out var tsProp) && TryGetDate(tsProp, out var ts))
      {
        sliceTime = ts;
      }

      var areas = new List<SingaporeNeaAreaForecast>(metadataNode.GetArrayLength());
      foreach (var meta in metadataNode.EnumerateArray())
      {
        if (meta.ValueKind != JsonValueKind.Object) continue;
        if (!meta.TryGetProperty("name", out var nameProp) || nameProp.ValueKind != JsonValueKind.String) continue;
        var name = nameProp.GetString()?.Trim();
        if (string.IsNullOrWhiteSpace(name) || !forecastByArea.TryGetValue(name, out var summary)) continue;

        if (!meta.TryGetProperty("label_location", out var locNode) || locNode.ValueKind != JsonValueKind.Object) continue;
        if (!locNode.TryGetProperty("latitude", out var latProp) || !latProp.TryGetDouble(out var lat)) continue;
        if (!locNode.TryGetProperty("longitude", out var lngProp) || !lngProp.TryGetDouble(out var lng)) continue;

        var slice = new WeatherTimeSlice
        {
          Label = name,
          Time = sliceTime,
          Summary = summary,
          Icon = GetIconForSummaryString(summary, sliceTime),
          AreaLatitude = lat,
          AreaLongitude = lng
        };
        areas.Add(new SingaporeNeaAreaForecast(name, lat, lng, slice));
      }

      return areas;
    }

    internal static IReadOnlyList<WeatherTimeSlice> SelectNearestAreaSlice(
      IReadOnlyList<WeatherTimeSlice> slices,
      double latitude,
      double longitude)
    {
      WeatherTimeSlice? nearest = null;
      double bestDistance = double.MaxValue;
      for (int i = 0; i < slices.Count; i++)
      {
        var candidate = slices[i];
        if (!candidate.AreaLatitude.HasValue || !candidate.AreaLongitude.HasValue) continue;
        double dist = GeoMath.DistanceKilometers(latitude, longitude, candidate.AreaLatitude.Value, candidate.AreaLongitude.Value);
        if (dist < bestDistance)
        {
          bestDistance = dist;
          nearest = candidate;
        }
      }

      return nearest is not null ? [nearest] : slices;
    }

    internal static IReadOnlyList<WeatherTimeSlice> ShapeSingaporeNeaAreaSlices(JsonElement root, string label)
    {
      var areas = ShapeSingaporeNeaAreas(root, label);
      if (areas.Count == 0)
      {
        return Array.Empty<WeatherTimeSlice>();
      }

      var slices = new WeatherTimeSlice[areas.Count];
      for (int i = 0; i < areas.Count; i++)
      {
        slices[i] = areas[i].Slice;
      }

      return slices;
    }

    internal static IReadOnlyList<WeatherTimeSlice> SelectNearestSingaporeNeaSlice(
      JsonElement root,
      double latitude,
      double longitude,
      IReadOnlyList<WeatherTimeSlice>? fallback,
      string label)
    {
      var slices = ShapeSingaporeNeaAreaSlices(root, label);
      return slices.Count == 0
        ? ExtractSingleSlice(root, fallback, label)
        : SelectNearestAreaSlice(slices, latitude, longitude);
    }

    private static bool AppendSingleSlices(JsonElement root, List<WeatherTimeSlice> destination, string label)
    {
      var fields = new WeatherFields();
      CollectFields(root, 0, ref fields);

      double? temperature = fields.Temperature ?? fields.MaximumTemperature;
      double? probability = NormalizeProbability(fields.Probability);
      DateTimeOffset time = fields.Time ?? DateTimeOffset.UtcNow;

      if (fields.MorningForecast != null || fields.AfternoonForecast != null || fields.NightForecast != null)
      {
        AddPeriodForecast(destination, "Pagi", time, fields.MorningForecast, temperature, probability, in fields);
        AddPeriodForecast(destination, "Petang", time.AddHours(6), fields.AfternoonForecast, temperature, probability, in fields);
        AddPeriodForecast(destination, "Malam", time.AddHours(12), fields.NightForecast, temperature, probability, in fields);
        return true;
      }

      string? summary = fields.Summary;
      string? icon = null;
      if (summary == null)
      {
        if (fields.WeatherCode.HasValue)
        {
          (summary, icon) = MapWmoCode(fields.WeatherCode.Value, IsNight(time));
        }
      }
      else
      {
        icon = GetIconForSummaryString(summary, time);
      }

      if (temperature is null && fields.Precipitation is null && probability is null && summary is null && fields.Wind is null)
      {
        return false;
      }

      AddFieldSlice(destination, label, time, temperature, probability, in fields, summary, icon);
      return true;
    }

    private static void AddPeriodForecast(
      List<WeatherTimeSlice> destination,
      string label,
      DateTimeOffset sliceTime,
      string? forecast,
      double? temperature,
      double? probability,
      in WeatherFields fields)
    {
      if (forecast is not null)
      {
        AddFieldSlice(destination, label, sliceTime, temperature, probability, in fields, forecast, GetIconForSummaryString(forecast, sliceTime));
      }
    }

    private static void AddFieldSlice(
      List<WeatherTimeSlice> destination,
      string label,
      DateTimeOffset time,
      double? temperature,
      double? probability,
      in WeatherFields fields,
      string? summary,
      string? icon) =>
      destination.Add(new WeatherTimeSlice
      {
        Label = label,
        Time = time,
        TemperatureC = temperature,
        MinTemperatureC = fields.MinimumTemperature,
        MaxTemperatureC = fields.MaximumTemperature,
        PrecipitationMm = fields.Precipitation,
        ProbabilityOfRain = probability,
        Wind = fields.Wind,
        Summary = summary,
        Icon = icon
      });

    private static bool IsNightLocalHour(int hour) =>
      hour is < 7 or > 19;

    private static bool IsNight(DateTimeOffset time) =>
      IsNightLocalHour(MalaysiaTime.Convert(time).Hour);

    private static double? NormalizeProbability(double? probability)
    {
      if (probability is null) return null;
      double value = probability.Value;
      if (value >= 1 && value <= 100) return value / 100d;
      if (value > 0 && value < 1) return value;
      return 0;
    }

    private static void CollectFields(JsonElement element, int depth, ref WeatherFields fields)
    {
      if (depth >= MaxTraversalDepth)
      {
        return;
      }

      if (element.ValueKind == JsonValueKind.Array)
      {
        foreach (JsonElement item in element.EnumerateArray())
        {
          CollectFields(item, depth + 1, ref fields);
        }

        return;
      }

      if (element.ValueKind != JsonValueKind.Object)
      {
        return;
      }

      foreach (JsonProperty property in element.EnumerateObject())
      {
        JsonElement value = property.Value;
        if (value.ValueKind == JsonValueKind.Object)
        {
          CollectFields(value, depth + 1, ref fields);
          continue;
        }

        switch (ClassifyProperty(property))
        {
          case WeatherFieldKind.Temperature:
            AssignFirstNumber(ref fields.Temperature, value);
            break;
          case WeatherFieldKind.MaximumTemperature:
            AssignFirstNumber(ref fields.MaximumTemperature, value);
            break;
          case WeatherFieldKind.MinimumTemperature:
            AssignFirstNumber(ref fields.MinimumTemperature, value);
            break;
          case WeatherFieldKind.Precipitation:
            AssignFirstNumber(ref fields.Precipitation, value);
            break;
          case WeatherFieldKind.Probability:
            AssignFirstNumber(ref fields.Probability, value);
            break;
          case WeatherFieldKind.WeatherCode:
            AssignFirstNumber(ref fields.WeatherCode, value);
            break;
          case WeatherFieldKind.Wind:
            AssignFirstString(ref fields.Wind, value);
            break;
          case WeatherFieldKind.MorningForecast:
            AssignFirstString(ref fields.MorningForecast, value);
            break;
          case WeatherFieldKind.AfternoonForecast:
            AssignFirstString(ref fields.AfternoonForecast, value);
            break;
          case WeatherFieldKind.NightForecast:
            AssignFirstString(ref fields.NightForecast, value);
            break;
          case WeatherFieldKind.Summary:
            AssignFirstString(ref fields.Summary, value);
            break;
          case WeatherFieldKind.Time:
            if (fields.Time is null && TryGetDate(value, out var time))
              fields.Time = time;
            break;
        }

        if (value.ValueKind == JsonValueKind.Array)
        {
          CollectFields(value, depth + 1, ref fields);
        }
      }
    }

    private static void AssignFirstNumber(ref double? target, JsonElement value)
    {
      if (target is null && TryGetFirstDouble(value, out var parsed))
        target = parsed;
    }

    private static void AssignFirstString(ref string? target, JsonElement value)
    {
      if (target is null && value.ValueKind == JsonValueKind.String)
        target = value.GetString();
    }

    private static bool TryGetFirstDouble(JsonElement element, out double value)
    {
      if (element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out value))
      {
        return true;
      }

      if (element.ValueKind == JsonValueKind.Array)
      {
        foreach (JsonElement item in element.EnumerateArray())
        {
          if (item.ValueKind == JsonValueKind.Number && item.TryGetDouble(out value))
          {
            return true;
          }
        }
      }

      value = default;
      return false;
    }

    private static bool TryGetDate(JsonElement element, out DateTimeOffset value)
      => TryGetDate(element, null, out value);

    private static bool TryGetDate(JsonElement element, TimeSpan? utcOffset, out DateTimeOffset value)
    {
      if (element.ValueKind == JsonValueKind.String)
      {
        string? text = element.GetString();
        if (utcOffset.HasValue &&
            DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var localTime) &&
            localTime.Kind == DateTimeKind.Unspecified)
        {
          value = new DateTimeOffset(localTime, utcOffset.Value);
          return true;
        }

        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out value))
        {
          return true;
        }
      }

      if (element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out long epoch))
      {
        try
        {
          value = DateTimeOffset.FromUnixTimeSeconds(epoch);
          return true;
        }
        catch (ArgumentOutOfRangeException)
        {
          // Continue searching for a valid date field.
        }
      }

      value = default;
      return false;
    }

    private static TimeSpan? GetUtcOffset(JsonElement root)
    {
      if (root.TryGetProperty("utc_offset_seconds", out var offsetElement) &&
          offsetElement.TryGetInt32(out int offsetSeconds) &&
          offsetSeconds % 60 == 0 &&
          offsetSeconds is >= -50400 and <= 50400)
      {
        return TimeSpan.FromSeconds(offsetSeconds);
      }

      return null;
    }

    private struct WeatherFields
    {
      public double? Temperature;
      public double? MaximumTemperature;
      public double? MinimumTemperature;
      public double? Precipitation;
      public double? Probability;
      public double? WeatherCode;
      public DateTimeOffset? Time;
      public string? Wind;
      public string? MorningForecast;
      public string? AfternoonForecast;
      public string? NightForecast;
      public string? Summary;
    }

    private enum WeatherFieldKind
    {
      None,
      Temperature,
      MaximumTemperature,
      MinimumTemperature,
      Precipitation,
      Probability,
      WeatherCode,
      Wind,
      MorningForecast,
      AfternoonForecast,
      NightForecast,
      Summary,
      Time
    }

    private static readonly string[] IgnoredPropertyNames = ["location", "name", "location_name", "id"];

    private static WeatherFieldKind ClassifyProperty(JsonProperty property)
    {
      if (MatchesAnyName(property, IgnoredPropertyNames)) return WeatherFieldKind.None;
      if (MatchesAnyName(property, TimeNames)) return WeatherFieldKind.Time;
      if (MatchesAnyName(property, MaximumTemperatureNames)) return WeatherFieldKind.MaximumTemperature;
      if (MatchesAnyName(property, MinimumTemperatureNames)) return WeatherFieldKind.MinimumTemperature;
      if (MatchesAnyName(property, PrecipitationNames)) return WeatherFieldKind.Precipitation;
      if (MatchesAnyName(property, ProbabilityNames)) return WeatherFieldKind.Probability;
      if (MatchesAnyName(property, MorningForecastNames)) return WeatherFieldKind.MorningForecast;
      if (MatchesAnyName(property, AfternoonForecastNames)) return WeatherFieldKind.AfternoonForecast;
      if (MatchesAnyName(property, NightForecastNames)) return WeatherFieldKind.NightForecast;
      if (MatchesAnyName(property, WindNames)) return WeatherFieldKind.Wind;
      if (MatchesAnyName(property, TemperatureNames)) return WeatherFieldKind.Temperature;
      if (MatchesAnyName(property, WeatherCodeNames)) return WeatherFieldKind.WeatherCode;
      if (MatchesAnyName(property, SummaryNames)) return WeatherFieldKind.Summary;

      return WeatherFieldKind.None;
    }

    /// <summary>
    /// Manual loop to match property names — avoids LINQ .Any() delegate and property.Name string allocation on hot path.
    /// Falls back to case-insensitive check so PascalCase / uppercase JSON properties from external APIs are not missed.
    /// </summary>
    private static bool MatchesAnyName(JsonProperty property, string[] names)
    {
      for (int i = 0; i < names.Length; i++)
      {
        if (property.NameEquals(names[i]))
          return true;
      }

      return MatchesAnyName(property.Name, names);
    }

    private static bool MatchesAnyName(string propertyName, string[] names)
    {
      for (int i = 0; i < names.Length; i++)
      {
        if (string.Equals(names[i], propertyName, StringComparison.OrdinalIgnoreCase))
          return true;
      }

      return false;
    }

    private static (string Summary, string Icon) MapWmoCode(double code, bool isNight = false)
    {
      int c = (int)code;
      return c switch
      {
        0 => ("Clear sky", isNight ? "bi-moon-stars-fill text-primary" : "bi-sun-fill text-warning"),
        1 => ("Mainly clear", isNight ? "bi-moon-stars-fill text-primary" : "bi-sun-fill text-warning"),
        2 => ("Partly cloudy", isNight ? "bi-cloud-moon-fill text-secondary" : "bi-cloud-sun-fill text-primary"),
        3 => ("Overcast", "bi-clouds-fill text-secondary"),
        45 => ("Fog", "bi-cloud-fog2-fill text-secondary"),
        48 => ("Depositing rime fog", "bi-cloud-fog2-fill text-secondary"),
        51 => ("Light drizzle", "bi-cloud-drizzle text-info"),
        53 => ("Moderate drizzle", "bi-cloud-drizzle-fill text-info"),
        55 => ("Dense drizzle", "bi-cloud-drizzle-fill text-info"),
        56 => ("Light freezing drizzle", "bi-cloud-sleet-fill text-info"),
        57 => ("Dense freezing drizzle", "bi-cloud-sleet-fill text-info"),
        61 => ("Slight rain", "bi-cloud-drizzle-fill text-info"),
        63 => ("Moderate rain", "bi-cloud-rain-fill text-primary"),
        65 => ("Heavy rain", "bi-cloud-rain-heavy-fill text-primary"),
        66 => ("Light freezing rain", "bi-cloud-sleet-fill text-info"),
        67 => ("Heavy freezing rain", "bi-cloud-sleet-fill text-info"),
        71 => ("Slight snow fall", "bi-snow text-primary"),
        73 => ("Moderate snow fall", "bi-snow text-primary"),
        75 => ("Heavy snow fall", "bi-cloud-snow-fill text-primary"),
        77 => ("Snow grains", "bi-snow text-primary"),
        80 => ("Slight rain showers", "bi-cloud-drizzle-fill text-info"),
        81 => ("Moderate rain showers", "bi-cloud-rain-fill text-primary"),
        82 => ("Violent rain showers", "bi-cloud-rain-heavy-fill text-primary"),
        85 => ("Slight snow showers", "bi-snow text-primary"),
        86 => ("Heavy snow showers", "bi-cloud-snow-fill text-primary"),
        95 => ("Thunderstorm", "bi-cloud-lightning-rain-fill text-warning"),
        96 => ("Thunderstorm with slight hail", "bi-cloud-hail text-warning"),
        99 => ("Thunderstorm with heavy hail", "bi-cloud-hail text-warning"),
        _ => ("N/A", "bi-cloud text-secondary")
      };
    }

    private static string GetIconForSummaryString(string? summary, DateTimeOffset time)
    {
      if (string.IsNullOrWhiteSpace(summary)) return "bi-cloud text-secondary";

      bool isNight = IsNight(time);

      if (ContainsIgnoreCase(summary, "ribut petir") || ContainsIgnoreCase(summary, "thunder") || ContainsIgnoreCase(summary, "lightning") || ContainsIgnoreCase(summary, "squall"))
      {
        if (ContainsIgnoreCase(summary, "hail") || ContainsIgnoreCase(summary, "batu")) return "bi-cloud-hail text-warning";
        if (ContainsIgnoreCase(summary, "beberapa tempat") || ContainsIgnoreCase(summary, "satu dua tempat") || ContainsIgnoreCase(summary, "few places") || ContainsIgnoreCase(summary, "isolated")) return "bi-cloud-lightning-fill text-warning";
        return "bi-cloud-lightning-rain-fill text-warning";
      }
      if (ContainsIgnoreCase(summary, "snow") || ContainsIgnoreCase(summary, "salji"))
      {
        if (ContainsIgnoreCase(summary, "heavy") || ContainsIgnoreCase(summary, "lebat")) return "bi-cloud-snow-fill text-primary";
        return "bi-snow text-primary";
      }
      if (ContainsIgnoreCase(summary, "freezing") || ContainsIgnoreCase(summary, "beku")) return "bi-cloud-sleet-fill text-info";
      if (ContainsIgnoreCase(summary, "fog") || ContainsIgnoreCase(summary, "kabus") || ContainsIgnoreCase(summary, "haze") || ContainsIgnoreCase(summary, "rime")) return "bi-cloud-fog2-fill text-secondary";
      if (ContainsIgnoreCase(summary, "heavy rain") || ContainsIgnoreCase(summary, "violent") || ContainsIgnoreCase(summary, "hujan lebat")) return "bi-cloud-rain-heavy-fill text-primary";
      if (ContainsIgnoreCase(summary, "moderate rain") || ContainsIgnoreCase(summary, "hujan sederhana")) return "bi-cloud-rain-fill text-primary";
      if (ContainsIgnoreCase(summary, "slight rain") || ContainsIgnoreCase(summary, "hujan renyai") || ContainsIgnoreCase(summary, "beberapa tempat")) return "bi-cloud-drizzle-fill text-info";
      if (ContainsIgnoreCase(summary, "drizzle") || ContainsIgnoreCase(summary, "gerimis"))
      {
        if (ContainsIgnoreCase(summary, "light") || ContainsIgnoreCase(summary, "ringan")) return "bi-cloud-drizzle text-info";
        return "bi-cloud-drizzle-fill text-info";
      }
      if (ContainsIgnoreCase(summary, "hujan") || ContainsIgnoreCase(summary, "rain") || ContainsIgnoreCase(summary, "shower")) return "bi-cloud-rain-fill text-info";
      if (ContainsIgnoreCase(summary, "overcast") || ContainsIgnoreCase(summary, "mendung")) return "bi-clouds-fill text-secondary";
      if (ContainsIgnoreCase(summary, "partly cloudy") || ContainsIgnoreCase(summary, "separa mendung") || ContainsIgnoreCase(summary, "cloudy")) return isNight ? "bi-cloud-moon-fill text-secondary" : "bi-cloud-sun-fill text-primary";
      if (ContainsIgnoreCase(summary, "clear") || ContainsIgnoreCase(summary, "tiada hujan") || ContainsIgnoreCase(summary, "fair") || ContainsIgnoreCase(summary, "sunny") || ContainsIgnoreCase(summary, "cerah")) return isNight ? "bi-moon-stars-fill text-primary" : "bi-sun-fill text-warning";
      return isNight ? "bi-cloud-moon-fill text-secondary" : "bi-cloud-sun-fill text-primary";
    }

    private static bool ContainsIgnoreCase(string value, string candidate) =>
      value.Contains(candidate, StringComparison.OrdinalIgnoreCase);
  }
}
