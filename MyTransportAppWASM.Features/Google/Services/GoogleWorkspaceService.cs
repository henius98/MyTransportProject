using System.Diagnostics.CodeAnalysis;
using Microsoft.JSInterop;

namespace MyTransportAppWASM.Features.Google.Services;

public sealed class GoogleWorkspaceService(IJSRuntime jsRuntime, FirebaseClientService? firebaseClient = null) : IGoogleWorkspaceService, IAsyncDisposable
{
  private readonly JsModuleLoader _module = new(
      jsRuntime,
      "./js/google-services.js",
      firebaseClient is null ? null : firebaseClient.EnsureConfiguredAsync);

  public Task ConnectAsync(string uid, string service, CancellationToken cancellationToken = default) =>
      InvokeVoidAsync("connect", cancellationToken, uid, service);

  public Task<bool> IsConnectedAsync(string uid, string service, CancellationToken cancellationToken = default) =>
      InvokeAsync<bool>("isConnected", cancellationToken, uid, service);

  public Task<GoogleCalendar[]> ListCalendarsAsync(string uid, CancellationToken cancellationToken = default) =>
      InvokeAsync<GoogleCalendar[]>("listCalendars", cancellationToken, uid);

  public Task<GoogleCalendarEvent[]> ListEventsAsync(
      string uid, string calendarId, string startIso, string endIso, CancellationToken cancellationToken = default) =>
      InvokeAsync<GoogleCalendarEvent[]>("listEvents", cancellationToken, uid, calendarId, startIso, endIso);

  public Task<GoogleCalendarEvent> SaveEventAsync(
      string uid, string calendarId, string? eventId, GoogleEventEdit body, string? etag = null, CancellationToken cancellationToken = default) =>
      InvokeAsync<GoogleCalendarEvent>("saveEvent", cancellationToken, uid, calendarId, eventId, body, etag);

  public Task DeleteEventAsync(string uid, string calendarId, string eventId, string? etag = null, CancellationToken cancellationToken = default) =>
      InvokeVoidAsync("deleteEvent", cancellationToken, uid, calendarId, eventId, etag);

  public Task<GoogleTaskList[]> ListTaskListsAsync(string uid, CancellationToken cancellationToken = default) =>
      InvokeAsync<GoogleTaskList[]>("listTaskLists", cancellationToken, uid);

  public Task<GoogleTask[]> ListTasksAsync(string uid, string listId, CancellationToken cancellationToken = default) =>
      InvokeAsync<GoogleTask[]>("listTasks", cancellationToken, uid, listId);

  public Task<GoogleTask> SaveTaskAsync(
      string uid, string listId, string? taskId, GoogleTaskEdit body, string? etag = null, CancellationToken cancellationToken = default) =>
      InvokeAsync<GoogleTask>("saveTask", cancellationToken, uid, listId, taskId, body, etag);

  public Task DeleteTaskAsync(string uid, string listId, string taskId, string? etag = null, CancellationToken cancellationToken = default) =>
      InvokeVoidAsync("deleteTask", cancellationToken, uid, listId, taskId, etag);

  public Task<GoogleTaskExtension[]> ListTaskExtensionsAsync(string uid, CancellationToken cancellationToken = default) =>
      InvokeAsync<GoogleTaskExtension[]>("listTaskExtensions", cancellationToken, uid);

  public Task SaveTaskExtensionAsync(string uid, GoogleTaskExtension extension, CancellationToken cancellationToken = default) =>
      InvokeVoidAsync("saveTaskExtension", cancellationToken, uid, extension);

  public Task DeleteTaskExtensionsAsync(string uid, GoogleTaskReference[] deleted, CancellationToken cancellationToken = default) =>
      InvokeVoidAsync("deleteTaskExtensions", cancellationToken, uid, deleted);

  private int _disposed;

  private async Task<IJSObjectReference> GetModuleCheckedAsync(CancellationToken cancellationToken)
  {
    ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    var module = await _module.GetAsync(cancellationToken);
    ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    return module;
  }

  private async Task<T> InvokeAsync<
      [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors |
          DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties)] T>(
      string identifier, CancellationToken cancellationToken, params object?[] args)
  {
    var module = await GetModuleCheckedAsync(cancellationToken);
    return await module.InvokeAsync<T>(identifier, cancellationToken, args);
  }

  private async Task InvokeVoidAsync(string identifier, CancellationToken cancellationToken, params object?[] args)
  {
    var module = await GetModuleCheckedAsync(cancellationToken);
    await module.InvokeVoidAsync(identifier, cancellationToken, args);
  }

  public ValueTask DisposeAsync()
  {
    if (Interlocked.Exchange(ref _disposed, 1) != 0)
    {
      return ValueTask.CompletedTask;
    }

    return _module.DisposeAsync();
  }
}
