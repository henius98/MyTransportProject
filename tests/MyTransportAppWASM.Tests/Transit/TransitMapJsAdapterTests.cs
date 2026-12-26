using Microsoft.JSInterop;
using Moq;
using MyTransportAppWASM.Features.Transit.Services;

namespace MyTransportAppWASM.Tests;

public class TransitMapJsAdapterTests
{
  [Fact]
  public async Task DisposeDuringLoadAsyncDisposesImportedModuleAndLeavesAdapterUnloaded()
  {
    var importTcs = new TaskCompletionSource<IJSObjectReference>(TaskCreationOptions.RunContinuationsAsynchronously);
    var jsRuntime = new Mock<IJSRuntime>();
    jsRuntime
      .Setup(r => r.InvokeAsync<IJSObjectReference>("import", It.IsAny<CancellationToken>(), It.IsAny<object?[]?>()))
      .Returns(() => new ValueTask<IJSObjectReference>(importTcs.Task));

    var module = new Mock<IJSObjectReference>();
    module.Setup(m => m.DisposeAsync()).Returns(ValueTask.CompletedTask);

    var adapter = new TransitMapJsAdapter();
    var loadTask = adapter.LoadAsync(jsRuntime.Object);

    await adapter.DisposeAsync();
    importTcs.SetResult(module.Object);
    await loadTask;

    Assert.False(adapter.IsLoaded);
    module.Verify(m => m.DisposeAsync(), Times.Once);
  }

  [Fact]
  public async Task LoadAsyncAfterDisposeSkipsImport()
  {
    var jsRuntime = new Mock<IJSRuntime>();
    var adapter = new TransitMapJsAdapter();
    await adapter.DisposeAsync();

    await adapter.LoadAsync(jsRuntime.Object);

    Assert.False(adapter.IsLoaded);
    jsRuntime.Verify(
      r => r.InvokeAsync<IJSObjectReference>(It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<object?[]?>()),
      Times.Never);
  }

  [Fact]
  public async Task ShowStaticRouteAndSetStaticBusynessViewForwardPayloadsToModule()
  {
    var module = new Mock<IJSObjectReference>();
    var adapter = new TransitMapJsAdapter();
    adapter.Attach(module.Object);

    var labels = new JsBusynessLabels(
      "Busyness", "Low", "Moderate", "High", "Very high",
      "Line score", "Daily entries (30d)", "Daily exits (30d)",
      "Daily transfers (30d)", "Daily transfers (90d)", "Daily total (90d)", "Onboard load",
      "Utilization", "Avg train load (30d)", "Avg train load (90d)",
      "Daily onboard (30d)", "Daily onboard (90d)",
      "90-day average & samples", "Sample days", "Historical avg",
      "All days", "Weekday", "Weekend", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun");
    var payload = new JsStaticBusynessPayload(true, 0, "mon", "2026-12-01", [], [], labels);
    var viewOptions = new JsStaticBusynessViewOptions(false, null, labels);

    await adapter.ShowStaticRouteAsync("""{"type":"FeatureCollection","features":[]}""", payload);
    await adapter.SetStaticBusynessViewAsync(viewOptions);

    module.Verify(
      m => m.InvokeAsync<Microsoft.JSInterop.Infrastructure.IJSVoidResult>(
        "showStaticRoute",
        It.Is<object?[]>(args => args.Length == 2 && ReferenceEquals(args[1], payload))),
      Times.Once);
    module.Verify(
      m => m.InvokeAsync<Microsoft.JSInterop.Infrastructure.IJSVoidResult>(
        "setStaticBusynessView",
        It.Is<object?[]>(args => args.Length == 1 && ReferenceEquals(args[0], viewOptions))),
      Times.Once);
  }
}
