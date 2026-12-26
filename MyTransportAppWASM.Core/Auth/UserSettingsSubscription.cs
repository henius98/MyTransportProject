using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace MyTransportAppWASM.Core.Auth;

/// <summary>
/// Manages user-scoped <see cref="UserSettings"/> loading, in-flight deduplication,
/// sequence guarding, and <see cref="IUserSettingsService.SettingsChanged"/> subscription.
/// </summary>
public sealed class UserSettingsSubscription : IDisposable
{
  private readonly IUserSettingsService _service;
  private readonly Action<UserSettings> _onChanged;
  private readonly ILogger? _logger;
  private readonly string _debugContext;

  private bool _hasLoaded;
  private string? _loadedUserId;
  private int _loadSeq;
  private Task<bool>? _loadTask;
  private string? _loadTaskUserId;
  private bool _disposed;

  public UserSettingsSubscription(
    IUserSettingsService service,
    Action<UserSettings> onChanged,
    ILogger? logger = null,
    string debugContext = "user settings")
  {
    _service = service ?? throw new ArgumentNullException(nameof(service));
    _onChanged = onChanged ?? throw new ArgumentNullException(nameof(onChanged));
    _logger = logger;
    _debugContext = debugContext;
    _service.SettingsChanged += HandleSettingsChanged;
  }

  public void BumpSequence() => _loadSeq++;

  public Task<bool> EnsureLoadedAsync(
    AuthSessionState? authState,
    Action<UserSettings?> onLoaded,
    Action? onUserChanged = null)
  {
    if (_disposed || authState is { IsInitialized: false })
    {
      return Task.FromResult(false);
    }

    var currentUserId = authState?.UserId;
    if (_hasLoaded && string.Equals(_loadedUserId, currentUserId, StringComparison.Ordinal))
    {
      return Task.FromResult(true);
    }

    if (_loadTask is { IsCompleted: false }
        && string.Equals(_loadTaskUserId, currentUserId, StringComparison.Ordinal))
    {
      return _loadTask;
    }

    if (!string.Equals(_loadedUserId, currentUserId, StringComparison.Ordinal))
    {
      _hasLoaded = false;
      _loadedUserId = null;
      onUserChanged?.Invoke();
    }

    var seq = ++_loadSeq;
    _loadTaskUserId = currentUserId;
    _loadTask = LoadCoreAsync(currentUserId, seq, onLoaded);
    return _loadTask;
  }

  private async Task<bool> LoadCoreAsync(string? userId, int seq, Action<UserSettings?> onLoaded)
  {
    try
    {
      var settings = await _service.GetSettingsAsync();
      if (_disposed || seq != _loadSeq) return false;

      _hasLoaded = true;
      _loadedUserId = userId;
      onLoaded(settings);
      return true;
    }
    catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or JSException)
    {
      if (!_disposed && ex is JSException && _logger?.IsEnabled(LogLevel.Debug) == true)
      {
        _logger.LogDebug("Could not load {Context}: {Message}", _debugContext, ex.Message);
      }
      return false;
    }
  }

  private void HandleSettingsChanged(UserSettings settings)
  {
    if (_disposed) return;
    _onChanged(settings);
  }

  public void Dispose()
  {
    if (_disposed) return;
    _disposed = true;
    _service.SettingsChanged -= HandleSettingsChanged;
  }
}
