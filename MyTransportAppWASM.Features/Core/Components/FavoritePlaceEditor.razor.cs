using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace MyTransportAppWASM.Features.Core.Components;

public partial class FavoritePlaceEditor : FeatureComponentBase, IAsyncDisposable
{
  [Inject] private ILocationService LocationService { get; set; } = default!;
  [Inject] private IJSRuntime JS { get; set; } = default!;
  [Inject] private IConfiguration Config { get; set; } = default!;
  [Inject] private ILogger<FavoritePlaceEditor> Logger { get; set; } = default!;

  private IPlaceResolutionService PlaceResolutionService => GetFeatureService<IPlaceResolutionService>();

  [CascadingParameter]
  private LanguageService? Language { get; set; }

  [Parameter]
  public string IdPrefix { get; set; } = "favorite-place";

  [Parameter]
  public FavoritePlace? EditingPlace { get; set; }

  [Parameter]
  public string InitialKind { get; set; } = FavoritePlace.KindHome;

  [Parameter]
  public bool HasHome { get; set; }

  [Parameter]
  public bool HasWork { get; set; }

  [Parameter]
  public EventCallback<FavoritePlace> OnSave { get; set; }

  [Parameter]
  public EventCallback OnCancel { get; set; }

  private readonly TransitMapJsAdapter _mapAdapter = new();
  private DotNetObjectReference<FavoritePlaceEditor>? _dotNetRef;
  private string _kind = FavoritePlace.KindHome;
  private string _customLabel = string.Empty;
  private string _searchText = string.Empty;
  private double? _selectedLat;
  private double? _selectedLng;
  private string? _selectedAddress;
  private string? _validationError;
  private bool _isSubmitting;
  private bool _isLocating;
  private bool _isDisposed;
  private readonly CancellationTokenSource _cts = new();

  private string LabelInputId => $"{IdPrefix}-label";
  private string SearchInputId => $"{IdPrefix}-search";
  private string SearchFieldId => $"{SearchInputId}-field";
  private string SearchLabelId => $"{SearchInputId}-label";

  private bool IsHomeKindDisabled =>
    HasHome && !string.Equals(EditingPlace?.Kind, FavoritePlace.KindHome, StringComparison.Ordinal);

  private bool IsWorkKindDisabled =>
    HasWork && !string.Equals(EditingPlace?.Kind, FavoritePlace.KindWork, StringComparison.Ordinal);

  protected override void OnInitialized()
  {
    _validationError = null;

    if (EditingPlace is not null)
    {
      _kind = FavoritePlaceHelper.NormalizeKind(EditingPlace.Kind);
      _customLabel = _kind == FavoritePlace.KindCustom ? EditingPlace.Label : string.Empty;
      _searchText = EditingPlace.Address;
      _selectedAddress = EditingPlace.Address;
      _selectedLat = EditingPlace.Latitude;
      _selectedLng = EditingPlace.Longitude;
    }
    else
    {
      var initial = FavoritePlaceHelper.NormalizeKind(InitialKind);
      _kind = (initial == FavoritePlace.KindHome && IsHomeKindDisabled)
        || (initial == FavoritePlace.KindWork && IsWorkKindDisabled)
        ? FavoritePlace.KindCustom
        : initial;
      _customLabel = string.Empty;
      _searchText = string.Empty;
      _selectedAddress = null;
      _selectedLat = null;
      _selectedLng = null;
    }
  }

  private void SelectKind(string kind)
  {
    var normalized = FavoritePlaceHelper.NormalizeKind(kind);
    if ((normalized == FavoritePlace.KindHome && IsHomeKindDisabled)
        || (normalized == FavoritePlace.KindWork && IsWorkKindDisabled))
    {
      return;
    }

    _kind = normalized;
    _validationError = null;
  }

  private async Task UseCurrentLocationAsync()
  {
    if (_isLocating || _isSubmitting || _isDisposed) return;
    _isLocating = true;
    _validationError = null;

    try
    {
      var pos = await LocationService.GetCurrentLocationAsync(forceRefresh: true);
      if (_isDisposed) return;

      if (pos is null || !GeoMath.IsValidCoordinates(pos.Latitude, pos.Longitude))
      {
        _validationError = T("LocationPermissionError", "Could not access your current location.");
        return;
      }

      var address = await PlaceResolutionService.ReverseGeocodeAsync(pos.Latitude, pos.Longitude, _cts.Token);
      if (_isDisposed) return;

      var resolvedAddress = !string.IsNullOrWhiteSpace(address)
        ? address
        : FormattableString.Invariant($"{pos.Latitude:F5}, {pos.Longitude:F5}");
      _searchText = resolvedAddress;
      _selectedAddress = resolvedAddress;
      _selectedLat = pos.Latitude;
      _selectedLng = pos.Longitude;
      await SyncAutocompleteValueAsync(resolvedAddress, pos.Latitude, pos.Longitude);
    }
    catch (OperationCanceledException)
    {
    }
    finally
    {
      _isLocating = false;
    }
  }

  private async Task HandleSubmitAsync()
  {
    if (_isSubmitting || _isLocating || _isDisposed) return;
    _isSubmitting = true;
    _validationError = null;

    try
    {
      var label = _kind == FavoritePlace.KindCustom
        ? _customLabel.Trim()
        : FavoritePlaceHelper.DefaultLabelForKind(_kind);

      if (string.IsNullOrWhiteSpace(label))
      {
        _validationError = T("FavoritePlaceLabelRequired", "Enter a label for this place.");
        return;
      }

      if (string.IsNullOrWhiteSpace(_searchText))
      {
        _validationError = T("FavoritePlaceAddressRequired", "Enter or select an address.");
        return;
      }

      if (_selectedLat is null || _selectedLng is null)
      {
        var selectedCoords = await TryGetAutocompleteLocationAsync();
        if (_isDisposed) return;

        if (selectedCoords is not null)
        {
          _selectedLat = selectedCoords.Lat;
          _selectedLng = selectedCoords.Lng;
          _selectedAddress = _searchText.Trim();
        }
        else
        {
          var geocoded = await PlaceResolutionService.GeocodeAsync(_searchText.Trim(), _cts.Token);
          if (_isDisposed) return;

          if (geocoded is null)
          {
            _validationError = T("FavoritePlaceAddressNotFound", "Could not resolve that address. Try a full address or coordinates.");
            return;
          }

          var resolvedAddress = !string.IsNullOrWhiteSpace(geocoded.Value.FormattedAddress)
            ? geocoded.Value.FormattedAddress
            : _searchText.Trim();
          _selectedLat = geocoded.Value.Lat;
          _selectedLng = geocoded.Value.Lng;
          _selectedAddress = resolvedAddress;
        }
      }

      if (_isDisposed) return;

      var draft = new FavoritePlace
      {
        Id = EditingPlace is not null && string.Equals(EditingPlace.Kind, _kind, StringComparison.Ordinal)
          ? EditingPlace.Id
          : string.Empty,
        Kind = _kind,
        Label = label,
        Address = _selectedAddress ?? _searchText.Trim(),
        Latitude = _selectedLat!.Value,
        Longitude = _selectedLng!.Value
      };

      await OnSave.InvokeAsync(draft);
    }
    catch (OperationCanceledException)
    {
    }
    finally
    {
      _isSubmitting = false;
    }
  }

  private string T(string key, string fallback) =>
    Language?.GetOrDefault(key, fallback) ?? fallback;
}
