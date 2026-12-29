namespace MyTransportAppWASM.Core.Auth;

public static class FavoritePlaceHelper
{
  public static string NormalizeKind(string? kind) =>
    kind?.Trim().ToLowerInvariant() switch
    {
      FavoritePlace.KindHome => FavoritePlace.KindHome,
      FavoritePlace.KindWork => FavoritePlace.KindWork,
      _ => FavoritePlace.KindCustom
    };

  public static string DefaultLabelForKind(string kind) =>
    NormalizeKind(kind) switch
    {
      FavoritePlace.KindHome => "Home",
      FavoritePlace.KindWork => "Work",
      _ => string.Empty
    };

  public static string IconForKind(string? kind) =>
    NormalizeKind(kind) switch
    {
      FavoritePlace.KindHome => "🏠",
      FavoritePlace.KindWork => "🏢",
      _ => "📍"
    };

  public static string DisplayLabel(FavoritePlace place, LanguageService? language) =>
    place.Kind switch
    {
      FavoritePlace.KindHome => language?.GetOrDefault("PlaceHome", "Home") ?? "Home",
      FavoritePlace.KindWork => language?.GetOrDefault("PlaceWork", "Work") ?? "Work",
      _ => place.Label
    };

  public static bool HasKind(IReadOnlyList<FavoritePlace> places, string kind)
  {
    foreach (var place in places)
    {
      if (string.Equals(place.Kind, kind, StringComparison.Ordinal))
      {
        return true;
      }
    }
    return false;
  }

  public static FavoritePlace? NormalizePlace(FavoritePlace? place)
  {
    if (place is null) return null;
    if (!GeoMath.IsValidCoordinates(place.Latitude, place.Longitude)) return null;

    var kind = NormalizeKind(place.Kind);
    var id = kind switch
    {
      FavoritePlace.KindHome => FavoritePlace.KindHome,
      FavoritePlace.KindWork => FavoritePlace.KindWork,
      _ => UserSettings.NormalizeText(place.Id, FavoritePlace.MaxIdLength)
    };
    var label = kind is FavoritePlace.KindHome or FavoritePlace.KindWork
      ? UserSettings.NormalizeText(place.Label, FavoritePlace.MaxLabelLength) ?? DefaultLabelForKind(kind)
      : UserSettings.NormalizeText(place.Label, FavoritePlace.MaxLabelLength);
    var address = UserSettings.NormalizeText(place.Address, FavoritePlace.MaxAddressLength);

    if (id is null || label is null || address is null) return null;

    return new FavoritePlace
    {
      Id = id,
      Kind = kind,
      Label = label,
      Address = address,
      Latitude = place.Latitude,
      Longitude = place.Longitude
    };
  }

  public static List<FavoritePlace> NormalizeList(IReadOnlyList<FavoritePlace> places, int? maxFavoritePlaces = null)
  {
    ArgumentNullException.ThrowIfNull(places);
    var limit = maxFavoritePlaces ?? UserSettingsOptions.Default.MaxFavoritePlaces;

    var normalized = new List<FavoritePlace>(Math.Min(places.Count, limit));
    var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    foreach (var place in places)
    {
      if (normalized.Count >= limit) break;
      var item = NormalizePlace(place);
      if (item is null || !seenIds.Add(item.Id)) continue;
      normalized.Add(item);
    }

    return OrderPlaces(normalized);
  }

  public static bool TryUpsert(
    IReadOnlyList<FavoritePlace> current,
    FavoritePlace draft,
    out List<FavoritePlace> updated,
    out bool limitReached,
    string? replaceId = null,
    int? maxFavoritePlaces = null)
  {
    ArgumentNullException.ThrowIfNull(current);
    ArgumentNullException.ThrowIfNull(draft);
    var limit = maxFavoritePlaces ?? UserSettingsOptions.Default.MaxFavoritePlaces;

    limitReached = false;
    var existing = NormalizeList(current, limit);
    var kind = NormalizeKind(draft.Kind);
    var candidateId = kind switch
    {
      FavoritePlace.KindHome => FavoritePlace.KindHome,
      FavoritePlace.KindWork => FavoritePlace.KindWork,
      _ => UserSettings.NormalizeText(draft.Id, FavoritePlace.MaxIdLength) ?? $"place-{Guid.NewGuid():N}"
    };

    var normalized = NormalizePlace(draft with { Id = candidateId, Kind = kind });
    if (normalized is null)
    {
      updated = existing;
      return false;
    }

    if (!string.IsNullOrWhiteSpace(replaceId)
        && !string.Equals(replaceId, normalized.Id, StringComparison.OrdinalIgnoreCase))
    {
      existing.RemoveAll(item =>
        string.Equals(item.Id, replaceId, StringComparison.OrdinalIgnoreCase));
    }

    var replaceIndex = existing.FindIndex(item =>
      string.Equals(item.Id, normalized.Id, StringComparison.OrdinalIgnoreCase));

    if (replaceIndex >= 0)
    {
      existing[replaceIndex] = normalized;
      updated = OrderPlaces(existing);
      return true;
    }

    if (existing.Count >= limit)
    {
      limitReached = true;
      updated = NormalizeList(current, limit);
      return false;
    }

    existing.Add(normalized);
    updated = OrderPlaces(existing);
    return true;
  }

  public static List<FavoritePlace> Remove(IReadOnlyList<FavoritePlace> current, string id)
  {
    ArgumentNullException.ThrowIfNull(current);
    if (string.IsNullOrWhiteSpace(id)) return NormalizeList(current);

    var remaining = new List<FavoritePlace>(current.Count);
    foreach (var place in current)
    {
      if (place is null || string.Equals(place.Id, id, StringComparison.OrdinalIgnoreCase))
      {
        continue;
      }
      remaining.Add(place);
    }

    return NormalizeList(remaining);
  }

  private static List<FavoritePlace> OrderPlaces(List<FavoritePlace> places)
  {
    FavoritePlace? home = null;
    FavoritePlace? work = null;
    var custom = new List<FavoritePlace>(places.Count);

    foreach (var place in places)
    {
      if (string.Equals(place.Kind, FavoritePlace.KindHome, StringComparison.Ordinal))
      {
        home ??= place;
      }
      else if (string.Equals(place.Kind, FavoritePlace.KindWork, StringComparison.Ordinal))
      {
        work ??= place;
      }
      else
      {
        custom.Add(place);
      }
    }

    var ordered = new List<FavoritePlace>(places.Count);
    if (home is not null) ordered.Add(home);
    if (work is not null) ordered.Add(work);
    ordered.AddRange(custom);
    return ordered;
  }
}
