# Coding Standards (Review Reference)

Read during code review. Mechanical rules (whitespace, `CA2016`, `CA2213`, `IsTrimmable`, ESLint) live in `.editorconfig`, `Directory.Build.props`, and CI; this file covers judgement calls only.

## Blazor Components & Lifecycle

- Keep `.razor` / `.razor.cs` files focused on one responsibility; split dialogs, pickers, and JS callback partials before a component crosses ~300 lines.
- Avoid per-render LINQ allocations, `.OrderBy()`, or `.GroupBy()` inside `@foreach` loops or 1-second timer views; pre-index or cache derived collections when underlying data changes.
- Any component or service owning a `JsModuleLoader`, `IJSObjectReference`, or `DotNetObjectReference<T>` implements `IAsyncDisposable` and guards post-`await` work with a `_disposed` flag.
- Guard async form submissions and button actions against concurrent double-submit, even when the submit button is disabled (Enter key can still submit).
- Use `InvokeAsync(StateHasChanged)` inside `[JSInvokable]` callbacks and background timers.

## Security & Reliability

- Keep `wwwroot/index.html` free of inline `<script>` blocks and inline event handlers so strict `script-src` CSP holds.
- Never store OAuth access tokens in `localStorage`; prefer memory or `sessionStorage`.
- Fail closed on origin/host checks in HTTP handlers and Cloud Functions; validate `Scheme`, `Host`, and `Port`.
- Use `ILogger<T>` instead of `Console.WriteLine` / `Console.Error.WriteLine` and never swallow exceptions silently without logging.

## Testing

- Prefer **bUnit** interactive tests over `HtmlRenderer` + reflection against private fields or methods.
- Verify runtime/BCL semantics before reporting or fixing edge cases (for example, `CancellationTokenSource.IsCancellationRequested` does not throw after `Dispose()`, whereas `.Token` does).
