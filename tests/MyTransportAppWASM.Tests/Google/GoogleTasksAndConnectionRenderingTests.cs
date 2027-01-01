using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using MyTransportAppWASM.Features.Google.Components;
using MyTransportAppWASM.Features.Google.Models;
using MyTransportAppWASM.Features.Google.Services;
using MyTransportAppWASM.Features.Google.Tasks;

namespace MyTransportAppWASM.Tests.Google;

public sealed class GoogleTasksAndConnectionRenderingTests : BunitContext
{
  [Fact]
  public void GoogleConnection_DisplaysConnectButtonAndSurfacesCleanError()
  {
    var workspace = new StubGoogleWorkspaceService
    {
      Connected = false,
      ConnectException = new JSException("functions/internal\nstack trace")
    };
    Services.AddSingleton<IGoogleWorkspaceService>(workspace);

    var cut = Render<GoogleConnection>(parameters => parameters
      .Add(p => p.UserId, "user-1")
      .Add(p => p.Service, "tasks")
      .AddChildContent("<p class=\"child-ok\">Connected</p>"));

    cut.Find("button").Click();

    var alert = cut.Find("[role='alert']");
    Assert.Contains("Unable to reach Google connection service.", alert.TextContent);
    Assert.DoesNotContain("child-ok", cut.Markup);
  }

  [Fact]
  public void GoogleTasksContent_DisablesStartTaskWhenEditorHasUnsavedChanges()
  {
    var workspace = new StubGoogleWorkspaceService
    {
      TaskLists = [new GoogleTaskList { Id = "list-1", Title = "Personal" }],
      TasksByList = new Dictionary<string, GoogleTask[]>
      {
        ["list-1"] = [new GoogleTask { Id = "task-1", Title = "Buy milk", Status = "needsAction", Etag = "e1" }]
      }
    };
    Services.AddSingleton<IGoogleWorkspaceService>(workspace);
    Services.AddSingleton(new GoogleTasksWorkflowService(workspace));

    var cut = Render<GoogleTasksContent>(parameters => parameters.Add(p => p.UserId, "user-1"));

    cut.Find(".tasks-item-content").Click();

    var startButton = cut.FindAll("button").Single(b => b.TextContent.Trim() == "Start Task");
    Assert.False(startButton.HasAttribute("disabled"));

    cut.Find("#google-task-title").Change("Buy oat milk");

    startButton = cut.FindAll("button").Single(b => b.TextContent.Trim() == "Start Task");
    Assert.True(startButton.HasAttribute("disabled"));
  }

  [Fact]
  public void GoogleTasksContent_KeepsSavedTaskAndShowsAlertWhenExtensionSyncFails()
  {
    var workspace = new StubGoogleWorkspaceService
    {
      TaskLists = [new GoogleTaskList { Id = "list-1", Title = "Personal" }],
      TasksByList = new Dictionary<string, GoogleTask[]>
      {
        ["list-1"] = []
      },
      SaveExtensionException = new JSException("Firestore offline")
    };
    Services.AddSingleton<IGoogleWorkspaceService>(workspace);
    Services.AddSingleton(new GoogleTasksWorkflowService(workspace));

    var cut = Render<GoogleTasksContent>(parameters => parameters.Add(p => p.UserId, "user-1"));

    cut.Find(".tasks-add").Click();
    cut.Find("#google-task-title").Change("Prepare report");
    cut.Find("#google-task-duration").Change("30");
    cut.Find("form").Submit();

    var alert = cut.Find("[role='alert']");
    Assert.Contains("Task saved to Google Tasks, but its extension details did not sync.", alert.TextContent);
    Assert.Contains("Prepare report", cut.Markup);
  }

  private sealed class StubGoogleWorkspaceService : IGoogleWorkspaceService
  {
    public bool Connected { get; set; } = true;
    public Exception? ConnectException { get; set; }
    public Exception? SaveExtensionException { get; set; }
    public GoogleTaskList[] TaskLists { get; set; } = [];
    public Dictionary<string, GoogleTask[]> TasksByList { get; set; } = [];
    public GoogleTaskExtension[] Extensions { get; set; } = [];

    public Task<bool> IsConnectedAsync(string uid, string service, CancellationToken cancellationToken = default) =>
      Task.FromResult(Connected);

    public Task ConnectAsync(string uid, string service, CancellationToken cancellationToken = default) =>
      ConnectException is not null ? Task.FromException(ConnectException) : Task.CompletedTask;

    public Task<MyTransportAppWASM.Features.Google.Models.GoogleCalendar[]> ListCalendarsAsync(string uid, CancellationToken cancellationToken = default) =>
      Task.FromResult(Array.Empty<MyTransportAppWASM.Features.Google.Models.GoogleCalendar>());

    public Task<GoogleCalendarEvent[]> ListEventsAsync(string uid, string calendarId, string startIso, string endIso, CancellationToken cancellationToken = default) =>
      Task.FromResult(Array.Empty<GoogleCalendarEvent>());

    public Task<GoogleCalendarEvent> SaveEventAsync(string uid, string calendarId, string? eventId, GoogleEventEdit body, string? etag = null, CancellationToken cancellationToken = default) =>
      throw new NotImplementedException();

    public Task DeleteEventAsync(string uid, string calendarId, string eventId, string? etag = null, CancellationToken cancellationToken = default) =>
      Task.CompletedTask;

    public Task<GoogleTaskList[]> ListTaskListsAsync(string uid, CancellationToken cancellationToken = default) =>
      Task.FromResult(TaskLists);

    public Task<GoogleTask[]> ListTasksAsync(string uid, string listId, CancellationToken cancellationToken = default) =>
      Task.FromResult(TasksByList.GetValueOrDefault(listId) ?? []);

    public Task<GoogleTask> SaveTaskAsync(string uid, string listId, string? taskId, GoogleTaskEdit body, string? etag = null, CancellationToken cancellationToken = default) =>
      Task.FromResult(new GoogleTask
      {
        Id = taskId ?? "saved-task-1",
        Title = body.Title,
        Notes = body.Notes,
        Due = body.Due,
        Status = body.Status,
        Completed = body.Completed,
        Etag = "etag-saved"
      });

    public Task DeleteTaskAsync(string uid, string listId, string taskId, string? etag = null, CancellationToken cancellationToken = default) =>
      Task.CompletedTask;

    public Task<GoogleTaskExtension[]> ListTaskExtensionsAsync(string uid, CancellationToken cancellationToken = default) =>
      Task.FromResult(Extensions);

    public Task SaveTaskExtensionAsync(string uid, GoogleTaskExtension extension, CancellationToken cancellationToken = default) =>
      SaveExtensionException is not null ? Task.FromException(SaveExtensionException) : Task.CompletedTask;

    public Task DeleteTaskExtensionsAsync(string uid, GoogleTaskReference[] deleted, CancellationToken cancellationToken = default) =>
      Task.CompletedTask;
  }
}
