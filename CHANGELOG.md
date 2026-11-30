# Changelog

All notable changes to **AutoWire** are documented here.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

---

## [1.27.1] — 2026-11-30

1.27.0 was tagged but never reached NuGet (the release job's NuGet API key had expired), so 1.27.1 is the first published 1.27 release and includes everything listed under 1.27.0.

### Fixed
- **`.editorconfig` severity is now honoured for every AWxxx diagnostic.** Diagnostics were reported against an external file location instead of the source syntax tree, so `dotnet_diagnostic.AW013.severity = none` (or any other severity) under `[*.cs]` was ignored and only `<NoWarn>` or `.globalconfig` worked. All diagnostics are now reported in source, which also lets their code fixes apply.
- **Projects that reference other AutoWire projects compile cleanly** (e.g. app → library, or tests → app):
  - The generated `AddAutoWireServices()`, `MapAutoWireEndpoints()`, `OverrideService()` test helpers and `AutoWireDependencyGraph` are now `internal`, removing CS0121 ambiguous-call errors and CS0436 type conflicts. A custom `[assembly: AutoWireOptions(MethodName = "...")]` name stays `public`, so a library can still expose its registrations.
  - `IAutoWireInterceptor` / `IAutoWireInvocation` stay public but are only generated when no referenced assembly already provides them, so every AutoWire project in a chain shares one definition instead of getting CS0436.
  - Generated multi-type attribute constructors no longer need `using System.Linq`, fixing CS1061 in projects with implicit usings disabled.
- **`[Interceptor]` proxies now compile and wrap the real service.** The generated proxy was nested inside the extension class (CS9054 for `file` types), implemented an invocation type that did not match `IAutoWireInvocation` (`ReturnValue`/`Proceed` were missing), never received the inner service, so `Proceed()` could not call it, and failed to compile for interfaces with properties, events, generic, ref/out or inherited members. The proxy now replaces the latest registration of the target interface (AutoWire attribute or manual registration, keeping its lifetime) and wraps it: `invocation.Proceed()` calls the inner service with the (possibly modified) `Arguments` and stores the result in `ReturnValue`. Sync, `void`, `Task`/`ValueTask`, `Task<T>`/`ValueTask<T>` and generic methods are intercepted; properties, indexers, events and ref-style members are forwarded; several interceptors on one interface chain; and interface changes now regenerate the proxy incrementally.

### Changed
- *Behaviour change:* code outside a project can no longer call that project's default-named `AddAutoWireServices()`. Use `[ScanAssembly]`, give the project a custom `MethodName` (generated as `public`), or use `InternalsVisibleTo`.

### CI
- The NuGet publish job now fails with an actionable error when `NUGET_API_KEY` is missing or rejected (previously a missing key passed with only a warning) and pushes each package separately with `--skip-duplicate`, so it can be safely re-run.
- Publishing uses **NuGet Trusted Publishing** (OIDC via `NuGet/login`, `id-token: write`), so no long-lived key can expire; it falls back to the `NUGET_API_KEY` secret when no trusted publishing policy is configured.

## [1.27.0] — 2026-11-23

### Added
- **`AutoWire.Templates`** template pack: `dotnet new install AutoWire.Templates` then `dotnet new autowire-webapi`.
- Blazor Server and .NET MAUI samples, and a [migration guide](MIGRATION.md) for manual DI, Scrutor and Autofac.

### Fixed
- Auto-registration no longer emits non-public interfaces inherited from base types in other assemblies (for example MAUI `ContentPage` internals), which broke compilation. Applies to attributed and convention-scanned registrations, closed and open generic.
- **Generator could silently fail to load on older toolchains.** `Microsoft.CodeAnalysis.CSharp` (and `.Workspaces` for the code fixes) were floating on `4.*`, so each build compiled against the newest Roslyn and users on an older SDK/Visual Studio got CS8032 and no `AddAutoWireServices()`. Now pinned to **4.8.0**: AutoWire supports the **.NET 8 SDK / Visual Studio 2022 17.8 or later**.
- **Native AOT:** the generated `OverrideService<TService, TImplementation>()` test helper now annotates `TImplementation` with `[DynamicallyAccessedMembers(PublicConstructors)]`, removing an IL2087 trim warning in consuming projects.

### Changed
- Generated attributes (`[Scoped]`, `[Singleton]`, `[Transient]`, `[Try*]`, `[Decorate*]`, `[HostedService]`, `[Options]`, `[HttpClient]`, `[Validate]`, `[Interceptor]`, `[Endpoint]`, `[Factory]`, `[AutoWireScan]`, `[ScanAssembly]`, `[AutoWireExclude]`, `[AutoWireOptions]`) and `DuplicateStrategy` are now **`internal`**. Each project still gets its own copy, but they no longer clash (CS0436) when one AutoWire project references another. `[ScanAssembly]` is unaffected. `IAutoWireInterceptor` / `IAutoWireInvocation` stay public because user code exposes them. *Behaviour change:* code that referenced another assembly's AutoWire attribute types directly (e.g. `typeof(OtherAssembly's ScopedAttribute)`) must reference AutoWire itself.
- Package is ~600 KB smaller: new 128×128 icon (4 KB, was 591 KB). Icon source in `assets/icon.svg`.
- NuGet title, description and tags rewritten around what AutoWire uniquely offers (Native AOT, build-time DI validation, migration).
- Samples reference the generator project directly instead of a stale package version.

### CI
- Tests run on net8.0, net9.0 and net10.0.
- New `tests/AutoWire.PackageSmoke` consumes the packed `.nupkg`: built and run on the **.NET 8 SDK only** (proves the generator loads on the minimum supported toolchain) and published with **Native AOT** with warnings as errors (proves the AOT claim).
- NuGet publish only runs when both smoke jobs pass; package-size guard catches accidental large files.
- Template pack is packed and published alongside the generator.
- GitHub Actions bumped to Node 24 versions (checkout v7, setup-dotnet v6, upload-artifact v7, download-artifact v8, test-reporter v3).

## [1.26.0] — 2026-10-16

### Added
- **Open-generic decorators**: `[DecorateScoped(typeof(IRepo<>))] class Logging<T> : IRepo<T>` is closed at build time over every closed registration of `IRepo<...>`. New **AW027** warns when an open decorator matches nothing.
- **Convention scanning of open-generic classes** (`[AutoWireScan]`) — registered as open generics; AW005 now also covers generic types.
- `Swevo.AutoWire.Migrator` **dotnet tool** (`autowire-migrate`): Scrutor, **Autofac** and plain **Microsoft DI** migration to AutoWire attributes, confidence-rated reports, CI gates, plus `autowire-migrate diff` for registration manifests.

### Changed
- **Module + Profile**: `Add{Module}Module()` now accepts `string? profile = null` and gates profile-restricted registrations. **AW025 removed**.
- AW021 now fires only when an open-generic decorator cannot be mapped onto its target.
- AW013 no longer flags constructor parameters that are open-generic type parameters.

## [1.25.0] — 2026-10-06

### Added
- **Runtime configuration conditions** for `Condition`:
  - `config:Section:Key=Value` compares against `IConfiguration["Section:Key"]` (case-insensitive).
  - `config:Section:Key` is shorthand for `=true`.
  - Applied consistently in generated main, profile, and module registration methods.
- **AW022 diagnostic (Warning)** — invalid `config:` runtime condition format.
- **AW023 diagnostic (Warning)** — runtime `config:` condition used when `IConfiguration` support is unavailable.
- **AW024 diagnostic (Warning)** — `Profile` is empty/whitespace and therefore only activates on `profile: ""`.
- **AW025 diagnostic (Warning)** — registration combines `Module` and `Profile`; module methods currently ignore profile gating.
- **AW026 diagnostic (Info)** — detects Scrutor `services.Scan(...)` usage and suggests migration to AutoWire attributes / `[AutoWireScan]`.
- **AW026 code fix** — scaffolds migration by replacing Scrutor `Scan()` calls with `AddAutoWireServices()` plus inline parity-check guidance.
- **Migration tooling scripts**:
  - `tools/migrate-scrutor.ps1` — one-command migration for common and multi-chain Scan patterns (including `AsImplementedInterfaces`/`AsSelf`/`As<T>`) with before/after + unsupported report sections.
  - `tools/compare-autowire-manifests.ps1` — CI-friendly deterministic manifest diff report.
  - `tools/run-scrutor-comparison.ps1` — repeatable benchmark run + summary export.
- **Semantic migration CLI**:
  - `tools/AutoWire.Migrator` (Roslyn-based) for complex scan-chain analysis, confidence classification (`AutoConverted`/`NeedsReview`/`Manual`), JSON+markdown reports, and patch bundle generation.
  - Now includes Scrutor `Decorate(...)` chain analysis, registration-strategy extraction, richer `As*`/lifetime detection, and CI threshold gating (`--fail-on-threshold`, `--max-manual`, `--max-needs-review`).
- **Deterministic manifest enhancements**:
  - Registration summary now includes `RegistrationManifestEntries`, `DecoratorManifestEntries`, and `RegistrationManifestJson` with `kind` metadata and registration/decorator data suitable for CI diffing.
  - Registration manifest rows/JSON now include `condition` metadata.

### Changed
- **Decorator safety diagnostics**:
  - **AW020** warns on duplicate decorator order collisions for the same service/lifetime tuple.
  - **AW021** errors on open-generic decorator targets (unsupported).
- **Duplicate diagnostics quality**:
  - **AW019** keyed-duplicate diagnostics and AW002/AW019 source locations now resolve to concrete source locations instead of `Location.None`.

---

## [1.24.0] — 2026-09-30

### Added
- **Startup diagnostics mode** on `AddAutoWireServices(diagnostics: true, diagnosticsSink: ...)` to emit registration summary counters and dependency-graph text.
- **AW018 diagnostic/code fix** for manual DI registration migration (`AddScoped`/`AddSingleton`/`AddTransient` and related patterns) to AutoWire attributes.

---

## [1.23.0] — 2026-06-26

### Added
- **AW016 diagnostic (Error)** — circular dependency detection. Builds a directed graph of AutoWire-registered services from constructor parameter types and runs cycle detection; reports every class in the cycle with the full chain, e.g. `OrderService -> InvoiceService -> OrderService`.
- **AW017 diagnostic (Info)** — unused registration detection. Flags a registered service type that is never referenced as a constructor parameter or via `GetService<T>()`/`GetRequiredService<T>()`/`GetKeyedService<T>()`/`GetRequiredKeyedService<T>()` anywhere in the compilation. Skips `IncludeSelf`, `Module`, open-generic, and scanned registrations to reduce noise.
- **AW013 allowlist expanded** — `CancellationToken`, `IHostApplicationLifetime`, and FluentValidation's `IValidator<T>` no longer trigger a false-positive "not registered" warning. AW013 also ships a new best-effort code fix: *"Add [Scoped] to '{Type}'"* — inserts `[Scoped]` directly on the referenced type's class declaration when it's declared in the same project.
- **Dependency graph export** — generates `AutoWireDependencyGraph.g.cs` with `AutoWireDependencyGraph.Mermaid`, a compile-time `graph TD` [Mermaid](https://mermaid.js.org/) diagram of every registration and its constructor-dependency edges (reuses the same graph as AW016). Paste it straight into [mermaid.live](https://mermaid.live).
- **`ConfigKey` property** on all six registration attributes (`[Scoped]`/`[Singleton]`/`[Transient]`/`[TryScoped]`/`[TrySingleton]`/`[TryTransient]`) — resolves the lifetime at runtime from `configuration["AutoWire:Lifetime:" + ConfigKey]` ("Scoped"/"Singleton"/"Transient", case-insensitive), falling back to the attribute's declared lifetime when the key is absent or unrecognized:
  ```csharp
  [Scoped(ConfigKey = "OrderService")]
  public class OrderService : IOrderService { }
  ```
  `AddAutoWireServices()` (and generated `Add{Module}Module()` methods) gain an optional `IConfiguration? configuration = null` parameter, added automatically and backward-compatibly only when the project references `Microsoft.Extensions.Configuration.Abstractions`.
- **`[Endpoint(method, route)]` attribute** — maps a class with a `public static Handle`/`HandleAsync` method as a minimal API route. Generates `MapAutoWireEndpoints(this IEndpointRouteBuilder app)` in `AutoWireEndpoints.g.cs`, dispatching to `MapGet`/`MapPost`/`MapPut`/`MapDelete`/`MapPatch` (or `MapMethods` for other verbs). Only emitted when at least one `[Endpoint]` usage exists and the project references ASP.NET Core routing.
- **`OverrideService` test helpers** — `services.OverrideService<TService, TImplementation>(lifetime)` and `services.OverrideService<TService>(instance)` remove existing registrations for `TService` before adding the replacement, so test setup doesn't need to worry about registration order or duplicate-strategy edge cases.
- **Hover/IntelliSense documentation** — `AddAutoWireServices()` and generated `Add{Module}Module()` methods now carry an XML `<remarks>` block listing the registered services (`IFoo -> Foo (Scoped)`, capped at 50 entries with a "... and N more" note), visible on hover in the IDE.

---

## [1.21.0] — 2026-06-25

### Added
- **Code fix for AW007** — "Register as self: [Scoped(typeof(ClassName))]": adds an explicit `typeof(ClassName)` constructor argument to the registration attribute, making the self-registration intent clear and suppressing the AW007 info diagnostic.

---

## [1.20.0] — 2026-06-25

### Added
- **Code fix for AW010** — "Remove duplicate [Interceptor]": removes the duplicate `[Interceptor]` attribute when two attributes on the same class target the same interface.

---



### Added
- **Code fix for AW002** — offers "Add Duplicate = DuplicateStrategy.Replace" (this registration wins)
  or "Add Duplicate = DuplicateStrategy.Skip" (keep existing) directly from the lightbulb.
- **Code fix for AW004** — "Change to [Scoped]" / "Change to [TryScoped]" when a Singleton has a
  captive Scoped dependency. Fixes the captive dependency in one click.
- **Code fix for AW008** — "Change to [Scoped]" / "Change to [TryScoped]" when a Singleton injects
  `IHttpContextAccessor` or a `DbContext`-derived type.
- **Code fix for AW011** — "Remove [Interceptor]" when the target interface has no interceptable
  methods (the proxy class would be empty).

---

## [1.18.0] — 2026-06-25

### Added
- **Multi-interface attributes** — register a service against multiple explicit interfaces in a single attribute:
  ```csharp
  [Scoped(typeof(IOrderReader), typeof(IOrderWriter))]
  public class OrderService : IOrderReader, IOrderWriter { }
  // → services.AddScoped<IOrderReader, OrderService>();
  // → services.AddScoped<IOrderWriter, OrderService>();
  ```
  Works on all six registration attributes (`[Scoped]`, `[Singleton]`, `[Transient]`, and their `Try*` variants).
  AW003 validates all types in the list — any unimplemented interface is still a build error.
- **AW011 diagnostic** — warns when `[Interceptor(typeof(IFoo))]` is applied and `IFoo` has no non-generic, non-ref/out instance methods. The generated proxy class would be empty and the interception has no effect. Catches accidental `typeof(ConcreteClass)` vs `typeof(IInterface)` typos.
- **`UseFactory` property on `[HttpClient]`** — when `UseFactory = true`, registers the named client via `IHttpClientFactory` instead of a typed client:
  ```csharp
  [HttpClient(Name = "GitHub", UseFactory = true)]
  public class GitHubService { ... }
  // → services.AddHttpClient("GitHub");
  // → services.AddScoped(sp => sp.GetRequiredService<IHttpClientFactory>().CreateClient("GitHub"));
  ```
  Useful when multiple typed consumers share the same named client configuration.

---



### Added
- **AW010 diagnostic** — warns when two or more `[Interceptor]` attributes on the same class target the same interface.
  Only the first will be registered; the duplicate is silently dropped, which is almost never intentional.
- **Code fix for AW009** — "Replace Scoped dependency with IServiceScopeFactory".
  When AW009 fires, a Roslyn quick-fix rewrites the constructor to accept `IServiceScopeFactory`, stores it in a private field, and removes the problematic scoped parameter.
- **`Timeout` property** on `[HttpClient]` — sets `HttpClient.Timeout` via `TimeSpan.FromSeconds(n)`.
- **`DefaultHeaders` property** on `[HttpClient]` — accepts `string[]` entries in `"Key:Value"` format; emits `c.DefaultRequestHeaders.Add(...)` calls inside the configure lambda.

---



### Added
- **AW009 diagnostic** — warns when a `[HostedService]`-decorated class injects a Scoped service directly.
  Background services live for the application lifetime (singleton scope); injecting a scoped dependency causes a captive dependency bug.
  Fix: inject `IServiceScopeFactory` and create a scope per execution cycle.
- **`[Validate]` attribute** — register FluentValidation validators with a single attribute.
  Decorate your `AbstractValidator<T>` subclass; AutoWire emits `services.AddScoped<IValidator<T>, MyValidator>()` automatically.
  No direct FluentValidation package reference required in AutoWire itself — registration code is emitted as source.
- **`[Interceptor]` attribute** — compile-time AOP proxy generation.
  Apply `[Interceptor(typeof(IMyService))]` to a class that implements `IAutoWireInterceptor`; AutoWire generates a `file sealed` proxy class implementing every non-generic instance method of the interface, routing each call through `interceptor.Intercept(IAutoWireInvocation)`.
  Supports `void`, `Task`, `Task<T>`, and value-returning methods. Generic methods and `ref`/`out` parameters are skipped.

---

## [1.15.0] — 2026-06-25

### Added
- **`Module` property** on all six registration attributes (`[Scoped]`, `[Singleton]`, `[Transient]` and their `Try*` variants).
  Services tagged with a module (e.g. `[Scoped(Module = "Payments")]`) are **excluded from `AddAutoWireServices()`** and instead get their own generated extension method: `services.AddPaymentsModule()`.
  Use this to split a large composition root into opt-in feature modules.
- **`Resilience` property** on `[HttpClient]`.
  Setting `Resilience = true` chains `.AddStandardResilienceHandler()` after `AddHttpClient<T>()`, adding retry, circuit-breaker and timeout policies.
  Requires `Microsoft.Extensions.Http.Resilience`.
- **AW008 diagnostic** — warns when a `[Singleton]` or `[TrySingleton]` class constructor injects `IHttpContextAccessor` or any `DbContext`-derived type.
  Both are request-scoped or unit-of-work objects and are unsafe to capture inside a singleton.
- **`AutoWireRegistrationSummary.g.cs`** — a compile-time generated `internal static class RegistrationSummary` containing:
  `TotalCount`, `ScopedCount`, `SingletonCount`, `TransientCount`, `HostedServiceCount`, `FactoryCount`, `HttpClientCount`, `ModuleServiceCount`, and a `string[] RegisteredImplementations` array.
  Emit these to your startup logs with one line: `logger.LogInformation("AutoWire registered {N} services", RegistrationSummary.TotalCount);`

---

## [1.14.0] — 2026-06-25

### Added
- **`[HttpClient]` attribute** — generates `services.AddHttpClient<T>()` for typed clients.
  Optional `Name` and `BaseAddress` properties produce a named-client chain with `AddTypedClient<T>()`.
  Requires `Microsoft.Extensions.Http`.
- **AW007 diagnostic** (Info) — fires when a registered class implements no non-system interfaces and has no explicit `ServiceType`.
  Encourages programming to abstractions for testability.
- **Roslyn code fix providers** (new `AutoWire.CodeFixes` project, packed alongside the generator):
  - **AW001** — *Remove attribute*: removes the AutoWire registration attribute from an abstract class.
  - **AW003** — *Remove ServiceType*: removes the explicit `ServiceType` named argument when the class does not implement it.
  - **AW006** — *Change to Scoped*: replaces `[Transient]` / `[TryTransient]` with `[Scoped]` / `[TryScoped]` when the service implements `IDisposable` or `IAsyncDisposable`.

---

## [1.13.0] — 2026-06-25

### Added
- **AW006 diagnostic** — warns when a `[Transient]` or `[TryTransient]` service implements `IDisposable` or `IAsyncDisposable`.
  The DI container does not track transient disposables; they will not be disposed at end-of-scope, causing resource leaks.
- **`[Options]` attribute** — generates `services.AddOptions<T>().BindConfiguration("Section").ValidateDataAnnotations().ValidateOnStart()`.
  Section defaults to the class name with the `Options` suffix stripped.
  Requires `Microsoft.Extensions.Options.ConfigurationExtensions`, `Microsoft.Extensions.Options.DataAnnotations`, and `Microsoft.Extensions.Hosting.Abstractions`.
- **Enum-keyed services** — the `Key` property on all registration attributes now accepts any `enum` value (not just strings).
  The generator emits the fully-qualified enum member expression (e.g. `global::PaymentProvider.Stripe`) ensuring type-safe resolution via `GetKeyedService<T>(PaymentProvider.Stripe)`.
- **Multi-assembly scanning** — `[AutoWireScan]` now has an `AssemblyOf` property.
  Point it at any public type in an external assembly to scan that assembly's namespaces: `[assembly: AutoWireScan("External.Services", AssemblyOf = typeof(External.MarkerType))]`.

---

## [1.12.0] — 2026-06-24

### Added
- **`Condition` property** on all six registration attributes — wraps the generated registration in a `#if SYMBOL … #endif` preprocessor block.
  Example: `[Scoped(Condition = "DEBUG")]` registers the service only in debug builds.
- **`IncludeLazy` property** on all six registration attributes — additionally registers `Lazy<T>` (and `Lazy<IService>`) via `AddTransient` so consumers can take a lazy dependency on the service.

---

## [1.11.0] — 2026-06-24

### Added
- **`[Factory]` attribute** — marks a class as a factory.
  AutoWire emits two registrations: the factory itself (default lifetime: Singleton) and its product type (default lifetime: Scoped), resolved via `sp => sp.GetRequiredService<Factory>().Create()`.
  `Lifetime` and `FactoryLifetime` properties control both sides independently.
- **AW005 diagnostic** — warns when a type is matched by more than one `[AutoWireScan]` configuration (ambiguous scan).
- **BenchmarkDotNet project** — micro-benchmarks added under `benchmarks/` to track generator throughput.

---

## [1.10.0] — 2026-06-24

### Added
- **Convention scanning** via `[assembly: AutoWireScan("MyApp.Services")]` — scans the specified namespace and registers all non-abstract, non-excluded classes that do not already carry an explicit AutoWire attribute.
  - `Lifetime` property: `"Scoped"` (default), `"Singleton"`, or `"Transient"`.
  - `IncludeSubNamespaces` property: `true` by default (scans child namespaces).
  - `[AutoWireExclude]` attribute: opts a specific class out of scanning.
- **`AutoWireOptionsAttribute`** (assembly-level) — sets a custom name for the generated extension method via `MethodName`. Useful in test projects to avoid ambiguous extension method errors when both production and test assemblies reference AutoWire.

### Fixed
- **v1.10.1** — corrected the NuGet package layout so the generator DLL is placed in `analyzers/dotnet/cs/` and is correctly loaded by the SDK.

---

## [1.9.0] — 2026-06-24

### Added
- **`Profile` property** on all six registration attributes — services with a profile are only registered when `AddAutoWireServices(profile: "cloud")` is called with a matching value.
  Services with no profile are always registered.
  Use this to swap implementations between environments (development, staging, cloud) at startup.
- Updated package icon.

---

## [1.8.0] — 2026-06-24

### Added
- **`Order` property** on `[DecorateScoped]`, `[DecorateSingleton]`, and `[DecorateTransient]` — controls the order in which multiple decorators targeting the same service are applied.
  Lower values are innermost (closer to the original implementation); higher values are outermost (the final resolved type).

---

## [1.7.0] — 2026-06-24

### Added
- **AW004 diagnostic** — warns when a `[Singleton]` service's constructor injects a parameter whose type is registered as `[Scoped]`.
  Singleton-captures-Scoped is a classic lifetime mismatch: the scoped service is held for the entire application lifetime, bypassing disposal and potentially causing stale state.

---

## [1.6.0] — 2026-06-24

### Added
- **`IncludeSelf` property** on all six registration attributes — additionally registers the concrete implementation type itself alongside its interface(s).
  Useful when tests or internal code need to inject by concrete type while production code uses the interface.

---

## [1.5.0] — 2026-06-24

### Added
- **`[HostedService]` attribute** — registers the decorated class via `services.AddHostedService<T>()`.
  The class must implement `IHostedService` or extend `BackgroundService`.
- **AW003 diagnostic** — error when the type passed as `ServiceType` is not implemented by the decorated class.
  Catches mis-configured registrations at compile time rather than at runtime.

---

## [1.4.0] — 2026-06-24

### Added
- **Decorator support** via `[DecorateScoped]`, `[DecorateSingleton]`, and `[DecorateTransient]`.
  Wraps an existing registration with a decorator class; the inner implementation is also registered as a concrete type so the decorator can receive it by injection.
  Multiple decorators on the same service type are chained in a single `RemoveAll` + re-register pass.

---

## [1.3.0] — 2026-06-24

### Added
- **`DuplicateStrategy` enum** and **`Duplicate` property** on all registration attributes.
  - `Add` (default) — registers regardless of existing registrations; last registration wins.
  - `Skip` — skips if the service type is already registered (TryAdd semantics; ideal for library authors).
  - `Replace` — removes all existing registrations for the service type before adding this one.
- **`[TryScoped]`, `[TryTransient]`, `[TrySingleton]`** — shorthand attributes that default to `DuplicateStrategy.Skip`.
- **AW002 diagnostic** (Info) — fires when multiple non-keyed `Add`-strategy registrations share the same service type (last one wins).

---

## [1.2.0] — 2026-06-24

### Added
- **Open generic registration** — `[Scoped]` on `Repository<T> : IRepository<T>` emits `services.AddScoped(typeof(IRepository<>), typeof(Repository<>))`.
  Explicit `ServiceType = typeof(IReadOnlyRepository<>)` is also supported for targeting a specific open generic interface.

---

## [1.0.1] — 2026-06-24

### Fixed
- Corrected assembly metadata so the generator is correctly identified by IDEs and Roslyn tooling.

---

## [1.0.0] — 2026-06-24

### Added
- Initial release.
- `[Scoped]`, `[Singleton]`, `[Transient]` attributes — decorate a class to have AutoWire generate an `IServiceCollection` registration at compile time via Roslyn source generation.
- **Auto-discovery** of service types: when no explicit `ServiceType` is provided, all non-system interfaces the class implements are used; falls back to the concrete type if none are found.
- **Explicit `ServiceType`** constructor argument — registers against the specified interface only.
- **`Key` property** (string) — generates a keyed-service registration via `AddKeyedScoped/Singleton/Transient`. Requires .NET 8+ / `Microsoft.Extensions.DependencyInjection` 8+.
- **AW001 diagnostic** — error when an abstract class carries a registration attribute (abstract classes cannot be instantiated by the DI container).
- Zero runtime overhead: no reflection, no startup scanning, no IL weaving — all work is done at build time.
- Compatible with ASP.NET Core, Worker Services, MAUI, and any project using `Microsoft.Extensions.DependencyInjection`.

---

[1.15.0]: https://github.com/Swevo/AutoWire/compare/v1.14.0...v1.15.0
[1.14.0]: https://github.com/Swevo/AutoWire/compare/v1.13.0...v1.14.0
[1.13.0]: https://github.com/Swevo/AutoWire/compare/v1.12.0...v1.13.0
[1.12.0]: https://github.com/Swevo/AutoWire/compare/v1.11.0...v1.12.0
[1.11.0]: https://github.com/Swevo/AutoWire/compare/v1.10.0...v1.11.0
[1.10.0]: https://github.com/Swevo/AutoWire/compare/v1.9.0...v1.10.0
[1.9.0]: https://github.com/Swevo/AutoWire/compare/v1.8.0...v1.9.0
[1.8.0]: https://github.com/Swevo/AutoWire/compare/v1.7.0...v1.8.0
[1.7.0]: https://github.com/Swevo/AutoWire/compare/v1.6.0...v1.7.0
[1.6.0]: https://github.com/Swevo/AutoWire/compare/v1.5.0...v1.6.0
[1.5.0]: https://github.com/Swevo/AutoWire/compare/v1.4.0...v1.5.0
[1.4.0]: https://github.com/Swevo/AutoWire/compare/v1.3.0...v1.4.0
[1.3.0]: https://github.com/Swevo/AutoWire/compare/v1.2.0...v1.3.0
[1.2.0]: https://github.com/Swevo/AutoWire/compare/v1.0.1...v1.2.0
[1.0.1]: https://github.com/Swevo/AutoWire/compare/v1.0.0...v1.0.1
[1.0.0]: https://github.com/Swevo/AutoWire/releases/tag/v1.0.0
