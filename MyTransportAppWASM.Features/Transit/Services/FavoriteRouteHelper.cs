using System.Globalization;
using System.Text;

namespace MyTransportAppWASM.Features.Transit.Services;

internal static class FavoriteRouteHelper
{
  private const string LineSeparator = " → ";
  private static readonly string[] AddressPrefixTokens = ["No.", "No ", "Lot.", "Lot ", "Unit.", "Unit "];

  public static FavoriteRoute Create(
      string origin,
      string destination,
      EnrichedRoute route,
      string travelMode = "TRANSIT")
  {
    ArgumentNullException.ThrowIfNull(route);

    var normalizedOrigin = NormalizePlace(origin);
    var normalizedDestination = NormalizePlace(destination);
    var normalizedMode = string.IsNullOrWhiteSpace(travelMode) ? "TRANSIT" : travelMode.Trim().ToUpperInvariant();
    var lineSummary = ExtractLineSummary(route.OriginalRoute);
    var boardingStop = ExtractBoardingStop(route.OriginalRoute);

    return new FavoriteRoute
    {
      Id = BuildId(normalizedOrigin, normalizedDestination, normalizedMode, lineSummary, boardingStop),
      Origin = normalizedOrigin,
      Destination = normalizedDestination,
      TravelMode = normalizedMode,
      LineSummary = lineSummary,
      BoardingStop = boardingStop
    };
  }

  public static string BuildId(
      string origin,
      string destination,
      string travelMode,
      string? lineSummary,
      string? boardingStop)
  {
    var payload = string.Join(
        '\n',
        NormalizeKeyPart(origin),
        NormalizeKeyPart(destination),
        NormalizeKeyPart(travelMode),
        NormalizeKeyPart(lineSummary),
        NormalizeKeyPart(boardingStop));

    var bytes = Encoding.UTF8.GetBytes(payload);
    var high = ComputeFnv1a64(bytes, 14695981039346656037UL);
    var low = ComputeFnv1a64(bytes, 12638153115695167455UL);
    return $"fav-{high:x16}{low:x16}";
  }

  public static EnrichedRoute? FindMatchingRoute(
      IReadOnlyList<EnrichedRoute> options,
      FavoriteRoute favorite)
  {
    ArgumentNullException.ThrowIfNull(options);
    ArgumentNullException.ThrowIfNull(favorite);

    var targetLines = NormalizeKeyPart(favorite.LineSummary);
    var targetStop = NormalizeKeyPart(favorite.BoardingStop);

    EnrichedRoute? lineOnlyMatch = null;
    foreach (var option in options)
    {
      var optionLines = NormalizeKeyPart(ExtractLineSummary(option.OriginalRoute));
      if (!string.Equals(optionLines, targetLines, StringComparison.Ordinal))
      {
        continue;
      }

      var optionStop = NormalizeKeyPart(ExtractBoardingStop(option.OriginalRoute));
      if (string.Equals(optionStop, targetStop, StringComparison.Ordinal))
      {
        return option;
      }

      lineOnlyMatch ??= option;
    }

    return lineOnlyMatch;
  }

  public static IReadOnlyList<string> SplitLineSummary(string? lineSummary)
  {
    if (string.IsNullOrWhiteSpace(lineSummary))
    {
      return [];
    }

    return lineSummary
        .Split(LineSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
  }

  public static string FormatPlaceLabel(string? place)
  {
    if (string.IsNullOrWhiteSpace(place))
    {
      return string.Empty;
    }

    var trimmed = place.Trim();
    var parts = trimmed.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    if (parts.Length <= 1)
    {
      return trimmed;
    }

    if (parts.Length == 2
        && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out _)
        && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out _))
    {
      return trimmed;
    }

    return IsAddressNumberPrefix(parts[0])
        ? $"{parts[0]}, {parts[1]}"
        : parts[0];
  }

  private static bool IsAddressNumberPrefix(string segment)
  {
    var span = segment.AsSpan().Trim();
    foreach (var prefix in AddressPrefixTokens)
    {
      if (span.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
      {
        span = span[prefix.Length..].TrimStart();
        break;
      }
    }

    var hasDigit = false;
    var letterCount = 0;
    foreach (var ch in span)
    {
      if (char.IsDigit(ch))
      {
        hasDigit = true;
      }
      else if (char.IsLetter(ch))
      {
        letterCount++;
        if (letterCount > 2)
        {
          return false;
        }
      }
      else if (ch is not ('-' or '/' or '.' or ' ' or '#'))
      {
        return false;
      }
    }

    return hasDigit;
  }

  public static string? ExtractLineSummary(GoogleRoute route)
  {
    ArgumentNullException.ThrowIfNull(route);

    var lines = new List<string>();
    foreach (var segment in route.Segments)
    {
      if (string.Equals(segment.TravelMode, "WALKING", StringComparison.OrdinalIgnoreCase))
      {
        continue;
      }

      var label = !string.IsNullOrWhiteSpace(segment.LineShortName)
          ? segment.LineShortName.Trim()
          : segment.LineName?.Trim();
      if (!string.IsNullOrEmpty(label))
      {
        lines.Add(label);
      }
    }

    if (lines.Count == 0)
    {
      foreach (var step in route.TransitSteps)
      {
        var label = !string.IsNullOrWhiteSpace(step.LineShortName)
            ? step.LineShortName.Trim()
            : step.LineName?.Trim();
        if (!string.IsNullOrEmpty(label))
        {
          lines.Add(label);
        }
      }
    }

    if (lines.Count == 0)
    {
      return null;
    }

    return Truncate(string.Join(LineSeparator, lines), FavoriteRoute.MaxDetailLength);
  }

  public static string? ExtractBoardingStop(GoogleRoute route)
  {
    ArgumentNullException.ThrowIfNull(route);

    var stop = route.Segments
        .FirstOrDefault(s =>
            !string.Equals(s.TravelMode, "WALKING", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(s.DepartureStopName))
        ?.DepartureStopName?.Trim();

    if (string.IsNullOrEmpty(stop))
    {
      stop = route.TransitSteps
          .FirstOrDefault(s => !string.IsNullOrWhiteSpace(s.DepartureStopName))
          ?.DepartureStopName?.Trim();
    }

    return string.IsNullOrEmpty(stop) ? null : Truncate(stop, FavoriteRoute.MaxDetailLength);
  }

  private static string NormalizePlace(string? value)
  {
    var trimmed = value?.Trim() ?? string.Empty;
    return Truncate(trimmed, FavoriteRoute.MaxPlaceLength);
  }

  private static string Truncate(string value, int maxLength) =>
      value.Length <= maxLength ? value : value[..maxLength];

  private static string NormalizeKeyPart(string? value)
  {
    if (string.IsNullOrWhiteSpace(value))
    {
      return string.Empty;
    }

    var trimmed = value.Trim();
    var builder = new StringBuilder(trimmed.Length);
    var previousWasWhitespace = false;
    foreach (var ch in trimmed)
    {
      if (char.IsWhiteSpace(ch))
      {
        if (!previousWasWhitespace)
        {
          builder.Append(' ');
          previousWasWhitespace = true;
        }
      }
      else
      {
        builder.Append(char.ToUpperInvariant(ch));
        previousWasWhitespace = false;
      }
    }

    return builder.ToString();
  }

  private static ulong ComputeFnv1a64(byte[] bytes, ulong offsetBasis)
  {
    const ulong prime = 1099511628211UL;
    var hash = offsetBasis;
    foreach (var b in bytes)
    {
      hash ^= b;
      hash *= prime;
    }

    return hash;
  }
}
