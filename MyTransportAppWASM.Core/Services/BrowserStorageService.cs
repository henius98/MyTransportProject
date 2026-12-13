using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace MyTransportAppWASM.Core.Services;

public sealed class BrowserStorageService(IJSRuntime jsRuntime, ILogger<BrowserStorageService>? logger = null) : IBrowserStorageService
{
  public async ValueTask<string?> GetStringAsync(
    string key,
    CancellationToken cancellationToken = default)
  {
    try
    {
      var value = await jsRuntime.InvokeAsync<string?>(
        "localStorage.getItem",
        cancellationToken,
        [key]);

      if (value is null || string.Equals(value, "null", StringComparison.Ordinal))
      {
        return null;
      }

      // Blazored.LocalStorage v4 JSON-encoded strings. Accept those existing values
      // while also supporting raw strings written by theme-manager.js.
      if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
      {
        if (!value.Contains('\\'))
        {
          return value[1..^1];
        }

        try
        {
          using var document = JsonDocument.Parse(value);
          return document.RootElement.ValueKind == JsonValueKind.String
            ? document.RootElement.GetString()
            : value;
        }
        catch (JsonException)
        {
          // Preserve malformed legacy data as a raw value rather than losing it.
        }
      }

      return value;
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      if (logger?.IsEnabled(LogLevel.Debug) == true)
      {
        logger.LogDebug(ex, "Failed to read localStorage key '{Key}'.", key);
      }
      return null;
    }
  }

  public async ValueTask SetStringAsync(
    string key,
    string value,
    CancellationToken cancellationToken = default)
  {
    try
    {
      await jsRuntime.InvokeVoidAsync("localStorage.setItem", cancellationToken, key, value);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      logger?.LogWarning(ex, "Failed to write localStorage key '{Key}'.", key);
    }
  }

  public async ValueTask RemoveAsync(
    string key,
    CancellationToken cancellationToken = default)
  {
    try
    {
      await jsRuntime.InvokeVoidAsync("localStorage.removeItem", cancellationToken, key);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      if (logger?.IsEnabled(LogLevel.Debug) == true)
      {
        logger.LogDebug(ex, "Failed to remove localStorage key '{Key}'.", key);
      }
    }
  }
}
