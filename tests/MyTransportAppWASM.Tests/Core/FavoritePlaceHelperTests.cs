namespace MyTransportAppWASM.Tests.Core;

public class FavoritePlaceHelperTests
{
  [Fact]
  public void NormalizeList_OrdersHomeThenWorkThenCustomAndDropsInvalid()
  {
    var normalized = FavoritePlaceHelper.NormalizeList(
    [
      new FavoritePlace { Id = "gym-1", Kind = "custom", Label = "Gym", Address = "KLCC", Latitude = 3.157, Longitude = 101.712 },
      new FavoritePlace { Id = "ignored", Kind = "work", Label = "Office", Address = "Menara Maybank", Latitude = 3.147, Longitude = 101.699 },
      new FavoritePlace { Id = "ignored-home", Kind = "HOME", Label = "", Address = "123 Jalan Ampang", Latitude = 3.160, Longitude = 101.720 },
      new FavoritePlace { Id = "bad-coords", Kind = "custom", Label = "Bad", Address = "Nowhere", Latitude = 99, Longitude = 101 }
    ]);

    Assert.Equal(3, normalized.Count);
    Assert.Equal("home", normalized[0].Id);
    Assert.Equal("Home", normalized[0].Label);
    Assert.Equal("work", normalized[1].Id);
    Assert.Equal("Office", normalized[1].Label);
    Assert.Equal("gym-1", normalized[2].Id);
  }

  [Fact]
  public void TryUpsert_ReplacesExistingPresetWithoutIncreasingCount()
  {
    var existing = new List<FavoritePlace>
    {
      new() { Id = "home", Kind = "home", Label = "Home", Address = "Old Address", Latitude = 3.10, Longitude = 101.60 }
    };

    var ok = FavoritePlaceHelper.TryUpsert(
      existing,
      new FavoritePlace { Kind = "home", Address = "New Home Address", Latitude = 3.15, Longitude = 101.70 },
      out var updated,
      out var limitReached);

    Assert.True(ok);
    Assert.False(limitReached);
    Assert.Single(updated);
    Assert.Equal("home", updated[0].Id);
    Assert.Equal("New Home Address", updated[0].Address);
  }

  [Fact]
  public void TryUpsert_EnforcesMaxFavoritePlacesLimitForNewEntries()
  {
    var full = Enumerable.Range(0, UserSettingsOptions.Default.MaxFavoritePlaces)
      .Select(i => new FavoritePlace
      {
        Id = $"place-{i}",
        Kind = FavoritePlace.KindCustom,
        Label = $"Place {i}",
        Address = $"Address {i}",
        Latitude = 3.1 + i * 0.01,
        Longitude = 101.6
      })
      .ToList();

    var ok = FavoritePlaceHelper.TryUpsert(
      full,
      new FavoritePlace { Kind = "custom", Label = "Overflow", Address = "Too many", Latitude = 3.5, Longitude = 101.7 },
      out var updated,
      out var limitReached);

    Assert.False(ok);
    Assert.True(limitReached);
    Assert.Equal(UserSettingsOptions.Default.MaxFavoritePlaces, updated.Count);
  }

  [Fact]
  public void TryUpsert_WithReplaceId_SwitchesKindWithoutDuplicatingEvenAtLimit()
  {
    var full = Enumerable.Range(0, UserSettingsOptions.Default.MaxFavoritePlaces)
      .Select(i => new FavoritePlace
      {
        Id = $"place-{i}",
        Kind = FavoritePlace.KindCustom,
        Label = $"Place {i}",
        Address = $"Address {i}",
        Latitude = 3.1 + i * 0.01,
        Longitude = 101.6
      })
      .ToList();

    var promotedOk = FavoritePlaceHelper.TryUpsert(
      full,
      new FavoritePlace { Kind = FavoritePlace.KindHome, Label = "Home", Address = "Address 0", Latitude = 3.1, Longitude = 101.6 },
      out var promoted,
      out var limitReached,
      replaceId: "place-0");

    Assert.True(promotedOk);
    Assert.False(limitReached);
    Assert.Equal(UserSettingsOptions.Default.MaxFavoritePlaces, promoted.Count);
    Assert.Equal(FavoritePlace.KindHome, promoted[0].Id);
    Assert.DoesNotContain(promoted, p => p.Id == "place-0");

    var demotedOk = FavoritePlaceHelper.TryUpsert(
      promoted,
      new FavoritePlace { Kind = FavoritePlace.KindCustom, Label = "Old Home", Address = "Address 0", Latitude = 3.1, Longitude = 101.6 },
      out var demoted,
      out limitReached,
      replaceId: FavoritePlace.KindHome);

    Assert.True(demotedOk);
    Assert.False(limitReached);
    Assert.Equal(UserSettingsOptions.Default.MaxFavoritePlaces, demoted.Count);
    Assert.DoesNotContain(demoted, p => p.Id == FavoritePlace.KindHome);
    Assert.Contains(demoted, p => p.Kind == FavoritePlace.KindCustom && p.Label == "Old Home");
  }

  [Fact]
  public void Remove_DeletesMatchingIdCaseInsensitively()
  {
    var existing = new List<FavoritePlace>
    {
      new() { Id = "home", Kind = "home", Label = "Home", Address = "Addr 1", Latitude = 3.1, Longitude = 101.6 },
      new() { Id = "work", Kind = "work", Label = "Work", Address = "Addr 2", Latitude = 3.2, Longitude = 101.7 }
    };

    var remaining = FavoritePlaceHelper.Remove(existing, "HOME");

    Assert.Single(remaining);
    Assert.Equal("work", remaining[0].Id);
  }
}
