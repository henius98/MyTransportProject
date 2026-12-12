# Architecture Reference: MyTransportAppWASM

Standalone Client-Side Blazor WebAssembly (.NET 10.0) dashboard for Malaysian public transit tracking, weather-aware trip planning, BaziFlow daily fortune, and Google Workspace (Calendar/Tasks) integration.

## Assembly Layout & Route Lazy Loading

- `MyTransportAppWASM`: Startup shell (`Program.cs`, `App.razor`, `Core/Layout/`, `Core/Pages/`, `Features/Home/`, and `wwwroot/`).
- `MyTransportAppWASM.Core`: Startup core library (`Auth/`, `Models/`, `Services/`, `Utils/`, plus embedded `en-US.json` default translations loaded synchronously via `LanguageService.LoadDefaultLanguage()`).
- `MyTransportAppWASM.Features`: Route-lazy-loaded Razor Class Library (`Transit/`, `Weather/`, `Fortune/`, `Google/`, `FeatureComponentBase`, `FeatureServices`). Loaded via `App.razor` on `/map`, `/weather`, `/fortune`, and `/google/*` with offline/failure retry UI.
- `MyTransportAppWASM.Gtfs`: Trimmable (`IsTrimmable=true`) selective GTFS-Realtime wire parser, route-lazy-loaded via `App.razor` when `/map` opens. `Google.Protobuf` is retained only in tests and host benchmarks for parity validation.

## Startup, DI & Trimming

- `Program.cs` registers core services, root `CascadingValueSource<T>` (`ThemeService`, `LanguageService`, `AuthSessionState`), and `IAppHttpClientFactory` without pulling `Microsoft.Extensions.Http`, `Microsoft.Extensions.Caching.Memory`, `System.Net.Http.Json`, or `Microsoft.AspNetCore.Components.Authorization` into the startup bundle.
- Lazy-loaded feature services are provisioned on demand by `MyTransportAppWASM.Features/FeatureServices.cs` and owned by `FeatureServiceHost`.
- Source-generated JSON (`AppJsonSerializerContext`, `FeaturesJsonSerializerContext`) pairs with `HttpJsonExtensions` for trim-safe HTTP JSON serialization.
- `wwwroot/js/pwa-lifecycle.js` starts Blazor via `Blazor.start({ loadBootResource })` using `wwwroot/js/wasm-gzip.js` to fetch `.wasm.gz`, decompress via `DecompressionStream('gzip')`, validate `\0asm`, and verify `sha256-` integrity before a service worker takes control.
- `#app-splash` in `wwwroot/index.html` retains the standalone dark Glassmorphism loading overlay with `--blazor-load-percentage`.

## External Integrations

- **Transit**: GTFS-Realtime feeds from `api.data.gov.my` (Rapid Bus, KTMB, BAS.MY) + static routes/GeoJSON/frequencies from Cloudflare Worker endpoints + Google Maps JS API / Routes API (`googleMap.js`).
- **Weather**: Aggregates Open-Meteo (primary), MetMalaysia, and Singapore NEA in `WeatherPlannerService`, falling back to `"Unavailable"` provider results when CORS or upstream endpoints fail.
- **Auth & Cloud**: Optional Google sign-in via Firebase Authentication (`IAuthSessionService`). All routes remain public; Firestore stores per-account preferences and task extensions under owner-only rules; Cloud Functions (`functions/`) manage Google Workspace OAuth tokens and FCM push delivery.
