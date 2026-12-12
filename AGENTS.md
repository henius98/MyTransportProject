# Agent Context: MyTransportAppWASM

Client-Side Blazor WebAssembly (.NET 10.0) dashboard for Malaysian public transit, weather planning, BaziFlow fortune, and Google Workspace.

## Navigation Pointers

- **Architecture & lazy-loading boundaries**: Read `docs/architecture.md` when changing assembly references, lazy loading, DI wiring, or external API integrations.
- **Coding standards (reviews)**: Read `CODING_STANDARDS.md` during code reviews.
- **Client JS & Service Worker scopes**: Read `MyTransportAppWASM/wwwroot/js/README.md` before editing JS interop, CSP, Service Workers, or push notifications.
- **Domain terminology**: Read `GLOSSARY.md` and `docs/agents/domain.md` when naming domain models or writing ADRs.
- **Issue tracker & triage**: Read `docs/agents/issue-tracker.md` (GitHub Issues via `gh`) and `docs/agents/triage-labels.md`.

## Unwritten Invariants

- **Lightweight startup**: Keep `Microsoft.Extensions.Http`, `Microsoft.Extensions.Caching.Memory`, `System.Net.Http.Json`, and `Microsoft.AspNetCore.Components.Authorization` out of `MyTransportAppWASM/Program.cs` and `MyTransportAppWASM.Core`.
- **No AOT in Release**: `RunAOTCompilation=false` is intentional (GitHub Pages serves raw WASM; interpreted payload is ~7.4 MB vs ~29.2 MB AOT).
- **Unified root Service Worker**: Offline caching and FCM background push share the unified root Service Worker; never register a second worker on the app root.
- **UI & CSS**: Keep minimal, shared CSS without heavy animations; keep `#app-splash` standalone in `wwwroot/index.html`.

## Verification Commands

- `.NET` unit & bUnit tests: `dotnet test MyTransportApp.slnx -c Release`
- Node tests (Firebase config/push, service worker, Google services): `npm run test:node`
- Cloud Functions lint & tests: `pnpm --dir functions run lint && pnpm --dir functions test`
- Firestore security rule tests (requires Java 21+): `npm --prefix tests/firebase test`
- Browser smoke test: `./scripts/smoke-test.sh`
- Local workflow test (`wrkflw`): `./scripts/test-workflow-local.sh validate`
