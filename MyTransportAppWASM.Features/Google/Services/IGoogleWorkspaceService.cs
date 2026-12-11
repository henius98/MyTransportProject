
namespace MyTransportAppWASM.Features.Google.Services;

public interface IGoogleWorkspaceService
{
  Task ConnectAsync(string uid, string service, CancellationToken cancellationToken = default);
  Task<bool> IsConnectedAsync(string uid, string service, CancellationToken cancellationToken = default);
  Task<GoogleCalendar[]> ListCalendarsAsync(string uid, CancellationToken cancellationToken = default);
  Task<GoogleCalendarEvent[]> ListEventsAsync(string uid, string calendarId, string startIso, string endIso, CancellationToken cancellationToken = default);
  Task<GoogleCalendarEvent> SaveEventAsync(string uid, string calendarId, string? eventId, GoogleEventEdit body, string? etag = null, CancellationToken cancellationToken = default);
  Task DeleteEventAsync(string uid, string calendarId, string eventId, string? etag = null, CancellationToken cancellationToken = default);
  Task<GoogleTaskList[]> ListTaskListsAsync(string uid, CancellationToken cancellationToken = default);
  Task<GoogleTask[]> ListTasksAsync(string uid, string listId, CancellationToken cancellationToken = default);
  Task<GoogleTask> SaveTaskAsync(string uid, string listId, string? taskId, GoogleTaskEdit body, string? etag = null, CancellationToken cancellationToken = default);
  Task DeleteTaskAsync(string uid, string listId, string taskId, string? etag = null, CancellationToken cancellationToken = default);
  Task<GoogleTaskExtension[]> ListTaskExtensionsAsync(string uid, CancellationToken cancellationToken = default);
  Task SaveTaskExtensionAsync(string uid, GoogleTaskExtension extension, CancellationToken cancellationToken = default);
  Task DeleteTaskExtensionsAsync(string uid, GoogleTaskReference[] deleted, CancellationToken cancellationToken = default);
}

