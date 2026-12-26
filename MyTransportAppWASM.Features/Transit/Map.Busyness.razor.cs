using Microsoft.Extensions.Logging;

namespace MyTransportAppWASM.Features.Transit;

public partial class Map
{
  private BusynessPanelState BuildBusynessPanelState() =>
    new(
      HasFeed: Session.HasSelectedBusynessFeed,
      ShowOverlay: Session.ShowBusynessOverlay,
      SelectedDirectionId: Session.SelectedBusynessDirectionId,
      DirectionOptions: Session.BusynessDirectionOptions,
      IsUnavailable: Session.IsBusynessUnavailable);

  private JsBusynessLabels BuildBusynessLabels() =>
    new(
      SectionTitle: Language.GetOrDefault("BusynessSectionTitle", "Busyness"),
      Low: Language.GetOrDefault("BusynessTierLow", "Low"),
      Moderate: Language.GetOrDefault("BusynessTierModerate", "Moderate"),
      High: Language.GetOrDefault("BusynessTierHigh", "High"),
      VeryHigh: Language.GetOrDefault("BusynessTierVeryHigh", "Very high"),
      LineScore: Language.GetOrDefault("BusynessLineScoreLabel", "Line score"),
      DailyEntries: Language.GetOrDefault("BusynessDailyEntriesLabel", "Daily entries (30d)"),
      DailyExits: Language.GetOrDefault("BusynessDailyExitsLabel", "Daily exits (30d)"),
      DailyTransfers: Language.GetOrDefault("BusynessDailyTransfersLabel", "Daily transfers (30d)"),
      DailyTransfers90d: Language.GetOrDefault("BusynessDailyTransfers90dLabel", "Daily transfers (90d)"),
      DailyTotal: Language.GetOrDefault("BusynessDailyTotal90dLabel", "Daily total (90d)"),
      AdjacentSegments: Language.GetOrDefault("BusynessAdjacentSegmentsLabel", "Onboard load"),
      Utilization: Language.GetOrDefault("BusynessUtilizationLabel", "Utilization"),
      AvgTrainLoad: Language.GetOrDefault("BusynessAvgTrainLoadLabel", "Avg train load (30d)"),
      AvgTrainLoad90d: Language.GetOrDefault("BusynessAvgTrainLoad90dLabel", "Avg train load (90d)"),
      DailyOnboard: Language.GetOrDefault("BusynessDailyOnboardLabel", "Daily onboard (30d)"),
      DailyOnboard90d: Language.GetOrDefault("BusynessDailyOnboard90dLabel", "Daily onboard (90d)"),
      NinetyDaySummary: Language.GetOrDefault("BusynessNinetyDaySummary", "90-day average & samples"),
      SampleDays: Language.GetOrDefault("BusynessSampleDaysLabel", "Sample days"),
      HistoricalFootnote: Language.GetOrDefault("BusynessHistoricalFootnote", "Historical avg"),
      DayAll: Language.GetOrDefault("BusynessDayAll", "All days"),
      DayWeekday: Language.GetOrDefault("BusynessDayWeekday", "Weekday"),
      DayWeekend: Language.GetOrDefault("BusynessDayWeekend", "Weekend"),
      DayMon: Language.GetOrDefault("BusynessDayMon", "Mon"),
      DayTue: Language.GetOrDefault("BusynessDayTue", "Tue"),
      DayWed: Language.GetOrDefault("BusynessDayWed", "Wed"),
      DayThu: Language.GetOrDefault("BusynessDayThu", "Thu"),
      DayFri: Language.GetOrDefault("BusynessDayFri", "Fri"),
      DaySat: Language.GetOrDefault("BusynessDaySat", "Sat"),
      DaySun: Language.GetOrDefault("BusynessDaySun", "Sun"));

  private JsStaticBusynessPayload? BuildStaticBusynessPayload()
  {
    var busyness = Session.ActiveBusynessData;
    if (busyness is null) return null;

    return new JsStaticBusynessPayload(
      Enabled: Session.ShowBusynessOverlay,
      DirectionId: Session.SelectedBusynessDirectionId,
      DayScope: busyness.DayScope,
      DataAsOf: busyness.DataAsOf,
      Stations: busyness.Stations ?? [],
      Segments: busyness.Segments ?? [],
      Labels: BuildBusynessLabels());
  }

  private async Task ToggleStaticBusynessAsync(ChangeEventArgs args)
  {
    var enabled = args.Value switch
    {
      bool b => b,
      string s when bool.TryParse(s, out var parsed) => parsed,
      _ => !Session.ShowBusynessOverlay
    };

    if (!Session.SetBusynessOverlayEnabled(enabled)) return;
    await SyncStaticBusynessViewAsync();
  }

  private async Task SelectStaticBusynessDirectionAsync(ChangeEventArgs args)
  {
    var raw = args.Value?.ToString();
    int? directionId = int.TryParse(raw, out var parsed) ? parsed : null;
    if (!Session.SetBusynessDirection(directionId)) return;
    await SyncStaticBusynessViewAsync();
  }

  private async Task SyncStaticBusynessViewAsync()
  {
    if (!_mapAdapter.IsLoaded || _isDisposed || Session.ActiveBusynessData is null) return;

    try
    {
      await _mapAdapter.SetStaticBusynessViewAsync(new JsStaticBusynessViewOptions(
        Session.ShowBusynessOverlay,
        Session.SelectedBusynessDirectionId,
        BuildBusynessLabels()));
    }
    catch (Exception ex) when (ex is JSException or JSDisconnectedException or ObjectDisposedException or OperationCanceledException)
    {
      if (!_isDisposed && ex is JSException && Logger.IsEnabled(LogLevel.Debug))
      {
        Logger.LogDebug("Static busyness view update failed: {Message}", ex.Message);
      }
    }
  }
}
