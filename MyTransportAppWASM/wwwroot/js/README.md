# Client JavaScript Architecture & Third-Party Service Registry

This directory contains browser-side JavaScript modules and interop bridges. Files are organized by their third-party provider and companion C# service adapter:

## 1. Google Services

| Script | Provider / Subsystem | Companion C# Service / Component | Purpose |
|---|---|---|---|
| `google-services.js` | Google Workspace | `Features/Google/Services/GoogleWorkspaceService.cs` | Google Calendar & Google Tasks REST API client |
| `google-authorization.js` | Google Workspace / Identity | `Features/Google/Services/GoogleWorkspaceService.cs` | Google Identity Services OAuth 2.0 authorization code flow |
| `google-token-store.js` | Google Workspace | `Features/Google/Services/GoogleWorkspaceService.cs` | Client token caching with session/local storage fallback |
| `googleMap.js` | Google Maps Platform | `Core/Services/PlaceResolutionService.cs`, `Features/Transit/Services/TransitMapSession.cs`, `Features/Transit/Services/LiveRouting.cs`, `Features/Transit/Map.razor.cs` | Maps JS API, Places AutocompleteElement, Geocoding, markers, routes, polyline decoding |

## 2. Firebase Services

| Script | Provider / Subsystem | Companion C# Service / Component | Purpose |
|---|---|---|---|
| `firebase-config.js` | Firebase Core | `Core/Auth/FirebaseClientService.cs`, `wwwroot/index.html` | Firebase App initialization with multi-environment appsettings merge |
| `firebase-auth.js` | Firebase Authentication | `MyTransportAppWASM.Core/Auth/FirebaseClientService.cs`, `MyTransportAppWASM.Core/Auth/FirebaseAuthSessionService.cs` | Google Sign-In with popup and One Tap credential exchange |
| `firebase-firestore.js` | Cloud Firestore | `Core/Auth/FirebaseClientService.cs`, `Core/Auth/UserSettingsService.cs` | User profile & application settings document persistence |
| `firebase-task-extensions.js` | Cloud Firestore | `Features/Google/Services/GoogleTasksWorkflowService.cs` | Task metadata, recurrence, and dependency tracking in Firestore |
| `push-notifications.js` | Firebase Cloud Messaging | `Core/Auth/FirebaseClientService.cs`, `Core/Layout/MainLayout.razor`, `Core/Layout/NavMenu.razor`, `wwwroot/firebase-messaging-sw.js` | Push notification permission, FCM token registration, and notification routing |

## 3. Core Browser Utilities

| Script | Role | Companion C# Service / Component | Purpose |
|---|---|---|---|
| `browser-connectivity.js` | Browser Connectivity Events | `MyTransportAppWASM.Core/Auth/UserSettingsService.cs` | Listens for `window` `online` events to retry pending preference syncs |
| `geolocation.js` | Browser Geolocation API | `Core/Services/LocationService.cs` | GPS coordinate retrieval with fast network fallback and localStorage caching |
| `locationPicker.js` | Station Map Dialog | `Features/Weather/Components/MalaysiaMapPickerDialog.razor` | Interactive SVG Malaysia weather station map dialog (zoom, pan, tooltips) |
| `static-data-cache.js` | Static Data Cache Policy | `wwwroot/service-worker.js`, `wwwroot/service-worker.published.js`, `wwwroot/js/app-boot.js`, `Program.cs` | Shared cache-first `static-data-cache-v1` policy with daily MYT reset expiry, stale pruning, and `StaticDataResetHour` persistence |
| `theme-manager.js` | Theme Management | `MyTransportAppWASM.Core/Services/ThemeService.cs` | Pre-Blazor theme flash prevention and body class synchronization |
| `wasm-gzip.js` | Compressed WASM Loader | `wwwroot/js/app-boot.js`, `wwwroot/service-worker.published.js` | Gzip decompression (`DecompressionStream`), WebAssembly header validation, and SHA-256 integrity verification for `.wasm.gz` assets |
| `app-boot.js` | Startup & Dialog Helpers | `wwwroot/index.html` | Blazor boot loader, offline Service Worker registration, `syncStaticDataResetHour`, and dialog/menu helpers (externalized for strict CSP) |

## 4. Service Worker Scope Registry

| Worker | Scope | Registered By | Responsibility |
|---|---|---|---|
| `wwwroot/service-worker.js` / `service-worker.published.js` | App root (`/` or `/MyTransportProject/`) | `wwwroot/js/app-boot.js` | Offline WASM asset cache and `static-data-cache-v1` |
| `wwwroot/firebase-messaging-sw.js` | Dedicated push sub-scope (`firebase-cloud-messaging-push-scope/`) | `wwwroot/js/push-notifications.js` | FCM background push display and notification click routing |
