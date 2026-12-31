namespace MyTransportAppWASM.Core.Models;

public sealed class UserSettingsOptions
{
  public const string SectionName = "UserSettings";

  public static readonly UserSettingsOptions Default = new();

  public int MaxFavoriteRoutes { get; set; } = 10;
  public int MaxFavoritePlaces { get; set; } = 10;
  public int MaxApiKeysPerProvider { get; set; } = 5;
}
