# Client JavaScript Architecture & Third-Party Service Registry

This directory contains browser-side JavaScript modules and interop bridges. Files are organized by their third-party provider and companion C# service adapter:

## 1. Google Services

| Script | Provider / Subsystem | Companion C# Service / Component | Purpose |
|---|---|---|---|
| `google-services.js` | Google Workspace | `Features/Google/Services/GoogleWorkspaceService.cs` | Google Calendar & Google Tasks REST API client |
| `google-authorization.js` | Google Workspace / Identity | `Features/Google/Services/GoogleWorkspaceService.cs` | Google Identity Services OAuth 2.0 authorization code flow |
| `google-token-store.js` | Google Workspace | `Features/Google/Services/GoogleWorkspaceService.cs` | Client token caching with session/local storage fallback |
| `googleMap.js` | Google Maps Platform | `Features/Transit/Services/TransitMapJsAdapter.cs`, `Features/Transit/Map.razor.cs`, `Features/Transit/Map.Weather.razor.cs`, `Features/Transit/Map.FavoritePlaces.razor.cs`, `Features/Core/Components/FavoritePlaceEditor.razor.cs` | Transit map facade: map lifecycle, Places AutocompleteElement, markers, routes, and static route overlays |
| `google-maps-core.js` | Google Maps Platform | `Core/Services/PlaceResolutionService.cs`, `googleMap.js` | Google Maps JS bootstrap loader and Geocoding (`geocodePlaceName`, `reverseGeocode`) |
| `google-maps-geo.js` | Google Maps Platform | `googleMap.js` | Pure geometry, heading, color/duration formatting, and vehicle snapshot comparison helpers |
| `google-maps-dom.js` | Google Maps Platform | `googleMap.js`, `google-maps-weather.js` | Pure SVG/DOM builders for route endpoint flags, transit callout pills, and user location markers |
| `google-maps-weather.js` | Google Maps Platform & OpenWeatherMap Tiles | `googleMap.js` | Map weather overlays: OpenWeatherMap precipitation tiles, debounced viewport idle reporting, and route endpoint weather badges |
| `google-maps-busyness.js` | Google Maps Platform & Rapid Rail Busyness | `googleMap.js` | Rapid Rail KL busyness helpers: curved segment slicing, bidirectional peak merging, tier styling, and stop/segment InfoWindow DOM builders |

## 2. Firebase Services

| Script | Provider / Subsystem | Companion C# Service / Component | Purpose |
|---|---|---|---|
| `firebase-config.js` | Firebase Core | `Core/Auth/FirebaseClientService.cs`, `wwwroot/index.html` | Firebase App initialization with multi-environment appsettings merge |
| `firebase-auth.js` | Firebase Authentication | `MyTransportAppWASM.Core/Auth/FirebaseClientService.cs`, `MyTransportAppWASM.Core/Auth/FirebaseAuthSessionService.cs` | Google Sign-In with popup and One Tap credential exchange |
| `firebase-firestore.js` | Cloud Firestore | `Core/Auth/FirebaseClientService.cs`, `Core/Auth/UserSettingsService.cs` | User profile & application settings document persistence |
| `firebase-task-extensions.js` | Cloud Firestore | `Features/Google/Services/GoogleTasksWorkflowService.cs` | Task metadata, recurrence, and dependency tracking in Firestore |
| `push-notifications.js` | Firebase Cloud Messaging | `Core/Auth/FirebaseClientService.cs`, `Core/Layout/MainLayout.razor`, `Core/Layout/NavMenu.razor`, `wwwroot/service-worker.js` | Push notification permission, FCM token registration, and foreground notification routing |
| `push-worker-handler.js` | Service Worker Push | `wwwroot/service-worker.js`, `wwwroot/service-worker.published.js` | Unified root Service Worker Web Push and `notificationclick` handler |

## 3. Core Browser Utilities

| Script | Role | Companion C# Service / Component | Purpose |
|---|---|---|---|
| `browser-connectivity.js` | Browser Connectivity Events | `MyTransportAppWASM.Core/Auth/UserSettingsService.cs` | Listens for `window` `online` events to retry pending preference syncs |
| `geolocation.js` | Browser Geolocation API | `Core/Services/LocationService.cs` | GPS coordinate retrieval with fast network fallback and localStorage caching |
| `locationPicker.js` | Station Map Dialog | `Features/Weather/Components/LocationSearchAutocomplete.razor` | Interactive SVG Malaysia weather station map dialog (zoom, pan, tooltips) |
| `pwa-lifecycle.js` | App Boot, PWA & DOM Helpers | `wwwroot/index.html`, `Core/Layout/NavMenu.razor`, `Features/Weather/Components/LocationSearchAutocomplete.razor` | CSP-clean Blazor `.wasm.gz` boot loader, root Service Worker registration, `syncStaticDataResetHour`, native `<dialog>` helper, `navigationHelper.collapseMobileMenu`, and `inputHelper.attachArrowKeyGuard` |
| `static-data-cache.js` | Static Data Cache Policy | `wwwroot/service-worker.js`, `wwwroot/service-worker.published.js`, `wwwroot/index.html`, `Program.cs` | Shared cache-first `static-data-cache-v1` policy with daily MYT reset expiry, stale pruning, and `StaticDataResetHour` persistence |
| `theme-init.js` | Theme Boot | `wwwroot/index.html` | Synchronous pre-render saved theme applier (replaces inline `<script>`) |
| `theme-manager.js` | Theme Management | `MyTransportAppWASM.Core/Services/ThemeService.cs` | Pre-Blazor theme flash prevention and body class synchronization |
| `wasm-gzip.js` | Compressed WASM Loader | `wwwroot/index.html`, `wwwroot/service-worker.published.js` | Gzip decompression (`DecompressionStream`), WebAssembly header validation, and SHA-256 integrity verification for `.wasm.gz` assets |
