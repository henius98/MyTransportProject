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
}
