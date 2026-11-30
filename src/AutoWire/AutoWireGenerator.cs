using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;

namespace AutoWire;

[Generator]
public sealed class AutoWireGenerator : IIncrementalGenerator
{
    // ── Attribute FQNs ─────────────────────────────────────────────────────────
    private const string ScopedFqn            = "AutoWire.ScopedAttribute";
    private const string SingletonFqn         = "AutoWire.SingletonAttribute";
    private const string TransientFqn         = "AutoWire.TransientAttribute";
    private const string TryScopedFqn         = "AutoWire.TryScopedAttribute";
    private const string TrySingletonFqn      = "AutoWire.TrySingletonAttribute";
    private const string TryTransientFqn      = "AutoWire.TryTransientAttribute";
    private const string DecorateScopedFqn    = "AutoWire.DecorateScopedAttribute";
    private const string DecorateSingletonFqn = "AutoWire.DecorateSingletonAttribute";
    private const string DecorateTransientFqn = "AutoWire.DecorateTransientAttribute";
    private const string HostedServiceFqn     = "AutoWire.HostedServiceAttribute";
    private const string OptionsFqn           = "AutoWire.AutoWireOptionsAttribute";
    private const string AutoWireScanFqn      = "AutoWire.AutoWireScanAttribute";
    private const string AutoWireExcludeFqn   = "AutoWire.AutoWireExcludeAttribute";
    private const string FactoryFqn           = "AutoWire.FactoryAttribute";
    private const string OptionsBindingFqn    = "AutoWire.OptionsAttribute";
    private const string HttpClientFqn        = "AutoWire.HttpClientAttribute";
    private const string ValidateFqn          = "AutoWire.ValidateAttribute";
    private const string InterceptorFqn       = "AutoWire.InterceptorAttribute";
    private const string ScanAssemblyFqn      = "AutoWire.ScanAssemblyAttribute";
    private const string EndpointFqn          = "AutoWire.EndpointAttribute";

    private const string DefaultMethodName = "AddAutoWireServices";

    // ── Diagnostics ────────────────────────────────────────────────────────────
    private static readonly DiagnosticDescriptor AW001AbstractClass = new(
        id: "AW001",
        title: "Abstract class decorated with AutoWire attribute",
        messageFormat: "Abstract class '{0}' decorated with [{1}] will not be registered. Abstract classes cannot be instantiated.",
        category: "AutoWire",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Remove the AutoWire attribute from this class, or make the class non-abstract.");

    private static readonly DiagnosticDescriptor AW002DuplicateService = new(
        id: "AW002",
        title: "Multiple non-keyed registrations for the same service type",
        messageFormat: "Multiple non-keyed implementations are registered for '{0}'. The last registration wins. Use [Key] to distinguish, or set Duplicate = DuplicateStrategy.Replace to make the winner explicit.",
        category: "AutoWire",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: "Use keyed services or DuplicateStrategy.Replace/Skip to make your intent clear.");

    private static readonly DiagnosticDescriptor AW003ServiceTypeMismatch = new(
        id: "AW003",
        title: "Class does not implement the specified service type",
        messageFormat: "'{0}' does not implement '{1}'. The registration will fail at runtime.",
        category: "AutoWire",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Ensure the class implements the type passed to the attribute constructor.");

    private static readonly DiagnosticDescriptor AW004CaptiveDependency = new(
        id: "AW004",
        title: "Singleton depends on a Scoped service",
        messageFormat: "Singleton '{0}' depends on Scoped service '{1}'. The scoped service will be captured for the singleton's lifetime, bypassing scope disposal. Inject IServiceScopeFactory and create a scope explicitly instead.",
        category: "AutoWire",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Inject IServiceScopeFactory and create a scope explicitly, or change the dependency's lifetime to Singleton or Transient.");

    private static readonly DiagnosticDescriptor AW005AmbiguousScan = new(
        id: "AW005",
        title: "Type matched by multiple [AutoWireScan] configurations",
        messageFormat: "'{0}' matches more than one [AutoWireScan] configuration. The first matching configuration wins. Consider using [AutoWireExclude] or narrowing namespace patterns to remove the ambiguity.",
        category: "AutoWire",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Use [AutoWireExclude] on the type or narrow the namespace patterns so each type matches exactly one [AutoWireScan] configuration.");

    private static readonly DiagnosticDescriptor AW006TransientDisposable = new(
        id: "AW006",
        title: "Transient service implements IDisposable or IAsyncDisposable",
        messageFormat: "'{0}' is registered as Transient and implements '{1}'. The DI container does not track transient disposables — they will not be disposed at the end of a scope, causing resource leaks. Consider changing the lifetime to Scoped, or manage the instance lifetime manually.",
        category: "AutoWire",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Change the lifetime to Scoped so the container disposes the service when the scope ends, or implement manual lifetime management.");

    private static readonly DiagnosticDescriptor AW007NoInterface = new(
        id: "AW007",
        title: "Service registered without an interface abstraction",
        messageFormat: "'{0}' is registered as a DI service but implements no non-system interfaces. Consider extracting an interface so consumers depend on an abstraction rather than the concrete type.",
        category: "AutoWire",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: "Extract an interface from this class so it can be replaced in tests or with alternate implementations without changing call sites.");

    private static readonly DiagnosticDescriptor AW008DangerousSingletonDependency = new(
        id: "AW008",
        title: "Singleton injects a request-bound or context-sensitive dependency",
        messageFormat: "Singleton '{0}' injects '{1}'. IHttpContextAccessor exposes per-request state (null outside a request), and DbContext is a unit-of-work designed for short-lived scopes. Capture these in a Scoped service, or resolve them via IServiceScopeFactory.",
        category: "AutoWire",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "IHttpContextAccessor and DbContext are not safe for Singleton injection. Move the consuming class to Scoped lifetime, or resolve the dependency inside a manually created scope via IServiceScopeFactory.");

    private static readonly DiagnosticDescriptor AW009ScopedInHostedService = new(
        id: "AW009",
        title: "HostedService injects a Scoped service",
        messageFormat: "'{0}' is a HostedService (effectively Singleton) and injects '{1}' which is registered as Scoped. The Scoped service will be captured for the application lifetime, bypassing disposal. Inject IServiceScopeFactory and create a scope inside ExecuteAsync instead.",
        category: "AutoWire",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "HostedService / BackgroundService runs for the application lifetime and acts like a Singleton. Injecting a Scoped service directly creates a captive dependency. Use IServiceScopeFactory to create a fresh scope per unit of work.");

    private static readonly DiagnosticDescriptor AW010DuplicateInterceptorTarget = new(
        id: "AW010",
        title: "Multiple [Interceptor] attributes target the same interface",
        messageFormat: "Multiple [Interceptor] attributes on '{0}' target the same interface '{1}'. Only the first will be registered; remove the duplicate or use separate interceptor classes.",
        category: "AutoWire",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Each interface can only be wrapped by one proxy class per registration. Having two [Interceptor] attributes on the same class targeting the same interface results in a duplicate registration. Use a single interceptor that composes both concerns.");

    private static readonly DiagnosticDescriptor AW011EmptyInterceptorInterface = new(
        id: "AW011",
        title: "[Interceptor] target interface has no interceptable methods",
        messageFormat: "The interface '{0}' passed to [Interceptor] on '{1}' has no non-generic, non-ref/out instance methods. The generated proxy class will be empty and the interception will have no effect.",
        category: "AutoWire",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Either pass a concrete interface that declares instance methods, or remove the [Interceptor] attribute. Generic methods and methods with ref/out parameters are not proxied.");

    private static readonly DiagnosticDescriptor AW012DecoratorServiceTypeMismatch = new(
        id: "AW012",
        title: "Decorator does not implement the decorated service type",
        messageFormat: "Decorator '{0}' does not implement '{1}'. Decorators must implement the service they decorate.",
        category: "AutoWire",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Ensure the decorator class implements the service type passed to [DecorateScoped], [DecorateSingleton], or [DecorateTransient].");

    private static readonly DiagnosticDescriptor AW013MissingRegistration = new(
        id: "AW013",
        title: "Constructor parameter is not registered with AutoWire",
        messageFormat: "'{0}' constructor parameter '{1}' is not registered with AutoWire. Ensure it is registered manually or add an AutoWire attribute to '{2}'.",
        category: "AutoWire",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Constructor dependencies that are not part of AutoWire's generated registration graph may fail at runtime unless they are registered manually.");

    private static readonly DiagnosticDescriptor AW014InvalidScanAssembly = new(
        id: "AW014",
        title: "[ScanAssembly] marker must come from a referenced assembly",
        messageFormat: "[ScanAssembly] marker type '{0}' does not resolve to a referenced assembly. Use a public type from a referenced project or package.",
        category: "AutoWire",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Pass a public marker type from a referenced assembly so AutoWire can inspect that assembly's metadata.");

    private static readonly DiagnosticDescriptor AW015EmptyScanAssembly = new(
        id: "AW015",
        title: "[ScanAssembly] found no attributed services",
        messageFormat: "[ScanAssembly] found no AutoWire-attributed services in assembly '{0}'",
        category: "AutoWire",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "The referenced assembly resolved successfully, but AutoWire did not find any public services decorated with registration attributes in it.");

    private static readonly DiagnosticDescriptor AW016CircularDependency = new(
        id: "AW016",
        title: "Circular dependency detected between AutoWire-registered services",
        messageFormat: "Circular dependency detected: {0}",
        category: "AutoWire",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Two or more AutoWire-registered services depend on each other (directly or transitively) via their constructors, which will cause the DI container to fail at resolution time. Break the cycle by introducing an abstraction, using a factory, or resolving one side lazily via IServiceScopeFactory / Lazy<T>.");

    private static readonly DiagnosticDescriptor AW017UnusedRegistration = new(
        id: "AW017",
        title: "AutoWire registration appears unused",
        messageFormat: "Service '{0}' is registered by AutoWire but does not appear to be used anywhere in this compilation",
        category: "AutoWire",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: "No constructor parameter or GetService<T>()/GetRequiredService<T>()/GetKeyedService<T>()/GetRequiredKeyedService<T>() call anywhere in this compilation references this service type. It may be dead code, consumed only via reflection, or intended for a different assembly.");

    private static readonly DiagnosticDescriptor AW018ManualRegistrationCanBeMigrated = new(
        id: "AW018",
        title: "Manual DI registration can be migrated to AutoWire",
        messageFormat: "Manual registration '{0}' can be replaced with AutoWire: add '[AutoWire.{1}(typeof({2}))]' to '{3}' and remove this line",
        category: "AutoWire",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: "Use AutoWire attributes directly on implementation classes to remove Program.cs registration boilerplate.");

    private static readonly DiagnosticDescriptor AW019DuplicateKeyedService = new(
        id: "AW019",
        title: "Multiple keyed registrations for the same service type and key",
        messageFormat: "Multiple keyed implementations are registered for '{0}' with key {1}. The last registration wins. Use distinct keys, or set Duplicate = DuplicateStrategy.Replace/Skip to make intent explicit.",
        category: "AutoWire",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: "Use unique keys per service type, or mark the winner explicitly with DuplicateStrategy.Replace/Skip.");

    private static readonly DiagnosticDescriptor AW020DecoratorOrderCollision = new(
        id: "AW020",
        title: "Multiple decorators use the same order for the same service and lifetime",
        messageFormat: "Decorators '{0}' and '{1}' both target service '{2}' with lifetime '{3}' and Order={4}. Ordering is deterministic but likely unintended; use distinct Order values to make the chain explicit.",
        category: "AutoWire",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "When two decorators share the same service/lifetime/order tuple, AutoWire falls back to type-name ordering. Assign distinct Order values to avoid accidental chain ordering.");

    private static readonly DiagnosticDescriptor AW021OpenGenericDecoratorTarget = new(
        id: "AW021",
        title: "Open generic decorator cannot be closed over its service type",
        messageFormat: "Decorator '{0}' targets open generic service type '{1}', but it is not a generic type that implements that service using only its own type parameters. Make the decorator generic (e.g. Decorator<T> : IService<T>) or decorate a closed service type.",
        category: "AutoWire",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Open-generic decorators must be generic types whose type parameters all appear in the implemented service type, so AutoWire can close them over each registered closed service.");

    private static readonly DiagnosticDescriptor AW022InvalidRuntimeCondition = new(
        id: "AW022",
        title: "Invalid runtime configuration condition format",
        messageFormat: "Condition '{0}' on '{1}' uses the runtime config prefix but is invalid. Use 'config:Section:Key=Value' or 'config:Section:Key'.",
        category: "AutoWire",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Runtime config conditions use the 'config:' prefix and optional '=Value'.");

    private static readonly DiagnosticDescriptor AW023RuntimeConditionRequiresConfiguration = new(
        id: "AW023",
        title: "Runtime configuration condition requires IConfiguration reference",
        messageFormat: "Condition '{0}' on '{1}' uses runtime config gating, but this compilation does not reference Microsoft.Extensions.Configuration.Abstractions. The condition will be ignored.",
        category: "AutoWire",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Add a reference to Microsoft.Extensions.Configuration.Abstractions (or any package that brings IConfiguration) to enable runtime condition gating.");

    private static readonly DiagnosticDescriptor AW024EmptyProfile = new(
        id: "AW024",
        title: "Profile is empty or whitespace",
        messageFormat: "Registration '{0}' sets Profile to an empty or whitespace value. It will only activate when AddAutoWireServices(profile: \"\") is called.",
        category: "AutoWire",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Use a non-empty profile name, or remove Profile to make the registration always active.");

    private static readonly DiagnosticDescriptor AW027OpenDecoratorMatchesNothing = new(
        id: "AW027",
        title: "Open generic decorator matched no registered closed service",
        messageFormat: "Open generic decorator '{0}' for '{1}' did not match any closed service registered through AutoWire, so it has no effect. Open-generic registrations (e.g. Repository<T>) cannot be decorated; register closed implementations or decorate a closed service type.",
        category: "AutoWire",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "AutoWire closes an open generic decorator over every closed service registered through AutoWire that matches the service definition. None were found.");

    private static readonly DiagnosticDescriptor AW026ScrutorScanCanBeMigrated = new(
        id: "AW026",
        title: "Scrutor scan registration can be migrated to AutoWire",
        messageFormat: "Scrutor call '{0}' can be migrated to AutoWire attributes/[AutoWireScan]. This helps remove runtime scanning and improve AOT/startup characteristics.",
        category: "AutoWire",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: "Migrate Scrutor Scan() chains to AutoWire attributes or assembly-level [AutoWireScan] where possible.");

    // ── Attribute source ───────────────────────────────────────────────────────
    private const string AttributeSource = """
        // <auto-generated by AutoWire/>
        #nullable enable
        using System;

        namespace AutoWire
        {
            /// <summary>Controls how duplicate registrations for the same service type are handled.</summary>
            internal enum DuplicateStrategy
            {
                /// <summary>Add the registration regardless of existing registrations (default). Last registration wins.</summary>
                Add = 0,
                /// <summary>Only register if no registration already exists for the service type (TryAdd semantics). Ideal for NuGet library authors.</summary>
                Skip = 1,
                /// <summary>Remove all existing registrations for the service type before adding this one. Makes the winner explicit.</summary>
                Replace = 2
            }

            /// <summary>Registers the decorated class as a <b>scoped</b> service via AutoWire source generation.</summary>
            [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
            internal sealed class ScopedAttribute : Attribute
            {
                /// <summary>The explicit service type to register against. When null, all non-system interfaces are used.</summary>
                public Type? ServiceType { get; }
                /// <summary>When two or more service types are specified, all types to register against. Takes priority over <see cref="ServiceType"/>.</summary>
                public Type[]? ServiceTypes { get; }
                /// <summary>Optional keyed-service key. Accepts a string or any enum value. Requires .NET 8+ / Microsoft.Extensions.DependencyInjection 8+.</summary>
                public object? Key { get; set; }
                /// <summary>Controls how duplicate registrations for the same service type are handled.</summary>
                public DuplicateStrategy Duplicate { get; set; } = DuplicateStrategy.Add;
                /// <summary>Also registers the concrete type itself in addition to the interface(s). Useful when you need to inject by concrete type in tests or internal code.</summary>
                public bool IncludeSelf { get; set; }
                /// <summary>Only registers this service when <c>AddAutoWireServices(profile: "...")</c> is called with a matching profile. When null, the service is always registered.</summary>
                public string? Profile { get; set; }
                /// <summary>When set, wraps the registration in a <c>#if SYMBOL ... #endif</c> preprocessor block. Example: <c>Condition = "DEBUG"</c>.</summary>
                public string? Condition { get; set; }
                /// <summary>Also registers <c>Lazy&lt;T&gt;</c> via <c>AddTransient</c> so consumers can take a lazy dependency on this service.</summary>
                public bool IncludeLazy { get; set; }
                /// <summary>When set, this service belongs to the named module. Module services are registered via the generated <c>Add{Module}Module()</c> extension method instead of <c>AddAutoWireServices()</c>.</summary>
                public string? Module { get; set; }
                /// <summary>When set, the runtime lifetime is resolved from <c>configuration["AutoWire:Lifetime:" + ConfigKey]</c> ("Scoped"/"Singleton"/"Transient", case-insensitive), falling back to this attribute's declared lifetime when absent or unrecognized.</summary>
                public string? ConfigKey { get; set; }
                /// <summary>Registers against all non-system interfaces the class implements (or as concrete type if none).</summary>
                public ScopedAttribute() { }
                /// <summary>Registers against the specified service type only.</summary>
                public ScopedAttribute(Type serviceType) { ServiceType = serviceType; }
                /// <summary>Registers against multiple explicit service types. Equivalent to stacking multiple [Scoped] attributes.</summary>
                public ScopedAttribute(Type serviceType1, Type serviceType2, params Type[] additionalTypes)
                {
                    ServiceType = serviceType1;
                    ServiceTypes = global::System.Linq.Enumerable.ToArray(global::System.Linq.Enumerable.Concat(new[] { serviceType1, serviceType2 }, additionalTypes));
                }
            }
            [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
            internal sealed class SingletonAttribute : Attribute
            {
                /// <summary>The explicit service type to register against. When null, all non-system interfaces are used.</summary>
                public Type? ServiceType { get; }
                /// <summary>When two or more service types are specified, all types to register against. Takes priority over <see cref="ServiceType"/>.</summary>
                public Type[]? ServiceTypes { get; }
                /// <summary>Optional keyed-service key. Accepts a string or any enum value. Requires .NET 8+ / Microsoft.Extensions.DependencyInjection 8+.</summary>
                public object? Key { get; set; }
                /// <summary>Controls how duplicate registrations for the same service type are handled.</summary>
                public DuplicateStrategy Duplicate { get; set; } = DuplicateStrategy.Add;
                /// <summary>Also registers the concrete type itself in addition to the interface(s). Useful when you need to inject by concrete type in tests or internal code.</summary>
                public bool IncludeSelf { get; set; }
                /// <summary>Only registers this service when <c>AddAutoWireServices(profile: "...")</c> is called with a matching profile. When null, the service is always registered.</summary>
                public string? Profile { get; set; }
                /// <summary>When set, wraps the registration in a <c>#if SYMBOL ... #endif</c> preprocessor block.</summary>
                public string? Condition { get; set; }
                /// <summary>Also registers <c>Lazy&lt;T&gt;</c> via <c>AddTransient</c> so consumers can take a lazy dependency on this service.</summary>
                public bool IncludeLazy { get; set; }
                /// <summary>When set, this service belongs to the named module. Module services are registered via the generated <c>Add{Module}Module()</c> extension method instead of <c>AddAutoWireServices()</c>.</summary>
                public string? Module { get; set; }
                /// <summary>When set, the runtime lifetime is resolved from <c>configuration["AutoWire:Lifetime:" + ConfigKey]</c> ("Scoped"/"Singleton"/"Transient", case-insensitive), falling back to this attribute's declared lifetime when absent or unrecognized.</summary>
                public string? ConfigKey { get; set; }
                /// <summary>Registers against all non-system interfaces the class implements (or as concrete type if none).</summary>
                public SingletonAttribute() { }
                /// <summary>Registers against the specified service type only.</summary>
                public SingletonAttribute(Type serviceType) { ServiceType = serviceType; }
                /// <summary>Registers against multiple explicit service types. Equivalent to stacking multiple [Singleton] attributes.</summary>
                public SingletonAttribute(Type serviceType1, Type serviceType2, params Type[] additionalTypes)
                {
                    ServiceType = serviceType1;
                    ServiceTypes = global::System.Linq.Enumerable.ToArray(global::System.Linq.Enumerable.Concat(new[] { serviceType1, serviceType2 }, additionalTypes));
                }
            }

            /// <summary>Registers the decorated class as a <b>transient</b> service via AutoWire source generation.</summary>
            [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
            internal sealed class TransientAttribute : Attribute
            {
                /// <summary>The explicit service type to register against. When null, all non-system interfaces are used.</summary>
                public Type? ServiceType { get; }
                /// <summary>When two or more service types are specified, all types to register against. Takes priority over <see cref="ServiceType"/>.</summary>
                public Type[]? ServiceTypes { get; }
                /// <summary>Optional keyed-service key. Accepts a string or any enum value. Requires .NET 8+ / Microsoft.Extensions.DependencyInjection 8+.</summary>
                public object? Key { get; set; }
                /// <summary>Controls how duplicate registrations for the same service type are handled.</summary>
                public DuplicateStrategy Duplicate { get; set; } = DuplicateStrategy.Add;
                /// <summary>Also registers the concrete type itself in addition to the interface(s). Useful when you need to inject by concrete type in tests or internal code.</summary>
                public bool IncludeSelf { get; set; }
                /// <summary>Only registers this service when <c>AddAutoWireServices(profile: "...")</c> is called with a matching profile. When null, the service is always registered.</summary>
                public string? Profile { get; set; }
                /// <summary>When set, wraps the registration in a <c>#if SYMBOL ... #endif</c> preprocessor block.</summary>
                public string? Condition { get; set; }
                /// <summary>Also registers <c>Lazy&lt;T&gt;</c> via <c>AddTransient</c> so consumers can take a lazy dependency on this service.</summary>
                public bool IncludeLazy { get; set; }
                /// <summary>When set, this service belongs to the named module. Module services are registered via the generated <c>Add{Module}Module()</c> extension method instead of <c>AddAutoWireServices()</c>.</summary>
                public string? Module { get; set; }
                /// <summary>When set, the runtime lifetime is resolved from <c>configuration["AutoWire:Lifetime:" + ConfigKey]</c> ("Scoped"/"Singleton"/"Transient", case-insensitive), falling back to this attribute's declared lifetime when absent or unrecognized.</summary>
                public string? ConfigKey { get; set; }
                /// <summary>Registers against all non-system interfaces the class implements (or as concrete type if none).</summary>
                public TransientAttribute() { }
                /// <summary>Registers against the specified service type only.</summary>
                public TransientAttribute(Type serviceType) { ServiceType = serviceType; }
                /// <summary>Registers against multiple explicit service types. Equivalent to stacking multiple [Transient] attributes.</summary>
                public TransientAttribute(Type serviceType1, Type serviceType2, params Type[] additionalTypes)
                {
                    ServiceType = serviceType1;
                    ServiceTypes = global::System.Linq.Enumerable.ToArray(global::System.Linq.Enumerable.Concat(new[] { serviceType1, serviceType2 }, additionalTypes));
                }
            }

            /// <summary>
            /// Registers the decorated class as a <b>scoped</b> service using TryAdd semantics —
            /// the registration is skipped if the service type is already registered.
            /// Ideal for NuGet library authors who want to provide defaults without overriding consumer registrations.
            /// </summary>
            [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
            internal sealed class TryScopedAttribute : Attribute
            {
                /// <summary>The explicit service type to register against. When null, all non-system interfaces are used.</summary>
                public Type? ServiceType { get; }
                /// <summary>When two or more service types are specified, all types to register against. Takes priority over <see cref="ServiceType"/>.</summary>
                public Type[]? ServiceTypes { get; }
                /// <summary>Optional keyed-service key. Accepts a string or any enum value. Requires .NET 8+ / Microsoft.Extensions.DependencyInjection 8+.</summary>
                public object? Key { get; set; }
                /// <summary>Also registers the concrete type itself in addition to the interface(s). Useful when you need to inject by concrete type in tests or internal code.</summary>
                public bool IncludeSelf { get; set; }
                /// <summary>Only registers this service when <c>AddAutoWireServices(profile: "...")</c> is called with a matching profile. When null, the service is always registered.</summary>
                public string? Profile { get; set; }
                /// <summary>When set, wraps the registration in a <c>#if SYMBOL ... #endif</c> preprocessor block.</summary>
                public string? Condition { get; set; }
                /// <summary>Also registers <c>Lazy&lt;T&gt;</c> via <c>AddTransient</c> so consumers can take a lazy dependency on this service.</summary>
                public bool IncludeLazy { get; set; }
                /// <summary>When set, this service belongs to the named module. Module services are registered via the generated <c>Add{Module}Module()</c> extension method instead of <c>AddAutoWireServices()</c>.</summary>
                public string? Module { get; set; }
                /// <summary>When set, the runtime lifetime is resolved from <c>configuration["AutoWire:Lifetime:" + ConfigKey]</c> ("Scoped"/"Singleton"/"Transient", case-insensitive), falling back to this attribute's declared lifetime when absent or unrecognized.</summary>
                public string? ConfigKey { get; set; }
                public TryScopedAttribute() { }
                public TryScopedAttribute(Type serviceType) { ServiceType = serviceType; }
                public TryScopedAttribute(Type serviceType1, Type serviceType2, params Type[] additionalTypes)
                {
                    ServiceType = serviceType1;
                    ServiceTypes = global::System.Linq.Enumerable.ToArray(global::System.Linq.Enumerable.Concat(new[] { serviceType1, serviceType2 }, additionalTypes));
                }
            }

            /// <summary>
            /// Registers the decorated class as a <b>singleton</b> service using TryAdd semantics —
            /// the registration is skipped if the service type is already registered.
            /// Ideal for NuGet library authors who want to provide defaults without overriding consumer registrations.
            /// </summary>
            [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
            internal sealed class TrySingletonAttribute : Attribute
            {
                /// <summary>The explicit service type to register against. When null, all non-system interfaces are used.</summary>
                public Type? ServiceType { get; }
                /// <summary>When two or more service types are specified, all types to register against. Takes priority over <see cref="ServiceType"/>.</summary>
                public Type[]? ServiceTypes { get; }
                /// <summary>Optional keyed-service key. Accepts a string or any enum value. Requires .NET 8+ / Microsoft.Extensions.DependencyInjection 8+.</summary>
                public object? Key { get; set; }
                /// <summary>Also registers the concrete type itself in addition to the interface(s). Useful when you need to inject by concrete type in tests or internal code.</summary>
                public bool IncludeSelf { get; set; }
                /// <summary>Only registers this service when <c>AddAutoWireServices(profile: "...")</c> is called with a matching profile. When null, the service is always registered.</summary>
                public string? Profile { get; set; }
                /// <summary>When set, wraps the registration in a <c>#if SYMBOL ... #endif</c> preprocessor block.</summary>
                public string? Condition { get; set; }
                /// <summary>Also registers <c>Lazy&lt;T&gt;</c> via <c>AddTransient</c> so consumers can take a lazy dependency on this service.</summary>
                public bool IncludeLazy { get; set; }
                /// <summary>When set, this service belongs to the named module. Module services are registered via the generated <c>Add{Module}Module()</c> extension method instead of <c>AddAutoWireServices()</c>.</summary>
                public string? Module { get; set; }
                /// <summary>When set, the runtime lifetime is resolved from <c>configuration["AutoWire:Lifetime:" + ConfigKey]</c> ("Scoped"/"Singleton"/"Transient", case-insensitive), falling back to this attribute's declared lifetime when absent or unrecognized.</summary>
                public string? ConfigKey { get; set; }
                public TrySingletonAttribute() { }
                public TrySingletonAttribute(Type serviceType) { ServiceType = serviceType; }
                public TrySingletonAttribute(Type serviceType1, Type serviceType2, params Type[] additionalTypes)
                {
                    ServiceType = serviceType1;
                    ServiceTypes = global::System.Linq.Enumerable.ToArray(global::System.Linq.Enumerable.Concat(new[] { serviceType1, serviceType2 }, additionalTypes));
                }
            }

            /// <summary>
            /// Registers the decorated class as a <b>transient</b> service using TryAdd semantics —
            /// the registration is skipped if the service type is already registered.
            /// Ideal for NuGet library authors who want to provide defaults without overriding consumer registrations.
            /// </summary>
            [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
            internal sealed class TryTransientAttribute : Attribute
            {
                /// <summary>The explicit service type to register against. When null, all non-system interfaces are used.</summary>
                public Type? ServiceType { get; }
                /// <summary>When two or more service types are specified, all types to register against. Takes priority over <see cref="ServiceType"/>.</summary>
                public Type[]? ServiceTypes { get; }
                /// <summary>Optional keyed-service key. Accepts a string or any enum value. Requires .NET 8+ / Microsoft.Extensions.DependencyInjection 8+.</summary>
                public object? Key { get; set; }
                /// <summary>Also registers the concrete type itself in addition to the interface(s). Useful when you need to inject by concrete type in tests or internal code.</summary>
                public bool IncludeSelf { get; set; }
                /// <summary>Only registers this service when <c>AddAutoWireServices(profile: "...")</c> is called with a matching profile. When null, the service is always registered.</summary>
                public string? Profile { get; set; }
                /// <summary>When set, wraps the registration in a <c>#if SYMBOL ... #endif</c> preprocessor block.</summary>
                public string? Condition { get; set; }
                /// <summary>Also registers <c>Lazy&lt;T&gt;</c> via <c>AddTransient</c> so consumers can take a lazy dependency on this service.</summary>
                public bool IncludeLazy { get; set; }
                /// <summary>When set, this service belongs to the named module. Module services are registered via the generated <c>Add{Module}Module()</c> extension method instead of <c>AddAutoWireServices()</c>.</summary>
                public string? Module { get; set; }
                /// <summary>When set, the runtime lifetime is resolved from <c>configuration["AutoWire:Lifetime:" + ConfigKey]</c> ("Scoped"/"Singleton"/"Transient", case-insensitive), falling back to this attribute's declared lifetime when absent or unrecognized.</summary>
                public string? ConfigKey { get; set; }
                public TryTransientAttribute() { }
                public TryTransientAttribute(Type serviceType) { ServiceType = serviceType; }
                public TryTransientAttribute(Type serviceType1, Type serviceType2, params Type[] additionalTypes)
                {
                    ServiceType = serviceType1;
                    ServiceTypes = global::System.Linq.Enumerable.ToArray(global::System.Linq.Enumerable.Concat(new[] { serviceType1, serviceType2 }, additionalTypes));
                }
            }

            /// <summary>
            /// Registers the decorated class as a hosted background service via
            /// <c>services.AddHostedService&lt;T&gt;()</c>.
            /// The class must implement <c>Microsoft.Extensions.Hosting.IHostedService</c>
            /// or extend <c>Microsoft.Extensions.Hosting.BackgroundService</c>.
            /// </summary>
            [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
            internal sealed class HostedServiceAttribute : Attribute { }

            /// <summary>
            /// Wraps the existing <b>scoped</b> registration for <paramref name="serviceType"/> with this decorator class.
            /// The inner implementation is self-registered so that the decorator can be injected with the concrete type.
            /// </summary>
            [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
            internal sealed class DecorateScopedAttribute : Attribute
            {
                public Type ServiceType { get; }
                /// <summary>Controls the order in which decorators are applied when multiple decorators target the same service type. Lower values are applied first (closer to the inner service). Default is 0.</summary>
                public int Order { get; set; }
                public DecorateScopedAttribute(Type serviceType) { ServiceType = serviceType; }
            }

            /// <summary>Wraps the existing <b>singleton</b> registration for <paramref name="serviceType"/> with this decorator class.</summary>
            [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
            internal sealed class DecorateSingletonAttribute : Attribute
            {
                public Type ServiceType { get; }
                /// <summary>Controls the order in which decorators are applied when multiple decorators target the same service type. Lower values are applied first (closer to the inner service). Default is 0.</summary>
                public int Order { get; set; }
                public DecorateSingletonAttribute(Type serviceType) { ServiceType = serviceType; }
            }

            /// <summary>Wraps the existing <b>transient</b> registration for <paramref name="serviceType"/> with this decorator class.</summary>
            [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
            internal sealed class DecorateTransientAttribute : Attribute
            {
                public Type ServiceType { get; }
                /// <summary>Controls the order in which decorators are applied when multiple decorators target the same service type. Lower values are applied first (closer to the inner service). Default is 0.</summary>
                public int Order { get; set; }
                public DecorateTransientAttribute(Type serviceType) { ServiceType = serviceType; }
            }

            /// <summary>Assembly-level options for AutoWire source generation.</summary>
            [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
            internal sealed class AutoWireOptionsAttribute : Attribute
            {
                /// <summary>
                /// The name of the generated extension method. Defaults to <c>AddAutoWireServices</c>, which is
                /// generated as <c>internal</c> so projects that reference each other never clash. A custom name is
                /// generated as <c>public</c>, so a library can expose its registrations to referencing projects.
                /// <example>[assembly: AutoWire.AutoWireOptions(MethodName = "AddMyLibrary")]</example>
                /// </summary>
                public string MethodName { get; set; } = "AddAutoWireServices";
            }

            /// <summary>
            /// Scans the referenced assembly that contains <paramref name="markerType"/> and includes any
            /// public classes decorated with AutoWire registration attributes.
            /// Apply at the assembly level and repeat for each referenced assembly you want to include.
            /// </summary>
            /// <example>[assembly: AutoWire.ScanAssembly(typeof(MyApp.Core.MarkerType))]</example>
            [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
            internal sealed class ScanAssemblyAttribute : Attribute
            {
                /// <summary>A public marker type from the referenced assembly to scan.</summary>
                public Type MarkerType { get; }
                public ScanAssemblyAttribute(Type markerType) { MarkerType = markerType; }
            }

            /// <summary>
            /// Scans the specified namespace and registers all non-abstract, non-excluded classes
            /// that do not already carry an explicit AutoWire registration attribute.
            /// Apply at the assembly level — can be used multiple times for different namespaces or lifetimes.
            /// </summary>
            /// <example>[assembly: AutoWire.AutoWireScan("MyApp.Services")]</example>
            [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
            internal sealed class AutoWireScanAttribute : Attribute
            {
                /// <summary>The namespace to scan. Sub-namespaces are included by default.</summary>
                public string Namespace { get; }
                /// <summary>The DI lifetime for all scanned services. Accepts "Scoped" (default), "Singleton", or "Transient".</summary>
                public string Lifetime { get; set; } = "Scoped";
                /// <summary>When true (default), also scans child namespaces such as MyApp.Services.Impl.</summary>
                public bool IncludeSubNamespaces { get; set; } = true;
                /// <summary>
                /// When set, scans the assembly that contains this type rather than the current assembly.
                /// Use any public type from the target assembly as a marker.
                /// </summary>
                /// <example>[assembly: AutoWire.AutoWireScan("External.Services", AssemblyOf = typeof(External.Services.MarkerType))]</example>
                public Type? AssemblyOf { get; set; }
                public AutoWireScanAttribute(string @namespace) { Namespace = @namespace; }
            }

            /// <summary>Opts this class out of convention-based scanning via <see cref="AutoWireScanAttribute"/>.</summary>
            [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
            internal sealed class AutoWireExcludeAttribute : Attribute { }

            /// <summary>
            /// Generates options binding boilerplate for the decorated class:
            /// <c>services.AddOptions&lt;T&gt;().BindConfiguration("Section").ValidateDataAnnotations().ValidateOnStart()</c>.
            /// Requires <c>Microsoft.Extensions.Options.ConfigurationExtensions</c>,
            /// <c>Microsoft.Extensions.Options.DataAnnotations</c>, and <c>Microsoft.Extensions.Hosting.Abstractions</c>.
            /// </summary>
            /// <example>
            /// [Options("Database")]
            /// public class DatabaseOptions { ... }
            /// </example>
            [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
            internal sealed class OptionsAttribute : Attribute
            {
                /// <summary>The configuration section key. When null, uses the class name (with "Options" suffix stripped if present).</summary>
                public string? Section { get; }
                /// <summary>When true (default), chains <c>.ValidateDataAnnotations()</c>. Requires <c>Microsoft.Extensions.Options.DataAnnotations</c>.</summary>
                public bool ValidateDataAnnotations { get; set; } = true;
                /// <summary>When true (default), chains <c>.ValidateOnStart()</c>. Requires <c>Microsoft.Extensions.Hosting.Abstractions</c>.</summary>
                public bool ValidateOnStart { get; set; } = true;
                /// <summary>Uses the class name (minus "Options" suffix) as the section key.</summary>
                public OptionsAttribute() { }
                /// <summary>Binds configuration from the specified section key.</summary>
                public OptionsAttribute(string section) { Section = section; }
            }

            /// <summary>
            /// Registers the decorated class as a factory and its <c>Create()</c> return type as a DI service.
            /// AutoWire emits two registrations:
            /// <list type="bullet">
            ///   <item>The factory class itself, with <see cref="FactoryLifetime"/> (default: Singleton).</item>
            ///   <item>The product type (<see cref="ServiceType"/>), with <see cref="Lifetime"/> (default: Scoped),
            ///         resolved via <c>sp =&gt; sp.GetRequiredService&lt;FactoryClass&gt;().Create()</c>.</item>
            /// </list>
            /// </summary>
            /// <example>
            /// [Factory(typeof(IDbConnection))]
            /// public class DbConnectionFactory { public IDbConnection Create() => ...; }
            /// </example>
            [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
            internal sealed class FactoryAttribute : Attribute
            {
                /// <summary>The product type to register via the factory's <c>Create()</c> method.</summary>
                public Type ServiceType { get; }
                /// <summary>The DI lifetime for the <b>product</b>. Default is <c>"Scoped"</c>.</summary>
                public string Lifetime { get; set; } = "Scoped";
                /// <summary>The DI lifetime for the <b>factory class itself</b>. Default is <c>"Singleton"</c>.</summary>
                public string FactoryLifetime { get; set; } = "Singleton";
                public FactoryAttribute(Type serviceType) { ServiceType = serviceType; }
            }

            /// <summary>
            /// Registers the decorated class as a typed <c>HttpClient</c> via
            /// <c>services.AddHttpClient&lt;T&gt;()</c>.
            /// Requires <c>Microsoft.Extensions.Http</c>.
            /// </summary>
            /// <example>
            /// [HttpClient]
            /// public class GitHubClient { public GitHubClient(HttpClient http) { } }
            ///
            /// [HttpClient(Name = "GitHub", BaseAddress = "https://api.github.com")]
            /// public class GitHubClient { }
            /// </example>
            [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
            internal sealed class HttpClientAttribute : Attribute
            {
                /// <summary>Optional named-client name. When null the type name is used (typed client).</summary>
                public string? Name { get; set; }
                /// <summary>Optional base address set on the underlying <c>HttpClient</c>.</summary>
                public string? BaseAddress { get; set; }
                /// <summary>
                /// When true, chains <c>.AddStandardResilienceHandler()</c> which adds retry, circuit breaker,
                /// and timeout policies. Requires <c>Microsoft.Extensions.Http.Resilience</c>.
                /// </summary>
                public bool Resilience { get; set; }
                /// <summary>Optional HTTP client timeout in seconds. Maps to <c>HttpClient.Timeout</c>.</summary>
                public int Timeout { get; set; }
                /// <summary>
                /// Optional default request headers in "Key:Value" format, e.g. <c>new[] { "Accept:application/json" }</c>.
                /// Each entry is split on the first colon.
                /// </summary>
                public string[]? DefaultHeaders { get; set; }
                /// <summary>
                /// When true, registers the named client via <c>IHttpClientFactory</c> instead of a typed client.
                /// Emits <c>services.AddHttpClient(Name)</c> and a scoped factory delegate
                /// <c>sp => sp.GetRequiredService&lt;IHttpClientFactory&gt;().CreateClient(Name)</c>.
                /// Requires <see cref="Name"/> to be set.
                /// </summary>
                public bool UseFactory { get; set; }
            }

            /// <summary>
            /// Registers the decorated <see cref="FluentValidation.AbstractValidator{T}"/> subclass as
            /// <c>services.AddScoped&lt;IValidator&lt;T&gt;, ValidatorClass&gt;()</c>.
            /// Requires <c>FluentValidation</c>.
            /// </summary>
            /// <example>
            /// [Validate]
            /// public class CreateOrderCommandValidator : AbstractValidator&lt;CreateOrderCommand&gt; { }
            /// // → services.AddScoped&lt;IValidator&lt;CreateOrderCommand&gt;, CreateOrderCommandValidator&gt;();
            /// </example>
            [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
            internal sealed class ValidateAttribute : Attribute { }

            /// <summary>
            /// Registers the decorated class as a compile-time interceptor for the specified service type.
            /// AutoWire generates a proxy class implementing <typeparamref name="TService"/> that routes every
            /// method call through this class's <c>IAutoWireInterceptor.Intercept</c> implementation.
            /// No runtime proxy library required — the proxy is emitted as C# source at build time.
            /// </summary>
            /// <example>
            /// [Interceptor(typeof(IOrderService))]
            /// public class LoggingInterceptor : IAutoWireInterceptor
            /// {
            ///     public void Intercept(IAutoWireInvocation inv)
            ///     {
            ///         Console.WriteLine($"Calling {inv.MethodName}");
            ///         inv.Proceed();
            ///     }
            /// }
            /// </example>
            [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
            internal sealed class InterceptorAttribute : Attribute
            {
                /// <summary>The interface type to intercept. A compile-time proxy implementing this interface will be generated.</summary>
                public Type ServiceType { get; }
                /// <summary>The DI lifetime for both the proxy and the interceptor. Default is <c>"Scoped"</c>.</summary>
                public string Lifetime { get; set; } = "Scoped";
                public InterceptorAttribute(Type serviceType) { ServiceType = serviceType; }
            }


            /// <summary>
            /// Marks a class as a minimal-API endpoint handler. The class must declare a <c>public static</c>
            /// method literally named <c>Handle</c> or <c>HandleAsync</c> (any signature — ASP.NET Core minimal
            /// API model binding resolves the parameters). AutoWire generates a <c>MapAutoWireEndpoints</c>
            /// extension method on <c>IEndpointRouteBuilder</c> that maps every <c>[Endpoint]</c>-decorated class.
            /// </summary>
            /// <example>
            /// [Endpoint("GET", "/orders/{id}")]
            /// public static class GetOrder
            /// {
            ///     public static IResult Handle(int id) => Results.Ok(new { id });
            /// }
            /// </example>
            [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
            internal sealed class EndpointAttribute : Attribute
            {
                /// <summary>The HTTP method, e.g. <c>"GET"</c>, <c>"POST"</c>, <c>"PUT"</c>, <c>"DELETE"</c>, <c>"PATCH"</c>. Any other value falls back to <c>MapMethods</c>.</summary>
                public string Method { get; }
                /// <summary>The route pattern, e.g. <c>"/orders/{id}"</c>.</summary>
                public string Route { get; }
                public EndpointAttribute(string method, string route) { Method = method; Route = route; }
            }
        }
        """;

    // ── Interceptor contracts ──────────────────────────────────────────────────

    private const string InterceptorInterfaceMetadataName = "AutoWire.IAutoWireInterceptor";
    private const string InvocationInterfaceMetadataName = "AutoWire.IAutoWireInvocation";

    /// <summary>
    /// Public because user interceptors implement them on public classes. Emitted only when no referenced
    /// assembly already exposes them, so two AutoWire projects in a reference chain share one definition
    /// instead of producing CS0436 type conflicts.
    /// </summary>
    private const string InterceptorContractsSource = """
        // <auto-generated by AutoWire/>
        #nullable enable

        namespace AutoWire
        {
            /// <summary>
            /// Implement this interface on your interceptor class to intercept method calls routed through
            /// the AutoWire-generated proxy.
            /// </summary>
            public interface IAutoWireInterceptor
            {
                void Intercept(IAutoWireInvocation invocation);
            }

            /// <summary>Represents a single method invocation being intercepted.</summary>
            public interface IAutoWireInvocation
            {
                /// <summary>The name of the intercepted method.</summary>
                string MethodName { get; }
                /// <summary>The arguments passed to the method. You may modify them before calling <see cref="Proceed"/>.</summary>
                object?[] Arguments { get; }
                /// <summary>Gets or sets the return value. Set this before <see cref="Proceed"/> to short-circuit; or override after Proceed to change the result.</summary>
                object? ReturnValue { get; set; }
                /// <summary>Calls the actual inner implementation. Must be called to complete the invocation unless you want to short-circuit.</summary>
                void Proceed();
            }
        }
        """;

    private static bool ReferencedAssemblyProvidesInterceptorContracts(Compilation compilation)
    {
        foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
        {
            if (assembly.GetTypeByMetadataName(InterceptorInterfaceMetadataName) is { DeclaredAccessibility: Accessibility.Public } &&
                assembly.GetTypeByMetadataName(InvocationInterfaceMetadataName) is { DeclaredAccessibility: Accessibility.Public })
                return true;
        }

        return false;
    }

    // ── Test-override helper source ────────────────────────────────────────────

    /// <summary>
    /// Hand-written (not source-generated per-compilation) extension methods for overriding DI
    /// registrations in tests. Distributed the same way as <see cref="AttributeSource"/> — via
    /// <c>RegisterPostInitializationOutput</c> — since the AutoWire package ships no compiled runtime
    /// library (analyzer-only package, see <c>IncludeBuildOutput=false</c> in AutoWire.csproj).
    /// </summary>
    private const string TestExtensionsSource = """
        // <auto-generated by AutoWire/>
        #nullable enable

        namespace AutoWire
        {
            using System;
            using System.Linq;
            using Microsoft.Extensions.DependencyInjection;

            /// <summary>
            /// Test-helper extension methods for overriding AutoWire (or any) DI registrations in unit/integration
            /// test setup, e.g. <c>services.OverrideService&lt;IFoo, FakeFoo&gt;()</c>.
            /// </summary>
            internal static class AutoWireTestExtensions
            {
                /// <summary>
                /// Removes any existing registrations for <typeparamref name="TService"/> and registers
                /// <typeparamref name="TImplementation"/> in their place with the given <paramref name="lifetime"/>.
                /// </summary>
                public static IServiceCollection OverrideService<
                    TService,
        #if NET5_0_OR_GREATER
                    [System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicConstructors)]
        #endif
                    TImplementation>(
                    this IServiceCollection services,
                    ServiceLifetime lifetime = ServiceLifetime.Scoped)
                    where TService : class
                    where TImplementation : class, TService
                {
                    RemoveExisting<TService>(services);
                    services.Add(new ServiceDescriptor(typeof(TService), typeof(TImplementation), lifetime));
                    return services;
                }

                /// <summary>
                /// Removes any existing registrations for <typeparamref name="TService"/> and registers the given
                /// <paramref name="instance"/> as a singleton in their place.
                /// </summary>
                public static IServiceCollection OverrideService<TService>(
                    this IServiceCollection services,
                    TService instance)
                    where TService : class
                {
                    RemoveExisting<TService>(services);
                    services.Add(new ServiceDescriptor(typeof(TService), instance!));
                    return services;
                }

                private static void RemoveExisting<TService>(IServiceCollection services)
                {
                    foreach (var descriptor in services.Where(static d => d.ServiceType == typeof(TService)).ToList())
                        services.Remove(descriptor);
                }
            }
        }
        """;

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        context.RegisterPostInitializationOutput(static ctx =>
            ctx.AddSource("AutoWireAttributes.g.cs", SourceText.From(AttributeSource, Encoding.UTF8)));

        var needsInterceptorContracts = context.CompilationProvider.Select(static (compilation, _) =>
            !ReferencedAssemblyProvidesInterceptorContracts(compilation));
        context.RegisterSourceOutput(needsInterceptorContracts, static (ctx, needed) =>
        {
            if (!needed) return;
            ctx.AddSource("AutoWireInterceptorContracts.g.cs", SourceText.From(InterceptorContractsSource, Encoding.UTF8));
        });

        // Only emit the test-override helpers when Microsoft.Extensions.DependencyInjection.Abstractions
        // is actually referenced, so AutoWire consumers who use only non-DI attributes are unaffected.
        var hasServiceCollectionType = context.CompilationProvider.Select(static (compilation, _) =>
            compilation.GetTypeByMetadataName("Microsoft.Extensions.DependencyInjection.IServiceCollection") is not null);
        context.RegisterSourceOutput(hasServiceCollectionType, static (ctx, hasType) =>
        {
            if (!hasType) return;
            ctx.AddSource("AutoWireTestExtensions.g.cs", SourceText.From(TestExtensionsSource, Encoding.UTF8));
        });

        // ── Registration pipelines ─────────────────────────────────────────────
        var scoped       = CollectRegistrations(context, ScopedFqn,       "Scoped",    DuplicateStrategy.Add);
        var singleton    = CollectRegistrations(context, SingletonFqn,    "Singleton", DuplicateStrategy.Add);
        var transient    = CollectRegistrations(context, TransientFqn,    "Transient", DuplicateStrategy.Add);
        var tryScoped    = CollectRegistrations(context, TryScopedFqn,    "Scoped",    DuplicateStrategy.Skip);
        var trySingleton = CollectRegistrations(context, TrySingletonFqn, "Singleton", DuplicateStrategy.Skip);
        var tryTransient = CollectRegistrations(context, TryTransientFqn, "Transient", DuplicateStrategy.Skip);

        // ── AW001: abstract class diagnostics ─────────────────────────────────
        RegisterAbstractDiagnostics(context, ScopedFqn,          "Scoped");
        RegisterAbstractDiagnostics(context, SingletonFqn,       "Singleton");
        RegisterAbstractDiagnostics(context, TransientFqn,       "Transient");
        RegisterAbstractDiagnostics(context, TryScopedFqn,       "TryScoped");
        RegisterAbstractDiagnostics(context, TrySingletonFqn,    "TrySingleton");
        RegisterAbstractDiagnostics(context, TryTransientFqn,    "TryTransient");
        RegisterAbstractDiagnostics(context, DecorateScopedFqn,    "DecorateScoped");
        RegisterAbstractDiagnostics(context, DecorateSingletonFqn, "DecorateSingleton");
        RegisterAbstractDiagnostics(context, DecorateTransientFqn, "DecorateTransient");
        RegisterAbstractDiagnostics(context, HostedServiceFqn,     "HostedService");

        // ── AW003: service type not implemented ───────────────────────────────
        RegisterServiceTypeMismatchDiagnostics(context, ScopedFqn);
        RegisterServiceTypeMismatchDiagnostics(context, SingletonFqn);
        RegisterServiceTypeMismatchDiagnostics(context, TransientFqn);
        RegisterServiceTypeMismatchDiagnostics(context, TryScopedFqn);
        RegisterServiceTypeMismatchDiagnostics(context, TrySingletonFqn);
        RegisterServiceTypeMismatchDiagnostics(context, TryTransientFqn);
        RegisterDecoratorServiceTypeMismatchDiagnostics(context, DecorateScopedFqn);
        RegisterDecoratorServiceTypeMismatchDiagnostics(context, DecorateSingletonFqn);
        RegisterDecoratorServiceTypeMismatchDiagnostics(context, DecorateTransientFqn);
        RegisterDecoratorOrderCollisionDiagnostics(context);
        RegisterOpenGenericDecoratorTargetDiagnostics(context, DecorateScopedFqn);
        RegisterOpenGenericDecoratorTargetDiagnostics(context, DecorateSingletonFqn);
        RegisterOpenGenericDecoratorTargetDiagnostics(context, DecorateTransientFqn);

        // ── Hosted service pipeline ────────────────────────────────────────────
        var hostedServices = CollectHostedServices(context);

        // ── Decorator pipelines ────────────────────────────────────────────────
        var decoScoped    = CollectDecorators(context, DecorateScopedFqn,    "Scoped");
        var decoSingleton = CollectDecorators(context, DecorateSingletonFqn, "Singleton");
        var decoTransient = CollectDecorators(context, DecorateTransientFqn, "Transient");

        // ── Factory pipeline ───────────────────────────────────────────────────
        var factories = CollectFactories(context);

        // ── AutoWireOptions assembly attribute ────────────────────────────────
        var methodName = context.CompilationProvider.Select(static (compilation, _) =>
        {
            var attr = compilation.Assembly.GetAttributes()
                .FirstOrDefault(static a => a.AttributeClass?.ToDisplayString() == OptionsFqn);
            if (attr is null) return DefaultMethodName;
            foreach (var na in attr.NamedArguments)
                if (na.Key == "MethodName" && na.Value.Value is string s && s.Length > 0)
                    return s;
            return DefaultMethodName;
        });

        // ── AW006: transient IDisposable diagnostics ──────────────────────────
        RegisterTransientDisposableDiagnostics(context, TransientFqn);
        RegisterTransientDisposableDiagnostics(context, TryTransientFqn);

        // ── AW007: no-interface diagnostics ───────────────────────────────────
        RegisterNoInterfaceDiagnostics(context, ScopedFqn);
        RegisterNoInterfaceDiagnostics(context, SingletonFqn);
        RegisterNoInterfaceDiagnostics(context, TransientFqn);
        RegisterNoInterfaceDiagnostics(context, TryScopedFqn);
        RegisterNoInterfaceDiagnostics(context, TrySingletonFqn);
        RegisterNoInterfaceDiagnostics(context, TryTransientFqn);

        // ── AW008: dangerous singleton dependencies ────────────────────────────
        RegisterDangerousSingletonDependencyDiagnostics(context, SingletonFqn);
        RegisterDangerousSingletonDependencyDiagnostics(context, TrySingletonFqn);

        // ── Convention scan pipeline ───────────────────────────────────────────
        var scannedRegs = CollectScanRegistrations(context);
        var referencedAssemblyRegs = CollectReferencedAssemblyRegistrations(context);

        // ── AW004: captive dependency detection ───────────────────────────────
        RegisterCaptiveDependencyDiagnostics(context);
        RegisterAmbiguousScanDiagnostics(context);
        RegisterInvalidScanAssemblyDiagnostics(context);
        RegisterEmptyScanAssemblyDiagnostics(context);

        // ── AW009: Scoped in HostedService diagnostics ────────────────────────
        RegisterScopedInHostedServiceDiagnostics(context);
        RegisterDuplicateInterceptorTargetDiagnostics(context);
        RegisterEmptyInterceptorInterfaceDiagnostics(context);
        RegisterMissingRegistrationDiagnostics(context);
        RegisterCircularDependencyDiagnostics(context);
        RegisterUnusedRegistrationDiagnostics(context);
        RegisterManualRegistrationMigrationDiagnostics(context);
        RegisterUnmatchedOpenDecoratorDiagnostics(context);
        RegisterScrutorMigrationDiagnostics(context);
        RegisterDependencyGraphExport(context);

        // ── Options pipeline ───────────────────────────────────────────────────
        var optionsRegs = CollectOptions(context);

        // ── HttpClient pipeline ────────────────────────────────────────────────
        var httpClients = CollectHttpClients(context);

        // ── Validator pipeline ─────────────────────────────────────────────────
        var validators = CollectValidators(context);

        // ── Interceptor pipeline ───────────────────────────────────────────────
        var interceptors = CollectInterceptors(context);

        // ── Endpoint pipeline ──────────────────────────────────────────────────
        var endpoints = CollectEndpoints(context);
        RegisterEndpointsGeneration(context, endpoints);

        // ── ConfigKey runtime-lifetime support: only wired up when the compilation actually
        //    references Microsoft.Extensions.Configuration.Abstractions, so consumers without it
        //    keep the original AddAutoWireServices(string?) signature. ─────────────────────────
        var hasConfigurationType = context.CompilationProvider.Select(static (compilation, _) =>
            compilation.GetTypeByMetadataName("Microsoft.Extensions.Configuration.IConfiguration") is not null);

        // ── Combine all registrations + generate ──────────────────────────────
        var all = scoped.Collect()
            .Combine(singleton.Collect())
            .Combine(transient.Collect())
            .Combine(tryScoped.Collect())
            .Combine(trySingleton.Collect())
            .Combine(tryTransient.Collect())
            .Combine(decoScoped.Collect())
            .Combine(decoSingleton.Collect())
            .Combine(decoTransient.Collect())
            .Combine(hostedServices.Collect())
            .Combine(scannedRegs.Collect())
            .Combine(referencedAssemblyRegs.Collect())
            .Combine(factories.Collect())
            .Combine(optionsRegs.Collect())
            .Combine(httpClients.Collect())
            .Combine(validators.Collect())
            .Combine(interceptors.Collect())
            .Combine(methodName);

        var allWithConfig = all.Combine(hasConfigurationType);

        context.RegisterSourceOutput(allWithConfig, static (ctx, wrapped) =>
        {
            var (combined, hasConfig) = wrapped;
            var (((((((((((((((((s, si), t), ts), tsi), tt), ds), dsi), dt), hs), sr), rsr), f), opts), hc), val), intc), name) = combined;
            var registrations = s.AddRange(si).AddRange(t).AddRange(ts).AddRange(tsi).AddRange(tt).AddRange(sr).AddRange(rsr);
            var decorators    = ds.AddRange(dsi).AddRange(dt);
            if (registrations.IsEmpty && decorators.IsEmpty && hs.IsEmpty && f.IsEmpty && opts.IsEmpty && hc.IsEmpty && val.IsEmpty && intc.IsEmpty) return;

            ReportDuplicateServiceDiagnostics(ctx, registrations);
            ReportRuntimeConditionDiagnostics(ctx, registrations, hasConfig);
            ReportConditionalPolicyDiagnostics(ctx, registrations);

            ctx.AddSource(
                "AutoWireServiceCollectionExtensions.g.cs",
                SourceText.From(GenerateSource(registrations, decorators, hs, f, opts, hc, val, intc, name, hasConfig), Encoding.UTF8));

            ctx.AddSource(
                "AutoWireRegistrationSummary.g.cs",
                SourceText.From(GenerateSummary(registrations, decorators, hs, f, hc), Encoding.UTF8));
        });
    }

    // ── AW001 helper ──────────────────────────────────────────────────────────

    private static void RegisterAbstractDiagnostics(
        IncrementalGeneratorInitializationContext context,
        string attributeFqn,
        string attributeName)
    {
        var abstracts = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                attributeFqn,
                predicate: static (node, _) => node is ClassDeclarationSyntax,
                transform: (ctx, _) =>
                {
                    if (ctx.TargetSymbol is not INamedTypeSymbol { IsAbstract: true } sym) return null;
                    var loc = sym.Locations.Length > 0 ? sym.Locations[0] : Location.None;
                    return new DiagnosticInfo("AW001", loc, new[] { sym.Name, attributeName });
                })
            .Where(static d => d is not null)
            .Select(static (d, _) => d!);

        context.RegisterSourceOutput(abstracts, static (ctx, d) =>
            ctx.ReportDiagnostic(d.Create(AW001AbstractClass)));
    }

    // ── AW003 helper ──────────────────────────────────────────────────────────

    private static void RegisterServiceTypeMismatchDiagnostics(
        IncrementalGeneratorInitializationContext context,
        string attributeFqn)
    {
        var mismatches = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                attributeFqn,
                predicate: static (node, _) => node is ClassDeclarationSyntax,
                transform: static (ctx, _) =>
                {
                    if (ctx.TargetSymbol is not INamedTypeSymbol classSymbol) return null;

                    foreach (var attr in ctx.Attributes)
                    {
                        if (attr.ConstructorArguments.Length == 0) continue;

                        // Collect all service types from this attribute (single or multi-type constructor)
                        var serviceTypesToCheck = new List<ITypeSymbol>();
                        if (attr.ConstructorArguments[0].Value is ITypeSymbol singleSt)
                            serviceTypesToCheck.Add(singleSt);
                        if (attr.ConstructorArguments.Length >= 2 && attr.ConstructorArguments[1].Value is ITypeSymbol st2)
                            serviceTypesToCheck.Add(st2);
                        if (attr.ConstructorArguments.Length >= 3 && attr.ConstructorArguments[2].Kind == TypedConstantKind.Array)
                            foreach (var item in attr.ConstructorArguments[2].Values)
                                if (item.Value is ITypeSymbol tx) serviceTypesToCheck.Add(tx);

                        foreach (var serviceType in serviceTypesToCheck)
                        {
                            if (!ImplementsServiceType(classSymbol, serviceType))
                            {
                                var loc = classSymbol.Locations.Length > 0 ? classSymbol.Locations[0] : Location.None;
                                return new DiagnosticInfo("AW003", loc,
                                    new[] { classSymbol.Name, serviceType.ToDisplayString() });
                            }
                        }
                    }
                    return null;
                })
            .Where(static d => d is not null)
            .Select(static (d, _) => d!);

        context.RegisterSourceOutput(mismatches, static (ctx, d) =>
            ctx.ReportDiagnostic(d.Create(AW003ServiceTypeMismatch)));
    }

    // ── AW012 helper ──────────────────────────────────────────────────────────

    private static void RegisterDecoratorServiceTypeMismatchDiagnostics(
        IncrementalGeneratorInitializationContext context,
        string attributeFqn)
    {
        var mismatches = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                attributeFqn,
                predicate: static (node, _) => node is ClassDeclarationSyntax,
                transform: static (ctx, _) =>
                {
                    if (ctx.TargetSymbol is not INamedTypeSymbol classSymbol) return null;

                    foreach (var attr in ctx.Attributes)
                    {
                        if (attr.ConstructorArguments.Length == 0) continue;
                        if (attr.ConstructorArguments[0].Value is not ITypeSymbol serviceType) continue;

                        if (!ImplementsServiceType(classSymbol, serviceType))
                        {
                            var loc = classSymbol.Locations.Length > 0 ? classSymbol.Locations[0] : Location.None;
                            return new DiagnosticInfo("AW012", loc,
                                new[] { classSymbol.Name, serviceType.ToDisplayString() });
                        }
                    }

                    return null;
                })
            .Where(static d => d is not null)
            .Select(static (d, _) => d!);

        context.RegisterSourceOutput(mismatches, static (ctx, d) =>
            ctx.ReportDiagnostic(d.Create(AW012DecoratorServiceTypeMismatch)));
    }

    private static void RegisterOpenGenericDecoratorTargetDiagnostics(
        IncrementalGeneratorInitializationContext context,
        string attributeFqn)
    {
        var diagnostics = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                attributeFqn,
                predicate: static (node, _) => node is ClassDeclarationSyntax,
                transform: static (ctx, _) =>
                {
                    if (ctx.TargetSymbol is not INamedTypeSymbol classSymbol) return null;

                    foreach (var attr in ctx.Attributes)
                    {
                        if (attr.ConstructorArguments.Length == 0) continue;
                        if (attr.ConstructorArguments[0].Value is not ITypeSymbol serviceType) continue;
                        if (!IsOpenGenericDecoratorTarget(serviceType)) continue;
                        if (TryGetOpenGenericDecoratorMap(classSymbol, serviceType, out var decoratorMap)) continue;

                        var loc = classSymbol.Locations.Length > 0 ? classSymbol.Locations[0] : Location.None;
                        return new DiagnosticInfo("AW021", loc, new[] { classSymbol.Name, serviceType.ToDisplayString() });
                    }

                    return null;
                })
            .Where(static d => d is not null)
            .Select(static (d, _) => d!);

        context.RegisterSourceOutput(diagnostics, static (ctx, d) =>
            ctx.ReportDiagnostic(d.Create(AW021OpenGenericDecoratorTarget)));
    }

    private static bool IsOpenGenericDecoratorTarget(ITypeSymbol serviceType)
    {
        if (serviceType is not INamedTypeSymbol named)
            return false;

        if (named.IsUnboundGenericType)
            return true;

        return named.IsGenericType && named.TypeArguments.Any(static arg => arg is ITypeParameterSymbol);
    }

    private static void RegisterDecoratorOrderCollisionDiagnostics(
        IncrementalGeneratorInitializationContext context)
    {
        var collisions = context.CompilationProvider
            .Select(static (compilation, _) => FindDecoratorOrderCollisions(compilation))
            .SelectMany(static (arr, _) => arr);

        context.RegisterSourceOutput(collisions, static (ctx, d) =>
            ctx.ReportDiagnostic(d.Create(AW020DecoratorOrderCollision)));
    }

    private static ImmutableArray<DiagnosticInfo> FindDecoratorOrderCollisions(Compilation compilation)
    {
        var seen = new Dictionary<string, (string DecoratorType, Location Location)>(StringComparer.Ordinal);
        var diagnostics = ImmutableArray.CreateBuilder<DiagnosticInfo>();

        foreach (var type in GetAllNamedTypesInNamespace(compilation.Assembly.GlobalNamespace))
        {
            if (type.IsAbstract) continue;

            foreach (var attr in type.GetAttributes())
            {
                var attrFqn = attr.AttributeClass?.ToDisplayString();
                if (attrFqn is not (DecorateScopedFqn or DecorateSingletonFqn or DecorateTransientFqn))
                    continue;

                if (attr.ConstructorArguments.Length == 0) continue;
                if (attr.ConstructorArguments[0].Value is not ITypeSymbol serviceType) continue;

                var order = 0;
                foreach (var namedArg in attr.NamedArguments)
                    if (namedArg.Key == "Order" && namedArg.Value.Value is int o)
                        order = o;

                var lifetime = attrFqn switch
                {
                    DecorateScopedFqn => "Scoped",
                    DecorateSingletonFqn => "Singleton",
                    DecorateTransientFqn => "Transient",
                    _ => string.Empty
                };

                var service = ToFullyQualified(serviceType);
                var key = $"{lifetime}|{service}|{order}";
                var currentLocation = type.Locations.Length > 0 ? type.Locations[0] : Location.None;
                var currentDecorator = type.Name;

                if (!seen.TryGetValue(key, out var first))
                {
                    seen[key] = (currentDecorator, currentLocation);
                    continue;
                }

                diagnostics.Add(new DiagnosticInfo(
                    "AW020",
                    currentLocation,
                    new[] { first.DecoratorType, currentDecorator, serviceType.ToDisplayString(), lifetime, order.ToString() }));
            }
        }

        return diagnostics.ToImmutable();
    }

    // ── AW004 helper ──────────────────────────────────────────────────────────

    private static void RegisterCaptiveDependencyDiagnostics(
        IncrementalGeneratorInitializationContext context)
    {
        var captive = context.CompilationProvider
            .Select(static (compilation, _) => FindCaptiveDependencies(compilation))
            .SelectMany(static (arr, _) => arr);

        context.RegisterSourceOutput(captive, static (ctx, d) =>
            ctx.ReportDiagnostic(d.Create(AW004CaptiveDependency)));
    }

    private static ImmutableArray<DiagnosticInfo> FindCaptiveDependencies(Compilation compilation)
    {
        // Step 1: collect all service FQNs that are registered as Scoped (via [Scoped] or [TryScoped])
        var scopedFqns = new HashSet<string>(StringComparer.Ordinal);
        foreach (var type in GetAllNamedTypesInNamespace(compilation.Assembly.GlobalNamespace))
        {
            if (type.IsAbstract) continue;
            if (!TypeHasAutoWireAttribute(type, ScopedFqn) &&
                !TypeHasAutoWireAttribute(type, TryScopedFqn)) continue;

            // All non-system interfaces the class implements are potential scoped service types
            foreach (var iface in type.AllInterfaces)
            {
                var ns = iface.ContainingNamespace?.ToDisplayString() ?? string.Empty;
                if (IsSystemNamespace(ns)) continue;
                scopedFqns.Add(iface.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
                // Also add the open-generic original definition so IRepo<Order> matches IRepo<>
                if (iface.IsGenericType)
                    scopedFqns.Add(iface.OriginalDefinition.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
            }
            // Include the concrete type itself
            scopedFqns.Add(type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
        }

        if (scopedFqns.Count == 0) return ImmutableArray<DiagnosticInfo>.Empty;

        // Step 2: for each Singleton, check constructor parameters against scoped set
        var results = ImmutableArray.CreateBuilder<DiagnosticInfo>();
        foreach (var type in GetAllNamedTypesInNamespace(compilation.Assembly.GlobalNamespace))
        {
            if (type.IsAbstract) continue;
            if (!TypeHasAutoWireAttribute(type, SingletonFqn) &&
                !TypeHasAutoWireAttribute(type, TrySingletonFqn)) continue;

            foreach (var ctor in type.InstanceConstructors)
            {
                if (ctor.DeclaredAccessibility == Accessibility.Private) continue;

                foreach (var param in ctor.Parameters)
                {
                    if (param.Type is not INamedTypeSymbol paramType) continue;

                    var fqn = paramType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                    if (!scopedFqns.Contains(fqn)) continue;

                    var loc = param.Locations.Length > 0
                        ? param.Locations[0]
                        : (type.Locations.Length > 0 ? type.Locations[0] : Location.None);

                    results.Add(new DiagnosticInfo("AW004", loc,
                        new[] { type.Name, paramType.Name }));
                }
            }
        }

        return results.ToImmutable();
    }

    // ── AW005 helper ──────────────────────────────────────────────────────────

    private static void RegisterAmbiguousScanDiagnostics(
        IncrementalGeneratorInitializationContext context)
    {
        var ambiguous = context.CompilationProvider
            .Select(static (compilation, _) => FindAmbiguousScans(compilation))
            .SelectMany(static (arr, _) => arr);

        context.RegisterSourceOutput(ambiguous, static (ctx, d) =>
            ctx.ReportDiagnostic(d.Create(AW005AmbiguousScan)));
    }

    private static ImmutableArray<DiagnosticInfo> FindAmbiguousScans(Compilation compilation)
    {
        var scanConfigs = new List<(string Namespace, bool IncludeSubNs)>();
        foreach (var attr in compilation.Assembly.GetAttributes())
        {
            if (attr.AttributeClass?.ToDisplayString() != AutoWireScanFqn) continue;
            if (attr.ConstructorArguments.Length == 0) continue;
            if (attr.ConstructorArguments[0].Value is not string ns || string.IsNullOrEmpty(ns)) continue;

            var includeSubNs = true;
            foreach (var na in attr.NamedArguments)
                if (na.Key == "IncludeSubNamespaces" && na.Value.Value is bool b)
                    includeSubNs = b;

            scanConfigs.Add((ns, includeSubNs));
        }

        if (scanConfigs.Count < 2) return ImmutableArray<DiagnosticInfo>.Empty;

        var results = ImmutableArray.CreateBuilder<DiagnosticInfo>();
        foreach (var type in GetAllNamedTypesInNamespace(compilation.Assembly.GlobalNamespace))
        {
            if (type.IsAbstract) continue;
            if (TypeHasAutoWireAttribute(type, AutoWireExcludeFqn)) continue;
            if (HasAnyRegistrationAttribute(type)) continue;

            var typeNs = type.ContainingNamespace?.ToDisplayString() ?? string.Empty;
            var matchCount = 0;
            foreach (var (scanNs, includeSubNs) in scanConfigs)
            {
                var matches = includeSubNs
                    ? typeNs == scanNs || typeNs.StartsWith(scanNs + ".", StringComparison.Ordinal)
                    : typeNs == scanNs;
                if (matches) matchCount++;
            }

            if (matchCount < 2) continue;

            var loc = type.Locations.Length > 0 ? type.Locations[0] : Location.None;
            results.Add(new DiagnosticInfo("AW005", loc, new[] { type.Name }));
        }

        return results.ToImmutable();
    }

    private static void RegisterInvalidScanAssemblyDiagnostics(
        IncrementalGeneratorInitializationContext context)
    {
        var invalid = context.CompilationProvider
            .Select(static (compilation, _) => FindInvalidScanAssemblyDiagnostics(compilation))
            .SelectMany(static (arr, _) => arr);

        context.RegisterSourceOutput(invalid, static (ctx, d) =>
            ctx.ReportDiagnostic(d.Create(AW014InvalidScanAssembly)));
    }

    private static ImmutableArray<DiagnosticInfo> FindInvalidScanAssemblyDiagnostics(Compilation compilation)
    {
        var results = ImmutableArray.CreateBuilder<DiagnosticInfo>();
        foreach (var config in GetScanAssemblyConfigs(compilation))
        {
            if (config.IsValid) continue;
            results.Add(new DiagnosticInfo("AW014", config.Location, new[] { config.MarkerTypeDisplay }));
        }

        return results.ToImmutable();
    }

    private static void RegisterEmptyScanAssemblyDiagnostics(
        IncrementalGeneratorInitializationContext context)
    {
        var empty = context.CompilationProvider
            .Select(static (compilation, _) => FindEmptyScanAssemblyDiagnostics(compilation))
            .SelectMany(static (arr, _) => arr);

        context.RegisterSourceOutput(empty, static (ctx, d) =>
            ctx.ReportDiagnostic(d.Create(AW015EmptyScanAssembly)));
    }

    private static ImmutableArray<DiagnosticInfo> FindEmptyScanAssemblyDiagnostics(Compilation compilation)
    {
        var results = ImmutableArray.CreateBuilder<DiagnosticInfo>();
        foreach (var config in GetScanAssemblyConfigs(compilation))
        {
            if (!config.IsValid || config.AssemblySymbol is null) continue;

            var foundAny = GetAllNamedTypesInNamespace(config.AssemblySymbol.GlobalNamespace)
                .Where(static type => IsPubliclyVisible(type) && !type.IsAbstract)
                .OrderBy(static type => GetTypeSortKey(type), StringComparer.Ordinal)
                .Any(HasScannableRegistrationAttributes);

            if (!foundAny)
                results.Add(new DiagnosticInfo("AW015", config.Location, new[] { config.AssemblySymbol.Name }));
        }

        return results.ToImmutable();
    }

    // ── AW006 helper ──────────────────────────────────────────────────────────

    private static void RegisterTransientDisposableDiagnostics(
        IncrementalGeneratorInitializationContext context,
        string attributeFqn)
    {
        var disposables = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                attributeFqn,
                predicate: static (node, _) => node is ClassDeclarationSyntax,
                transform: static (ctx, _) =>
                {
                    if (ctx.TargetSymbol is not INamedTypeSymbol { IsAbstract: false } sym) return null;
                    foreach (var iface in sym.AllInterfaces)
                    {
                        var fqn = iface.ToDisplayString();
                        if (fqn is "System.IDisposable" or "System.IAsyncDisposable")
                        {
                            var loc = sym.Locations.Length > 0 ? sym.Locations[0] : Location.None;
                            return new DiagnosticInfo("AW006", loc, new[] { sym.Name, iface.Name });
                        }
                    }
                    return null;
                })
            .Where(static d => d is not null)
            .Select(static (d, _) => d!);

        context.RegisterSourceOutput(disposables, static (ctx, d) =>
            ctx.ReportDiagnostic(d.Create(AW006TransientDisposable)));
    }

    // ── AW007 helper ──────────────────────────────────────────────────────────

    private static void RegisterNoInterfaceDiagnostics(
        IncrementalGeneratorInitializationContext context,
        string attributeFqn)
    {
        var noInterface = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                attributeFqn,
                predicate: static (node, _) => node is ClassDeclarationSyntax,
                transform: static (ctx, _) =>
                {
                    if (ctx.TargetSymbol is not INamedTypeSymbol { IsAbstract: false } sym) return null;

                    // Check if explicit ServiceType is set — if so, no warning needed
                    foreach (var attr in sym.GetAttributes())
                    {
                        foreach (var na in attr.NamedArguments)
                            if (na.Key == "ServiceType" && na.Value.Value != null) return null;
                    }

                    // Check if the class has any non-system interfaces
                    foreach (var iface in sym.AllInterfaces)
                    {
                        var ns = iface.ContainingNamespace?.ToDisplayString() ?? string.Empty;
                        if (!ns.StartsWith("System", StringComparison.Ordinal) &&
                            !ns.StartsWith("Microsoft", StringComparison.Ordinal))
                            return null;
                    }

                    var loc = sym.Locations.Length > 0 ? sym.Locations[0] : Location.None;
                    return new DiagnosticInfo("AW007", loc, new[] { sym.Name });
                })
            .Where(static d => d is not null)
            .Select(static (d, _) => d!);

        context.RegisterSourceOutput(noInterface, static (ctx, d) =>
            ctx.ReportDiagnostic(d.Create(AW007NoInterface)));
    }

    // ── AW008 helper ──────────────────────────────────────────────────────────

    private static void RegisterDangerousSingletonDependencyDiagnostics(
        IncrementalGeneratorInitializationContext context,
        string attributeFqn)
    {
        var dangerous = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                attributeFqn,
                predicate: static (node, _) => node is ClassDeclarationSyntax,
                transform: static (ctx, _) =>
                {
                    if (ctx.TargetSymbol is not INamedTypeSymbol { IsAbstract: false } sym) return null;

                    // Scan all constructors for dangerous parameter types
                    foreach (var ctor in sym.Constructors)
                    {
                        if (ctor.IsStatic || ctor.DeclaredAccessibility == Accessibility.Private) continue;
                        foreach (var param in ctor.Parameters)
                        {
                            var paramType = param.Type;
                            if (IsDangerousSingletonDependency(paramType))
                            {
                                var loc = sym.Locations.Length > 0 ? sym.Locations[0] : Location.None;
                                return new DiagnosticInfo("AW008", loc, new[] { sym.Name, paramType.Name });
                            }
                        }
                    }
                    return null;
                })
            .Where(static d => d is not null)
            .Select(static (d, _) => d!);

        context.RegisterSourceOutput(dangerous, static (ctx, d) =>
            ctx.ReportDiagnostic(d.Create(AW008DangerousSingletonDependency)));
    }

    private static bool IsDangerousSingletonDependency(ITypeSymbol type)
    {
        var fqn = type.ToDisplayString();

        // IHttpContextAccessor — exposes per-request state, always null outside a request
        if (fqn == "Microsoft.AspNetCore.Http.IHttpContextAccessor") return true;

        // DbContext and any class that inherits from it (EF Core unit-of-work — not thread-safe as singleton)
        var current = type;
        while (current is not null)
        {
            if (current.ToDisplayString() == "Microsoft.EntityFrameworkCore.DbContext") return true;
            current = (current as INamedTypeSymbol)?.BaseType;
        }

        return false;
    }

    // ── AW009 helper ──────────────────────────────────────────────────────────

    private static void RegisterScopedInHostedServiceDiagnostics(
        IncrementalGeneratorInitializationContext context)
    {
        var issues = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                HostedServiceFqn,
                predicate: static (node, _) => node is ClassDeclarationSyntax,
                transform: static (ctx, _) =>
                {
                    if (ctx.TargetSymbol is not INamedTypeSymbol { IsAbstract: false } sym) return null;

                    var compilation = ctx.SemanticModel.Compilation;
                    var scopedAttributes = new HashSet<string> { "AutoWire.ScopedAttribute", "AutoWire.TryScopedAttribute" };

                    // Build a quick set of Scoped-registered type FQNs from the compilation
                    var scopedTypes = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var tree in compilation.SyntaxTrees)
                    {
                        var model = compilation.GetSemanticModel(tree);
                        foreach (var node in tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>())
                        {
                            if (model.GetDeclaredSymbol(node) is not INamedTypeSymbol typeSymbol) continue;
                            foreach (var attr in typeSymbol.GetAttributes())
                            {
                                var attrFqn = attr.AttributeClass?.ToDisplayString();
                                if (attrFqn is not null && scopedAttributes.Contains(attrFqn))
                                {
                                    // Register all service types this scoped class would expose
                                    foreach (var iface in typeSymbol.AllInterfaces)
                                        scopedTypes.Add(iface.ToDisplayString());
                                    scopedTypes.Add(typeSymbol.ToDisplayString());
                                    break;
                                }
                            }
                        }
                    }

                    foreach (var ctor in sym.Constructors)
                    {
                        if (ctor.IsStatic || ctor.DeclaredAccessibility == Accessibility.Private) continue;
                        foreach (var param in ctor.Parameters)
                        {
                            var paramFqn = param.Type.ToDisplayString();
                            if (scopedTypes.Contains(paramFqn))
                            {
                                var loc = sym.Locations.Length > 0 ? sym.Locations[0] : Location.None;
                                return new DiagnosticInfo("AW009", loc, new[] { sym.Name, param.Type.Name });
                            }
                        }
                    }
                    return null;
                })
            .Where(static d => d is not null)
            .Select(static (d, _) => d!);

        context.RegisterSourceOutput(issues, static (ctx, d) =>
            ctx.ReportDiagnostic(d.Create(AW009ScopedInHostedService)));
    }

    // ── AW010 helper ──────────────────────────────────────────────────────────

    private static void RegisterDuplicateInterceptorTargetDiagnostics(
        IncrementalGeneratorInitializationContext context)
    {
        var issues = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                InterceptorFqn,
                predicate: static (node, _) => node is ClassDeclarationSyntax,
                transform: static (ctx, _) =>
                {
                    if (ctx.TargetSymbol is not INamedTypeSymbol sym) return null;

                    // Collect all service types targeted by [Interceptor] on this class
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var attr in ctx.Attributes)
                    {
                        if (attr.ConstructorArguments.Length == 0) continue;
                        if (attr.ConstructorArguments[0].Value is not ITypeSymbol serviceType) continue;
                        var fqn = serviceType.ToDisplayString();
                        if (!seen.Add(fqn))
                        {
                            var loc = sym.Locations.Length > 0 ? sym.Locations[0] : Location.None;
                            return new DiagnosticInfo("AW010", loc, new[] { sym.Name, serviceType.Name });
                        }
                    }
                    return null;
                })
            .Where(static d => d is not null)
            .Select(static (d, _) => d!);

        context.RegisterSourceOutput(issues, static (ctx, d) =>
            ctx.ReportDiagnostic(d.Create(AW010DuplicateInterceptorTarget)));
    }

    // ── AW011 helper ──────────────────────────────────────────────────────────

    private static void RegisterEmptyInterceptorInterfaceDiagnostics(
        IncrementalGeneratorInitializationContext context)
    {
        var issues = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                InterceptorFqn,
                predicate: static (node, _) => node is ClassDeclarationSyntax,
                transform: static (ctx, _) =>
                {
                    if (ctx.TargetSymbol is not INamedTypeSymbol interceptorSymbol) return null;

                    foreach (var attr in ctx.Attributes)
                    {
                        if (attr.ConstructorArguments.Length == 0) continue;
                        if (attr.ConstructorArguments[0].Value is not INamedTypeSymbol serviceType) continue;

                        // Check if there are any interceptable methods
                        var hasInterceptable = false;
                        foreach (var member in serviceType.GetMembers().OfType<IMethodSymbol>())
                        {
                            if (member.IsStatic || member.MethodKind != MethodKind.Ordinary) continue;
                            if (member.IsGenericMethod) continue;
                            var hasRefOut = false;
                            foreach (var p in member.Parameters)
                                if (p.RefKind != RefKind.None) { hasRefOut = true; break; }
                            if (!hasRefOut) { hasInterceptable = true; break; }
                        }

                        if (!hasInterceptable)
                        {
                            var loc = interceptorSymbol.Locations.Length > 0 ? interceptorSymbol.Locations[0] : Location.None;
                            return new DiagnosticInfo("AW011", loc, new[] { serviceType.Name, interceptorSymbol.Name });
                        }
                    }
                    return null;
                })
            .Where(static d => d is not null)
            .Select(static (d, _) => d!);

        context.RegisterSourceOutput(issues, static (ctx, d) =>
            ctx.ReportDiagnostic(d.Create(AW011EmptyInterceptorInterface)));
    }

    // ── AW027 helper ──────────────────────────────────────────────────────────

    private static void RegisterUnmatchedOpenDecoratorDiagnostics(
        IncrementalGeneratorInitializationContext context)
    {
        var unmatched = context.CompilationProvider
            .Select(static (compilation, _) => FindUnmatchedOpenDecorators(compilation))
            .SelectMany(static (arr, _) => arr);

        context.RegisterSourceOutput(unmatched, static (ctx, d) =>
            ctx.ReportDiagnostic(d.Create(AW027OpenDecoratorMatchesNothing)));
    }

    private static ImmutableArray<DiagnosticInfo> FindUnmatchedOpenDecorators(Compilation compilation)
    {
        var graph = BuildRegistrationGraphContext(compilation);
        var results = ImmutableArray.CreateBuilder<DiagnosticInfo>();

        foreach (var type in GetAllNamedTypesInNamespace(compilation.Assembly.GlobalNamespace))
        {
            if (type.IsAbstract) continue;

            foreach (var attr in type.GetAttributes())
            {
                var lifetime = attr.AttributeClass?.ToDisplayString() switch
                {
                    DecorateScopedFqn => "Scoped",
                    DecorateSingletonFqn => "Singleton",
                    DecorateTransientFqn => "Transient",
                    _ => null
                };
                if (lifetime is null) continue;
                if (attr.ConstructorArguments.Length == 0) continue;
                if (attr.ConstructorArguments[0].Value is not ITypeSymbol serviceType) continue;

                var info = CreateDecoratorInfo(type, serviceType, lifetime, 0);
                if (info is null || !info.IsOpenGeneric) continue;
                if (!ExpandOpenGenericDecorators(ImmutableArray.Create(info), graph.Registrations).IsEmpty) continue;

                var loc = type.Locations.Length > 0 ? type.Locations[0] : Location.None;
                results.Add(new DiagnosticInfo("AW027", loc, new[] { type.Name, info.OpenServiceDefinition!.Replace("global::", "") }));
            }
        }

        return results.ToImmutable();
    }

    // ── AW013 helper ──────────────────────────────────────────────────────────

    private static void RegisterMissingRegistrationDiagnostics(
        IncrementalGeneratorInitializationContext context)
    {
        var missing = context.CompilationProvider
            .Select(static (compilation, _) => FindMissingRegistrations(compilation))
            .SelectMany(static (arr, _) => arr);

        context.RegisterSourceOutput(missing, static (ctx, d) =>
            ctx.ReportDiagnostic(d.Create(AW013MissingRegistration)));
    }

    /// <summary>
    /// Shared context built by walking every AutoWire-related attribute in the compilation once.
    /// Reused by AW013 (missing registration), AW016 (circular dependency), AW017 (unused registration),
    /// and the Mermaid dependency graph export — all of which need the same registration/service-type graph.
    /// </summary>
    private sealed class RegistrationGraphContext
    {
        public List<RegistrationInfo> Registrations { get; } = new();
        public List<DecoratorInfo> Decorators { get; } = new();
        public HashSet<string> RegisteredServiceTypes { get; } = new(StringComparer.Ordinal);
        public HashSet<string> InspectableTypes { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> ServiceToConcreteMap { get; } = new(StringComparer.Ordinal);
    }

    private static RegistrationGraphContext BuildRegistrationGraphContext(Compilation compilation)
    {
        var ctx = new RegistrationGraphContext();

        foreach (var type in GetAllNamedTypesInNamespace(compilation.Assembly.GlobalNamespace))
        {
            if (type.IsAbstract) continue;

            var typeFqn = ToFullyQualified(type);
            foreach (var attr in type.GetAttributes())
            {
                var attrFqn = attr.AttributeClass?.ToDisplayString();
                switch (attrFqn)
                {
                    case ScopedFqn:
                        AddIfNotNull(ctx.Registrations, TransformSingle(type, attr, "Scoped", DuplicateStrategy.Add));
                        ctx.InspectableTypes.Add(typeFqn);
                        break;
                    case SingletonFqn:
                        AddIfNotNull(ctx.Registrations, TransformSingle(type, attr, "Singleton", DuplicateStrategy.Add));
                        ctx.InspectableTypes.Add(typeFqn);
                        break;
                    case TransientFqn:
                        AddIfNotNull(ctx.Registrations, TransformSingle(type, attr, "Transient", DuplicateStrategy.Add));
                        ctx.InspectableTypes.Add(typeFqn);
                        break;
                    case TryScopedFqn:
                        AddIfNotNull(ctx.Registrations, TransformSingle(type, attr, "Scoped", DuplicateStrategy.Skip));
                        ctx.InspectableTypes.Add(typeFqn);
                        break;
                    case TrySingletonFqn:
                        AddIfNotNull(ctx.Registrations, TransformSingle(type, attr, "Singleton", DuplicateStrategy.Skip));
                        ctx.InspectableTypes.Add(typeFqn);
                        break;
                    case TryTransientFqn:
                        AddIfNotNull(ctx.Registrations, TransformSingle(type, attr, "Transient", DuplicateStrategy.Skip));
                        ctx.InspectableTypes.Add(typeFqn);
                        break;
                    case DecorateScopedFqn:
                        AddDecorator(ctx.Decorators, type, attr, "Scoped");
                        ctx.InspectableTypes.Add(typeFqn);
                        break;
                    case DecorateSingletonFqn:
                        AddDecorator(ctx.Decorators, type, attr, "Singleton");
                        ctx.InspectableTypes.Add(typeFqn);
                        break;
                    case DecorateTransientFqn:
                        AddDecorator(ctx.Decorators, type, attr, "Transient");
                        ctx.InspectableTypes.Add(typeFqn);
                        break;
                    case HostedServiceFqn:
                        ctx.InspectableTypes.Add(typeFqn);
                        break;
                    case FactoryFqn:
                        AddFactoryRegistrations(ctx.RegisteredServiceTypes, ctx.InspectableTypes, type, attr);
                        break;
                    case HttpClientFqn:
                        AddHttpClientRegistrations(ctx.RegisteredServiceTypes, ctx.InspectableTypes, type, attr);
                        break;
                    case ValidateFqn:
                        AddValidatorRegistrations(ctx.RegisteredServiceTypes, ctx.InspectableTypes, type);
                        break;
                    case InterceptorFqn:
                        AddInterceptorRegistrations(ctx.RegisteredServiceTypes, ctx.InspectableTypes, type, attr);
                        break;
                }
            }
        }

        ctx.Registrations.AddRange(FindScannedRegistrations(compilation));
        foreach (var reg in ctx.Registrations)
        {
            ctx.InspectableTypes.Add(reg.ImplementationType);
            foreach (var svc in reg.ServiceTypes)
            {
                ctx.RegisteredServiceTypes.Add(svc);
                if (reg.IncludeLazy && !reg.IsOpenGeneric)
                    ctx.RegisteredServiceTypes.Add($"global::System.Lazy<{svc}>");
            }

            if (reg.IncludeSelf || reg.ServiceTypes.Contains(reg.ImplementationType))
                ctx.RegisteredServiceTypes.Add(reg.ImplementationType);
        }

        foreach (var reg in ctx.Registrations.Where(static r => r.KeyExpression is null && !r.IsOpenGeneric))
            foreach (var svc in reg.ServiceTypes)
                if (svc != reg.ImplementationType)
                    ctx.ServiceToConcreteMap[svc] = reg.ImplementationType;

        var decoratorGroups = new Dictionary<string, List<DecoratorInfo>>(StringComparer.Ordinal);
        foreach (var dec in ExpandOpenGenericDecorators(ctx.Decorators.ToImmutableArray(), ctx.Registrations))
        {
            var key = dec.Lifetime + "::" + dec.ServiceType;
            if (!decoratorGroups.TryGetValue(key, out var list))
                decoratorGroups[key] = list = new List<DecoratorInfo>();
            list.Add(dec);
        }

        foreach (var kvp in decoratorGroups)
        {
            var chain = kvp.Value.OrderBy(static d => d.Order).ThenBy(static d => d.DecoratorType).ToList();
            if (!ctx.ServiceToConcreteMap.TryGetValue(chain[0].ServiceType, out var originalConcrete))
                continue;

            ctx.RegisteredServiceTypes.Add(originalConcrete);
            for (var i = 0; i < chain.Count - 1; i++)
                ctx.RegisteredServiceTypes.Add(chain[i].DecoratorType);
        }

        return ctx;
    }

    private static ImmutableArray<DiagnosticInfo> FindMissingRegistrations(Compilation compilation)
    {
        var graph = BuildRegistrationGraphContext(compilation);

        var results = ImmutableArray.CreateBuilder<DiagnosticInfo>();
        foreach (var type in GetAllNamedTypesInNamespace(compilation.Assembly.GlobalNamespace))
        {
            if (type.IsAbstract) continue;
            if (!graph.InspectableTypes.Contains(ToFullyQualified(type))) continue;

            foreach (var ctor in type.InstanceConstructors)
            {
                if (ctor.IsStatic || ctor.DeclaredAccessibility == Accessibility.Private) continue;

                foreach (var param in ctor.Parameters)
                {
                    if (IsFrameworkProvidedType(param.Type)) continue;
                    if (param.Type is INamedTypeSymbol { IsGenericType: true } generic
                        && generic.TypeArguments.Any(static a => a.TypeKind == TypeKind.TypeParameter)) continue;
                    if (IsRegisteredWithAutoWireGraph(param.Type, graph.RegisteredServiceTypes)) continue;

                    var loc = param.Locations.Length > 0
                        ? param.Locations[0]
                        : (type.Locations.Length > 0 ? type.Locations[0] : Location.None);

                    results.Add(new DiagnosticInfo("AW013", loc, new[]
                    {
                        type.Name,
                        param.Type.ToDisplayString(),
                        GetSuggestedImplementationName(param.Type)
                    }));
                }
            }
        }

        return results.ToImmutable();
    }

    // ── AW016 helper: circular dependency detection ────────────────────────────

    private static void RegisterCircularDependencyDiagnostics(
        IncrementalGeneratorInitializationContext context)
    {
        var circular = context.CompilationProvider
            .Select(static (compilation, _) => FindCircularDependencies(compilation))
            .SelectMany(static (arr, _) => arr);

        context.RegisterSourceOutput(circular, static (ctx, d) =>
            ctx.ReportDiagnostic(d.Create(AW016CircularDependency)));
    }

    /// <summary>
    /// Builds a directed graph among AutoWire-registered concrete types, using constructor parameter
    /// types resolved to their registered concrete implementation (mirrors the decorator inner-type
    /// resolution used elsewhere in the generator), then runs DFS-with-recursion-stack cycle detection.
    /// </summary>
    private static ImmutableArray<DiagnosticInfo> FindCircularDependencies(Compilation compilation)
    {
        var graph = BuildRegistrationGraphContext(compilation);
        if (graph.Registrations.Count == 0) return ImmutableArray<DiagnosticInfo>.Empty;

        var adjacency = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var typesByFqn = new Dictionary<string, INamedTypeSymbol>(StringComparer.Ordinal);

        foreach (var type in GetAllNamedTypesInNamespace(compilation.Assembly.GlobalNamespace))
        {
            if (type.IsAbstract) continue;
            var fqn = ToFullyQualified(type);
            if (!graph.InspectableTypes.Contains(fqn)) continue;

            typesByFqn[fqn] = type;
            var deps = new List<string>();
            foreach (var ctor in type.InstanceConstructors)
            {
                if (ctor.IsStatic || ctor.DeclaredAccessibility == Accessibility.Private) continue;
                foreach (var param in ctor.Parameters)
                {
                    var pfqn = ToFullyQualified(param.Type);
                    if (graph.ServiceToConcreteMap.TryGetValue(pfqn, out var concreteImpl) && concreteImpl != fqn)
                        deps.Add(concreteImpl);
                }
            }

            if (!adjacency.TryGetValue(fqn, out var existing))
                adjacency[fqn] = deps;
            else
                existing.AddRange(deps);
        }

        var results = ImmutableArray.CreateBuilder<DiagnosticInfo>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var diagnosedNodes = new HashSet<string>(StringComparer.Ordinal);

        foreach (var start in adjacency.Keys)
        {
            if (visited.Contains(start)) continue;
            var path = new List<string>();
            var onStack = new HashSet<string>(StringComparer.Ordinal);
            DetectCycle(start, adjacency, visited, onStack, path, typesByFqn, diagnosedNodes, results);
        }

        return results.ToImmutable();
    }

    private static void DetectCycle(
        string node,
        Dictionary<string, List<string>> adjacency,
        HashSet<string> visited,
        HashSet<string> onStack,
        List<string> path,
        Dictionary<string, INamedTypeSymbol> typesByFqn,
        HashSet<string> diagnosedNodes,
        ImmutableArray<DiagnosticInfo>.Builder results)
    {
        visited.Add(node);
        onStack.Add(node);
        path.Add(node);

        if (adjacency.TryGetValue(node, out var deps))
        {
            foreach (var dep in deps)
            {
                if (onStack.Contains(dep))
                {
                    var idx = path.IndexOf(dep);
                    var cycle = path.GetRange(idx, path.Count - idx);
                    cycle.Add(dep);
                    ReportCycle(cycle, typesByFqn, diagnosedNodes, results);
                }
                else if (!visited.Contains(dep))
                {
                    DetectCycle(dep, adjacency, visited, onStack, path, typesByFqn, diagnosedNodes, results);
                }
            }
        }

        path.RemoveAt(path.Count - 1);
        onStack.Remove(node);
    }

    private static void ReportCycle(
        List<string> cycle,
        Dictionary<string, INamedTypeSymbol> typesByFqn,
        HashSet<string> diagnosedNodes,
        ImmutableArray<DiagnosticInfo>.Builder results)
    {
        var chainDisplay = string.Join(" -> ", cycle.Select(fqn =>
            typesByFqn.TryGetValue(fqn, out var t) ? t.Name : fqn));

        foreach (var fqn in cycle.Take(cycle.Count - 1))
        {
            if (!diagnosedNodes.Add(fqn)) continue;
            if (!typesByFqn.TryGetValue(fqn, out var type)) continue;

            var loc = type.Locations.Length > 0 ? type.Locations[0] : Location.None;
            results.Add(new DiagnosticInfo("AW016", loc, new[] { chainDisplay }));
        }
    }

    // ── AW017 helper: unused registration detection ────────────────────────────

    private static void RegisterUnusedRegistrationDiagnostics(
        IncrementalGeneratorInitializationContext context)
    {
        var unused = context.CompilationProvider
            .Select(static (compilation, _) => FindUnusedRegistrations(compilation))
            .SelectMany(static (arr, _) => arr);

        context.RegisterSourceOutput(unused, static (ctx, d) =>
            ctx.ReportDiagnostic(d.Create(AW017UnusedRegistration)));
    }

    private static ImmutableArray<DiagnosticInfo> FindUnusedRegistrations(Compilation compilation)
    {
        var graph = BuildRegistrationGraphContext(compilation);
        if (graph.Registrations.Count == 0) return ImmutableArray<DiagnosticInfo>.Empty;

        // Anything referenced as a constructor parameter type anywhere in the compilation is "used".
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var type in GetAllNamedTypesInNamespace(compilation.Assembly.GlobalNamespace))
        {
            foreach (var ctor in type.InstanceConstructors)
            {
                if (ctor.IsStatic) continue;
                foreach (var param in ctor.Parameters)
                    used.Add(ToFullyQualified(param.Type));
            }
        }

        // Anything passed as T to GetService<T>()/GetRequiredService<T>()/GetKeyedService<T>()/GetRequiredKeyedService<T>() is "used".
        foreach (var tree in compilation.SyntaxTrees)
        {
            var root = tree.GetRoot();
            var invocations = root.DescendantNodes().OfType<InvocationExpressionSyntax>();
            if (!invocations.Any()) continue;

            var model = compilation.GetSemanticModel(tree);
            foreach (var invocation in invocations)
            {
                var name = invocation.Expression switch
                {
                    MemberAccessExpressionSyntax m => m.Name,
                    GenericNameSyntax g => g,
                    _ => null
                };
                if (name is not GenericNameSyntax { TypeArgumentList.Arguments.Count: 1 } genericName) continue;
                var simpleName = genericName.Identifier.Text;
                if (simpleName is not ("GetService" or "GetRequiredService" or "GetKeyedService" or "GetRequiredKeyedService")) continue;

                var symbolInfo = model.GetSymbolInfo(invocation);
                if (symbolInfo.Symbol is not IMethodSymbol method || method.TypeArguments.Length != 1) continue;
                used.Add(ToFullyQualified(method.TypeArguments[0]));
            }
        }

        // Map implementation type → its (non-module, non-includeSelf, non-open-generic) registrations,
        // so we can report against the class declaration.
        var implToRegs = new Dictionary<string, List<RegistrationInfo>>(StringComparer.Ordinal);
        foreach (var reg in graph.Registrations)
        {
            if (reg.IncludeSelf || reg.Module is not null || reg.IsOpenGeneric || reg.IsScanned) continue;
            if (!implToRegs.TryGetValue(reg.ImplementationType, out var list))
                implToRegs[reg.ImplementationType] = list = new List<RegistrationInfo>();
            list.Add(reg);
        }

        if (implToRegs.Count == 0) return ImmutableArray<DiagnosticInfo>.Empty;

        var results = ImmutableArray.CreateBuilder<DiagnosticInfo>();
        var reportedServiceTypes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var type in GetAllNamedTypesInNamespace(compilation.Assembly.GlobalNamespace))
        {
            if (type.IsAbstract) continue;
            var fqn = ToFullyQualified(type);
            if (!implToRegs.TryGetValue(fqn, out var regs)) continue;

            foreach (var reg in regs)
            {
                foreach (var svc in reg.ServiceTypes)
                {
                    if (used.Contains(svc)) continue;
                    if (!reportedServiceTypes.Add(svc)) continue;

                    var loc = type.Locations.Length > 0 ? type.Locations[0] : Location.None;
                    results.Add(new DiagnosticInfo("AW017", loc, new[] { svc.Replace("global::", "") }));
                }
            }
        }

        return results.ToImmutable();
    }

    // ── AW018 helper: manual AddScoped/AddSingleton/AddTransient migration hint ───────────────

    private static void RegisterManualRegistrationMigrationDiagnostics(
        IncrementalGeneratorInitializationContext context)
    {
        var candidates = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: static (node, _) => node is InvocationExpressionSyntax,
                transform: static (ctx, _) => AnalyzeManualRegistrationInvocation(ctx))
            .Where(static d => d is not null)
            .Select(static (d, _) => d!);

        context.RegisterSourceOutput(candidates, static (ctx, d) =>
            ctx.ReportDiagnostic(d.Create(AW018ManualRegistrationCanBeMigrated)));
    }

    private static DiagnosticInfo? AnalyzeManualRegistrationInvocation(GeneratorSyntaxContext ctx)
    {
        if (ctx.Node is not InvocationExpressionSyntax invocation) return null;
        if (ctx.SemanticModel.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method) return null;
        if (method.TypeArguments.Length != 2) return null;

        var methodName = method.Name;
        var isSupported = methodName is "AddScoped" or "AddSingleton" or "AddTransient"
            or "TryAddScoped" or "TryAddSingleton" or "TryAddTransient";
        if (!isSupported) return null;

        var containingType = method.ContainingType?.ToDisplayString() ?? string.Empty;
        if (!containingType.StartsWith("Microsoft.Extensions.DependencyInjection.", StringComparison.Ordinal)) return null;

        if (method.TypeArguments[1] is not INamedTypeSymbol implType) return null;
        if (implType.TypeKind != TypeKind.Class || implType.IsAbstract) return null;
        if (implType.DeclaringSyntaxReferences.Length == 0) return null; // referenced assembly / no editable source

        var attributeName = methodName switch
        {
            "AddScoped" => "Scoped",
            "AddSingleton" => "Singleton",
            "AddTransient" => "Transient",
            "TryAddScoped" => "TryScoped",
            "TryAddSingleton" => "TrySingleton",
            "TryAddTransient" => "TryTransient",
            _ => null
        };
        if (attributeName is null) return null;

        var serviceDisplay = method.TypeArguments[0].ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        var implDisplay = implType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        var callDisplay = methodName + "<" + serviceDisplay + ", " + implDisplay + ">";
        var loc = invocation.GetLocation();
        return new DiagnosticInfo("AW018", loc, new[] { callDisplay, attributeName, serviceDisplay, implDisplay });
    }

    // ── AW026 helper: Scrutor Scan() migration hint ───────────────────────────

    private static void RegisterScrutorMigrationDiagnostics(
        IncrementalGeneratorInitializationContext context)
    {
        var candidates = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: static (node, _) => node is InvocationExpressionSyntax,
                transform: static (ctx, _) => AnalyzeScrutorScanInvocation(ctx))
            .Where(static d => d is not null)
            .Select(static (d, _) => d!);

        context.RegisterSourceOutput(candidates, static (ctx, d) =>
            ctx.ReportDiagnostic(d.Create(AW026ScrutorScanCanBeMigrated)));
    }

    private static DiagnosticInfo? AnalyzeScrutorScanInvocation(GeneratorSyntaxContext ctx)
    {
        if (ctx.Node is not InvocationExpressionSyntax invocation) return null;
        if (ctx.SemanticModel.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method) return null;
        if (!string.Equals(method.Name, "Scan", StringComparison.Ordinal)) return null;

        var assemblyName = method.ContainingAssembly?.Name ?? string.Empty;
        if (!string.Equals(assemblyName, "Scrutor", StringComparison.Ordinal)) return null;

        var containingType = method.ContainingType?.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat) ?? "Scan";
        var callDisplay = $"{containingType}.{method.Name}(...)";
        return new DiagnosticInfo("AW026", invocation.GetLocation(), new[] { callDisplay });
    }

    // ── Mermaid dependency graph export ────────────────────────────────────────

    private static void RegisterDependencyGraphExport(IncrementalGeneratorInitializationContext context)
    {
        var mermaid = context.CompilationProvider
            .Select(static (compilation, _) => BuildMermaidGraph(compilation));

        context.RegisterSourceOutput(mermaid, static (ctx, source) =>
        {
            if (source is null) return;
            ctx.AddSource("AutoWireDependencyGraph.g.cs", SourceText.From(source, Encoding.UTF8));
        });
    }

    /// <summary>
    /// Builds a Mermaid <c>graph TD</c> diagram of every AutoWire registration (as a node) and its
    /// constructor-dependency edges (reusing the same graph construction as AW016 circular-dependency
    /// detection), embedded as a <c>public const string Mermaid</c> field for documentation/tooling use.
    /// </summary>
    private static string? BuildMermaidGraph(Compilation compilation)
    {
        var graph = BuildRegistrationGraphContext(compilation);
        if (graph.Registrations.Count == 0) return null;

        var nodeIds = new Dictionary<string, string>(StringComparer.Ordinal);
        var nodeLabels = new Dictionary<string, string>(StringComparer.Ordinal);
        var edges = new List<(string From, string To)>();

        string GetNodeId(string fqn)
        {
            if (nodeIds.TryGetValue(fqn, out var id)) return id;
            id = "n" + nodeIds.Count;
            nodeIds[fqn] = id;
            nodeLabels[id] = SanitizeMermaidLabel(fqn.Replace("global::", ""));
            return id;
        }

        foreach (var type in GetAllNamedTypesInNamespace(compilation.Assembly.GlobalNamespace))
        {
            if (type.IsAbstract) continue;
            var fqn = ToFullyQualified(type);
            if (!graph.InspectableTypes.Contains(fqn)) continue;

            var fromId = GetNodeId(fqn);
            foreach (var ctor in type.InstanceConstructors)
            {
                if (ctor.IsStatic || ctor.DeclaredAccessibility == Accessibility.Private) continue;
                foreach (var param in ctor.Parameters)
                {
                    var pfqn = ToFullyQualified(param.Type);
                    if (!graph.ServiceToConcreteMap.TryGetValue(pfqn, out var concreteImpl)) continue;
                    if (concreteImpl == fqn) continue;

                    var toId = GetNodeId(concreteImpl);
                    edges.Add((fromId, toId));
                }
            }
        }

        // Ensure every registration has at least a node, even if it has no edges.
        foreach (var reg in graph.Registrations)
            GetNodeId(reg.ImplementationType);

        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated by AutoWire/>");
        sb.AppendLine("#nullable enable");
        sb.AppendLine();
        sb.AppendLine("namespace AutoWire;");
        sb.AppendLine();
        sb.AppendLine("/// <summary>Compile-time Mermaid dependency graph of all AutoWire registrations. Paste <see cref=\"Mermaid\"/> into a Mermaid renderer (e.g. https://mermaid.live) to visualize the service graph.</summary>");
        sb.AppendLine("internal static class AutoWireDependencyGraph");
        sb.AppendLine("{");
        sb.AppendLine("    /// <summary>A Mermaid <c>graph TD</c> diagram: nodes are AutoWire-registered services, edges are constructor dependencies.</summary>");
        sb.AppendLine("    public const string Mermaid = \"\"\"");
        sb.AppendLine("        graph TD");
        foreach (var kvp in nodeLabels.OrderBy(static n => n.Key, StringComparer.Ordinal))
            sb.AppendLine($"            {kvp.Key}[\"{kvp.Value}\"]");
        foreach (var (from, to) in edges.Distinct())
            sb.AppendLine($"            {from} --> {to}");
        sb.AppendLine("        \"\"\";");
        sb.AppendLine("}");
        return sb.ToString();
    }

    /// <summary>Replaces characters that are invalid inside a Mermaid node label/id (generics, dots, commas) with safe substitutes.</summary>
    private static string SanitizeMermaidLabel(string name) =>
        name.Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "'");

    // ── [Endpoint] minimal API mapping export ──────────────────────────────────

    /// <summary>
    /// Emits <c>AutoWireEndpoints.g.cs</c> with a <c>MapAutoWireEndpoints</c> extension method mapping every
    /// <c>[Endpoint]</c>-decorated class's <c>Handle</c>/<c>HandleAsync</c> method as a minimal API route.
    /// Only emitted when at least one usage exists AND the compilation references a package providing
    /// <c>Microsoft.AspNetCore.Routing.IEndpointRouteBuilder</c> (e.g. Microsoft.AspNetCore.Http.Abstractions),
    /// so consumers without ASP.NET Core referenced are unaffected.
    /// </summary>
    private static void RegisterEndpointsGeneration(
        IncrementalGeneratorInitializationContext context,
        IncrementalValuesProvider<EndpointInfo> endpoints)
    {
        var hasRoutingType = context.CompilationProvider.Select(static (compilation, _) =>
            compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Routing.IEndpointRouteBuilder") is not null);

        var combined = endpoints.Collect().Combine(hasRoutingType);

        context.RegisterSourceOutput(combined, static (ctx, tuple) =>
        {
            var (eps, hasRouting) = tuple;
            if (eps.IsEmpty || !hasRouting) return;
            ctx.AddSource("AutoWireEndpoints.g.cs", SourceText.From(GenerateEndpointsSource(eps), Encoding.UTF8));
        });
    }

    private static string GenerateEndpointsSource(ImmutableArray<EndpointInfo> endpoints)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated by AutoWire/>");
        sb.AppendLine("#nullable enable");
        sb.AppendLine();
        sb.AppendLine("namespace AutoWire;");
        sb.AppendLine();
        sb.AppendLine("/// <summary>Auto-generated minimal API endpoint mappings for classes decorated with [Endpoint]. Source-generated by AutoWire — do not edit manually.</summary>");
        sb.AppendLine("internal static class AutoWireEndpointExtensions");
        sb.AppendLine("{");
        sb.AppendLine("    /// <summary>Maps every [Endpoint]-decorated class's Handle/HandleAsync method as a minimal API route.</summary>");
        sb.AppendLine("    public static global::Microsoft.AspNetCore.Routing.IEndpointRouteBuilder MapAutoWireEndpoints(this global::Microsoft.AspNetCore.Routing.IEndpointRouteBuilder app)");
        sb.AppendLine("    {");
        foreach (var ep in endpoints
            .OrderBy(static e => e.Route, StringComparer.Ordinal)
            .ThenBy(static e => e.ClassType, StringComparer.Ordinal))
        {
            var mapMethod = ep.Method switch
            {
                "GET" => "MapGet",
                "POST" => "MapPost",
                "PUT" => "MapPut",
                "DELETE" => "MapDelete",
                "PATCH" => "MapPatch",
                _ => null
            };
            var routeLiteral = ep.Route.Replace("\"", "\\\"");
            sb.AppendLine(mapMethod is not null
                ? $"        app.{mapMethod}(\"{routeLiteral}\", {ep.ClassType}.{ep.HandlerMethodName});"
                : $"        app.MapMethods(\"{routeLiteral}\", new[] {{ \"{ep.Method}\" }}, {ep.ClassType}.{ep.HandlerMethodName});");
        }
        sb.AppendLine("        return app;");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        return sb.ToString();
    }

    private static void AddIfNotNull(List<RegistrationInfo> registrations, RegistrationInfo? registration)
    {
        if (registration is not null)
            registrations.Add(registration);
    }

    private static void AddDecorator(
        List<DecoratorInfo> decorators,
        INamedTypeSymbol classSymbol,
        AttributeData attr,
        string lifetime)
    {
        if (attr.ConstructorArguments.Length == 0) return;
        if (attr.ConstructorArguments[0].Value is not ITypeSymbol serviceType) return;

        var order = 0;
        foreach (var namedArg in attr.NamedArguments)
            if (namedArg.Key == "Order" && namedArg.Value.Value is int o)
                order = o;

        var info = CreateDecoratorInfo(classSymbol, serviceType, lifetime, order);
        if (info is not null)
            decorators.Add(info);
    }

    /// <summary>
    /// Builds a <see cref="DecoratorInfo"/>. Open-generic decorators (<c>typeof(IRepo&lt;&gt;)</c> on <c>Dec&lt;T&gt;</c>)
    /// carry their definition and type-argument map so they can be closed over each registered closed service.
    /// Returns null when an open-generic decorator cannot be mapped (reported as AW021).
    /// </summary>
    private static DecoratorInfo? CreateDecoratorInfo(
        INamedTypeSymbol classSymbol,
        ITypeSymbol serviceType,
        string lifetime,
        int order)
    {
        if (!IsOpenGenericDecoratorTarget(serviceType))
            return new DecoratorInfo(ToFullyQualified(classSymbol), ToFullyQualified(serviceType), lifetime, order);

        if (!TryGetOpenGenericDecoratorMap(classSymbol, serviceType, out var map) ||
            serviceType is not INamedTypeSymbol namedService)
            return null;

        var serviceDefinition = ToFullyQualified(namedService.OriginalDefinition.ConstructUnboundGenericType());
        var decoratorDefinition = ToFullyQualified(classSymbol.OriginalDefinition.ConstructUnboundGenericType());
        return new DecoratorInfo(
            decoratorDefinition,
            serviceDefinition,
            lifetime,
            order,
            serviceDefinition,
            string.Join(",", map));
    }

    /// <summary>
    /// Determines how the open-generic decorator's type parameters line up with the service's type arguments.
    /// Succeeds only when the decorator is generic, implements the service definition with plain type parameters,
    /// and every decorator type parameter appears in that implementation.
    /// </summary>
    private static bool TryGetOpenGenericDecoratorMap(
        INamedTypeSymbol classSymbol,
        ITypeSymbol serviceType,
        out int[] map)
    {
        map = System.Array.Empty<int>();
        if (!classSymbol.IsGenericType || serviceType is not INamedTypeSymbol namedService || !namedService.IsGenericType)
            return false;

        var definition = namedService.OriginalDefinition;
        INamedTypeSymbol? implemented = null;
        foreach (var iface in classSymbol.AllInterfaces)
            if (SymbolEqualityComparer.Default.Equals(iface.OriginalDefinition, definition)) { implemented = iface; break; }

        if (implemented is null)
        {
            for (var baseType = classSymbol.BaseType; baseType is not null; baseType = baseType.BaseType)
                if (SymbolEqualityComparer.Default.Equals(baseType.OriginalDefinition, definition)) { implemented = baseType; break; }
        }

        if (implemented is null) return false;

        var result = new int[classSymbol.TypeParameters.Length];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = -1;
            for (var j = 0; j < implemented.TypeArguments.Length; j++)
            {
                if (implemented.TypeArguments[j] is ITypeParameterSymbol tp &&
                    SymbolEqualityComparer.Default.Equals(tp, classSymbol.TypeParameters[i]))
                {
                    result[i] = j;
                    break;
                }
            }
            if (result[i] < 0) return false;
        }

        map = result;
        return true;
    }

    /// <summary>
    /// Closes open-generic decorators over every closed service registered through AutoWire that matches the
    /// decorator's service definition, so they flow through the same chain emitter as closed decorators.
    /// </summary>
    private static ImmutableArray<DecoratorInfo> ExpandOpenGenericDecorators(
        ImmutableArray<DecoratorInfo> decorators,
        IEnumerable<RegistrationInfo> registrations)
    {
        if (!decorators.Any(static d => d.IsOpenGeneric))
            return decorators;

        var closedServices = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var reg in registrations)
        {
            if (reg.KeyExpression is not null || reg.IsOpenGeneric) continue;
            foreach (var svc in reg.ServiceTypes)
                if (svc != reg.ImplementationType && seen.Add(svc))
                    closedServices.Add(svc);
        }

        var result = ImmutableArray.CreateBuilder<DecoratorInfo>();
        foreach (var dec in decorators)
        {
            if (!dec.IsOpenGeneric)
            {
                result.Add(dec);
                continue;
            }

            var serviceDefinition = dec.OpenServiceDefinition!;
            var openIndex = serviceDefinition.IndexOf('<');
            if (openIndex < 0 || dec.ArgumentMap is null) continue;

            var servicePrefix = serviceDefinition.Substring(0, openIndex + 1);
            var serviceArity = serviceDefinition.Count(static c => c == ',') + 1;
            var decoratorPrefix = dec.DecoratorType.Substring(0, dec.DecoratorType.IndexOf('<') + 1);
            var map = dec.ArgumentMap.Split(',').Select(int.Parse).ToArray();

            foreach (var closed in closedServices.OrderBy(static s => s, StringComparer.Ordinal))
            {
                if (!closed.StartsWith(servicePrefix, StringComparison.Ordinal) || !closed.EndsWith(">", StringComparison.Ordinal))
                    continue;

                var args = SplitTopLevelTypeArguments(closed.Substring(servicePrefix.Length, closed.Length - servicePrefix.Length - 1));
                if (args.Count != serviceArity || map.Any(m => m >= args.Count)) continue;

                var decoratorArgs = string.Join(", ", map.Select(m => args[m]));
                result.Add(new DecoratorInfo($"{decoratorPrefix}{decoratorArgs}>", closed, dec.Lifetime, dec.Order));
            }
        }

        return result.ToImmutable();
    }

    private static List<string> SplitTopLevelTypeArguments(string text)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '<' || c == '(' || c == '[') depth++;
            else if (c == '>' || c == ')' || c == ']') depth--;
            else if (c == ',' && depth == 0)
            {
                parts.Add(text.Substring(start, i - start).Trim());
                start = i + 1;
            }
        }
        parts.Add(text.Substring(start).Trim());
        return parts;
    }

    private static void AddFactoryRegistrations(
        HashSet<string> registeredServiceTypes,
        HashSet<string> inspectableTypes,
        INamedTypeSymbol classSymbol,
        AttributeData attr)
    {
        if (attr.ConstructorArguments.Length == 0) return;
        if (attr.ConstructorArguments[0].Value is not ITypeSymbol productType) return;

        var factoryType = ToFullyQualified(classSymbol);
        inspectableTypes.Add(factoryType);
        registeredServiceTypes.Add(factoryType);
        registeredServiceTypes.Add(ToFullyQualified(productType));
    }

    private static void AddHttpClientRegistrations(
        HashSet<string> registeredServiceTypes,
        HashSet<string> inspectableTypes,
        INamedTypeSymbol classSymbol,
        AttributeData attr)
    {
        var useFactory = false;
        foreach (var na in attr.NamedArguments)
            if (na.Key == "UseFactory" && na.Value.Value is bool uf)
                useFactory = uf;

        if (useFactory) return;

        var implementationType = ToFullyQualified(classSymbol);
        inspectableTypes.Add(implementationType);
        registeredServiceTypes.Add(implementationType);
    }

    private static void AddValidatorRegistrations(
        HashSet<string> registeredServiceTypes,
        HashSet<string> inspectableTypes,
        INamedTypeSymbol classSymbol)
    {
        var baseType = classSymbol.BaseType;
        while (baseType is not null)
        {
            var baseFqn = baseType.OriginalDefinition?.ToDisplayString();
            if (baseFqn == "FluentValidation.AbstractValidator<T>" ||
                (baseType.Name == "AbstractValidator" && baseType.IsGenericType && baseType.TypeArguments.Length == 1))
            {
                inspectableTypes.Add(ToFullyQualified(classSymbol));
                registeredServiceTypes.Add($"global::FluentValidation.IValidator<{ToFullyQualified(baseType.TypeArguments[0])}>");
                return;
            }

            baseType = baseType.BaseType;
        }
    }

    private static void AddInterceptorRegistrations(
        HashSet<string> registeredServiceTypes,
        HashSet<string> inspectableTypes,
        INamedTypeSymbol classSymbol,
        AttributeData attr)
    {
        if (attr.ConstructorArguments.Length == 0) return;
        if (attr.ConstructorArguments[0].Value is not ITypeSymbol serviceType) return;

        var interceptorType = ToFullyQualified(classSymbol);
        inspectableTypes.Add(interceptorType);
        registeredServiceTypes.Add(interceptorType);
        registeredServiceTypes.Add(ToFullyQualified(serviceType));
    }

    private static bool IsRegisteredWithAutoWireGraph(
        ITypeSymbol type,
        HashSet<string> registeredServiceTypes)
    {
        var fqn = ToFullyQualified(type);
        if (registeredServiceTypes.Contains(fqn))
            return true;

        if (type is INamedTypeSymbol namedType && namedType.IsGenericType)
        {
            var openGenericName = GetOpenGenericName((INamedTypeSymbol)namedType.OriginalDefinition);
            if (registeredServiceTypes.Contains(openGenericName))
                return true;
        }

        return false;
    }

    private static bool IsFrameworkProvidedType(ITypeSymbol type)
    {
        var fqn = type.ToDisplayString();
        if (fqn is "System.IServiceProvider" or
            "Microsoft.Extensions.DependencyInjection.IServiceScopeFactory" or
            "Microsoft.Extensions.DependencyInjection.IServiceProviderIsService" or
            "Microsoft.Extensions.DependencyInjection.IKeyedServiceProvider" or
            "Microsoft.Extensions.Configuration.IConfiguration" or
            "Microsoft.Extensions.Hosting.IHostEnvironment" or
            "Microsoft.Extensions.Hosting.IHostApplicationLifetime" or
            "Microsoft.AspNetCore.Hosting.IWebHostEnvironment" or
            "System.Net.Http.HttpClient" or
            "System.Threading.CancellationToken" or
            "Microsoft.Extensions.Http.IHttpClientFactory" or
            "Microsoft.Extensions.Logging.ILoggerFactory")
            return true;

        if (type is INamedTypeSymbol namedType && namedType.IsGenericType)
        {
            var original = namedType.OriginalDefinition.ToDisplayString();
            if (original is "Microsoft.Extensions.Logging.ILogger<TCategoryName>" or
                "Microsoft.Extensions.Options.IOptions<TOptions>" or
                "Microsoft.Extensions.Options.IOptionsSnapshot<TOptions>" or
                "Microsoft.Extensions.Options.IOptionsMonitor<TOptions>" or
                "Microsoft.Extensions.Options.IOptionsFactory<TOptions>" or
                "Microsoft.Extensions.Options.IOptionsMonitorCache<TOptions>" or
                "Microsoft.Extensions.Options.IOptionsChangeTokenSource<TOptions>" or
                "Microsoft.Extensions.Options.IConfigureOptions<TOptions>" or
                "Microsoft.Extensions.Options.IPostConfigureOptions<TOptions>" or
                "Microsoft.Extensions.Options.IValidateOptions<TOptions>" or
                "FluentValidation.IValidator<T>" or
                "System.Collections.Generic.IEnumerable<T>" or
                "System.Collections.Generic.IReadOnlyCollection<T>" or
                "System.Collections.Generic.IReadOnlyList<T>" or
                "System.Collections.Generic.ICollection<T>" or
                "System.Collections.Generic.IList<T>")
                return true;
        }

        return false;
    }

    private static string GetSuggestedImplementationName(ITypeSymbol type)
    {
        var name = type.Name;
        if (type.TypeKind == TypeKind.Interface &&
            name.Length > 1 &&
            name[0] == 'I' &&
            char.IsUpper(name[1]))
            return name.Substring(1);

        return name;
    }

    private static bool TypeHasAutoWireAttribute(INamedTypeSymbol symbol, string attributeFqn)
    {
        foreach (var attr in symbol.GetAttributes())
            if (attr.AttributeClass?.ToDisplayString() == attributeFqn)
                return true;
        return false;
    }

    private static IEnumerable<INamedTypeSymbol> GetAllNamedTypesInNamespace(INamespaceSymbol ns)
    {
        foreach (var type in ns.GetTypeMembers())
        {
            yield return type;
            foreach (var nested in GetAllNestedTypes(type))
                yield return nested;
        }
        foreach (var childNs in ns.GetNamespaceMembers())
            foreach (var type in GetAllNamedTypesInNamespace(childNs))
                yield return type;
    }

    private static IEnumerable<INamedTypeSymbol> GetAllNestedTypes(INamedTypeSymbol type)
    {
        foreach (var nested in type.GetTypeMembers())
        {
            yield return nested;
            foreach (var deep in GetAllNestedTypes(nested))
                yield return deep;
        }
    }

    // Interfaces inherited from base types in other assemblies may be non-public (e.g. MAUI internals).
    private static bool IsAccessibleFrom(INamedTypeSymbol iface, INamedTypeSymbol consumer)
    {
        if (SymbolEqualityComparer.Default.Equals(iface.ContainingAssembly, consumer.ContainingAssembly))
            return true;
        for (ISymbol? s = iface; s is not null; s = s.ContainingType)
            if (s.DeclaredAccessibility != Accessibility.Public) return false;
        return true;
    }

    private static bool ImplementsServiceType(INamedTypeSymbol classSymbol, ITypeSymbol serviceType)
    {
        // Self-registration
        if (SymbolEqualityComparer.Default.Equals(classSymbol.OriginalDefinition, serviceType.OriginalDefinition))
            return true;

        // Interface (direct or transitive, including from base classes)
        foreach (var iface in classSymbol.AllInterfaces)
            if (SymbolEqualityComparer.Default.Equals(iface.OriginalDefinition, serviceType.OriginalDefinition))
                return true;

        // Base type chain (for abstract base class registrations)
        var baseType = classSymbol.BaseType;
        while (baseType != null)
        {
            if (SymbolEqualityComparer.Default.Equals(baseType.OriginalDefinition, serviceType.OriginalDefinition))
                return true;
            baseType = baseType.BaseType;
        }

        return false;
    }

    // ── Hosted service collection ──────────────────────────────────────────────

    private static IncrementalValuesProvider<string> CollectHostedServices(
        IncrementalGeneratorInitializationContext context)
    {
        return context.SyntaxProvider
            .ForAttributeWithMetadataName(
                HostedServiceFqn,
                predicate: static (node, _) => node is ClassDeclarationSyntax,
                transform: static (ctx, _) =>
                {
                    if (ctx.TargetSymbol is not INamedTypeSymbol { IsAbstract: false } sym) return null;
                    return sym.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                })
            .Where(static s => s is not null)
            .Select(static (s, _) => s!);
    }

    // ── Convention scan collection ─────────────────────────────────────────────

    private sealed class ScanAssemblyConfig
    {
        public ScanAssemblyConfig(
            IAssemblySymbol? assemblySymbol,
            Location location,
            string markerTypeDisplay,
            bool isValid)
        {
            AssemblySymbol = assemblySymbol;
            Location = location;
            MarkerTypeDisplay = markerTypeDisplay;
            IsValid = isValid;
        }

        public IAssemblySymbol? AssemblySymbol { get; }
        public Location Location { get; }
        public string MarkerTypeDisplay { get; }
        public bool IsValid { get; }
    }

    private static IncrementalValuesProvider<RegistrationInfo> CollectReferencedAssemblyRegistrations(
        IncrementalGeneratorInitializationContext context)
    {
        return context.CompilationProvider
            .Select(static (compilation, _) => FindReferencedAssemblyRegistrations(compilation))
            .SelectMany(static (arr, _) => arr);
    }

    private static ImmutableArray<RegistrationInfo> FindReferencedAssemblyRegistrations(Compilation compilation)
    {
        var results = ImmutableArray.CreateBuilder<RegistrationInfo>();
        var seenRegistrations = new HashSet<string>(StringComparer.Ordinal);

        foreach (var config in GetScanAssemblyConfigs(compilation))
        {
            if (!config.IsValid || config.AssemblySymbol is null) continue;

            var registrations = GetAllNamedTypesInNamespace(config.AssemblySymbol.GlobalNamespace)
                .Where(static type => IsPubliclyVisible(type) && !type.IsAbstract)
                .OrderBy(static type => GetTypeSortKey(type), StringComparer.Ordinal)
                .SelectMany(static type => GetRegistrationInfosFromType(type))
                .OrderBy(static reg => reg.ImplementationType, StringComparer.Ordinal)
                .ThenBy(static reg => reg.Lifetime, StringComparer.Ordinal)
                .ThenBy(static reg => string.Join("|", reg.ServiceTypes), StringComparer.Ordinal);

            foreach (var registration in registrations)
            {
                var key = $"{registration.ImplementationType}|{registration.Lifetime}|{registration.KeyExpression}|{registration.IsOpenGeneric}|{registration.DuplicateStrategy}|{registration.IncludeSelf}|{registration.Profile}|{registration.Condition}|{registration.IncludeLazy}|{registration.Module}|{string.Join("|", registration.ServiceTypes)}";
                if (seenRegistrations.Add(key))
                    results.Add(registration);
            }
        }

        return results.ToImmutable();
    }

    private static IncrementalValuesProvider<RegistrationInfo> CollectScanRegistrations(
        IncrementalGeneratorInitializationContext context)
    {
        return context.CompilationProvider
            .Select(static (compilation, _) => FindScannedRegistrations(compilation))
            .SelectMany(static (arr, _) => arr);
    }

    private static ImmutableArray<RegistrationInfo> FindScannedRegistrations(Compilation compilation)
    {
        // Parse all [AutoWireScan] assembly attributes
        var scanConfigs = new List<(string Namespace, string Lifetime, bool IncludeSubNs, IAssemblySymbol? Assembly)>();
        foreach (var attr in compilation.Assembly.GetAttributes())
        {
            if (attr.AttributeClass?.ToDisplayString() != AutoWireScanFqn) continue;
            if (attr.ConstructorArguments.Length == 0) continue;
            if (attr.ConstructorArguments[0].Value is not string ns || string.IsNullOrEmpty(ns)) continue;

            var lifetime = "Scoped";
            var includeSubNs = true;
            IAssemblySymbol? assemblySymbol = null;
            foreach (var na in attr.NamedArguments)
            {
                if (na.Key == "Lifetime" && na.Value.Value is string l &&
                    (l == "Singleton" || l == "Transient" || l == "Scoped"))
                    lifetime = l;
                else if (na.Key == "IncludeSubNamespaces" && na.Value.Value is bool b)
                    includeSubNs = b;
                else if (na.Key == "AssemblyOf" && na.Value.Value is ITypeSymbol markerType)
                    assemblySymbol = markerType.ContainingAssembly as IAssemblySymbol;
            }
            scanConfigs.Add((ns, lifetime, includeSubNs, assemblySymbol));
        }

        if (scanConfigs.Count == 0) return ImmutableArray<RegistrationInfo>.Empty;

        var results = ImmutableArray.CreateBuilder<RegistrationInfo>();
        var seenTypes = new HashSet<string>(StringComparer.Ordinal);

        var assembliesWithConfigs = new Dictionary<IAssemblySymbol, List<(string, string, bool)>>(
            SymbolEqualityComparer.Default);

        foreach (var config in scanConfigs)
        {
            var asmKey = (IAssemblySymbol)(config.Assembly ?? compilation.Assembly);
            if (!assembliesWithConfigs.TryGetValue(asmKey, out var list))
                assembliesWithConfigs[asmKey] = list = new List<(string, string, bool)>();
            list.Add((config.Namespace, config.Lifetime, config.IncludeSubNs));
        }

        foreach (var kvp in assembliesWithConfigs)
        {
            var asmSymbol = kvp.Key;
            var configs = kvp.Value;
            var isCurrentAssembly = SymbolEqualityComparer.Default.Equals(asmSymbol, compilation.Assembly);
            foreach (var type in GetAllNamedTypesInNamespace(asmSymbol.GlobalNamespace)
                         .OrderBy(static type => GetTypeSortKey(type), StringComparer.Ordinal))
            {
                if (type.IsAbstract) continue;
                if (type.DeclaredAccessibility != Accessibility.Public) continue;

                // For the current assembly, respect [AutoWireExclude] and explicit attributes
                if (isCurrentAssembly)
                {
                    if (TypeHasAutoWireAttribute(type, AutoWireExcludeFqn)) continue;
                    if (HasAnyRegistrationAttribute(type)) continue;
                }

                var typeNs = type.ContainingNamespace?.ToDisplayString() ?? string.Empty;
                var typeFqn = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                if (seenTypes.Contains(typeFqn)) continue;

                foreach (var config in configs)
                {
                    var scanNs = config.Item1;
                    var lifetime = config.Item2;
                    var includeSubNs = config.Item3;
                    var matches = includeSubNs
                        ? typeNs == scanNs || typeNs.StartsWith(scanNs + ".", StringComparison.Ordinal)
                        : typeNs == scanNs;

                    if (!matches) continue;

                    seenTypes.Add(typeFqn);

                    if (type.IsGenericType)
                    {
                        // Open generic: register compatible generic interfaces (all type arguments are the class's own type parameters).
                        var openServiceTypes = new List<string>();
                        foreach (var iface in type.AllInterfaces)
                        {
                            var ifNs = iface.ContainingNamespace?.ToDisplayString() ?? string.Empty;
                            if (IsSystemNamespace(ifNs)) continue;
                            if (!iface.IsGenericType) continue;
                            if (!IsAccessibleFrom(iface, type)) continue;
                            if (iface.TypeArguments.Any(static ta => ta is not ITypeParameterSymbol)) continue;
                            openServiceTypes.Add(GetOpenGenericName(iface));
                        }

                        var openImpl = GetOpenGenericName(type);
                        if (openServiceTypes.Count == 0)
                            openServiceTypes.Add(openImpl);

                        results.Add(new RegistrationInfo(
                            openImpl,
                            openServiceTypes.ToImmutableArray(),
                            lifetime,
                            keyExpression: null,
                            isOpenGeneric: true,
                            duplicateStrategy: DuplicateStrategy.Add,
                            includeSelf: false,
                            profile: null,
                            isScanned: true,
                            sourceLocation: type.Locations.Length > 0 ? type.Locations[0] : Location.None));

                        break;
                    }

                    var serviceTypes = new List<string>();
                    foreach (var iface in type.AllInterfaces)
                    {
                        var ifNs = iface.ContainingNamespace?.ToDisplayString() ?? string.Empty;
                        if (IsSystemNamespace(ifNs)) continue;
                        if (!IsAccessibleFrom(iface, type)) continue;
                        serviceTypes.Add(iface.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
                    }
                    if (serviceTypes.Count == 0)
                        serviceTypes.Add(typeFqn);

                    results.Add(new RegistrationInfo(
                        typeFqn,
                        serviceTypes.ToImmutableArray(),
                        lifetime,
                        keyExpression: null,
                        isOpenGeneric: false,
                        duplicateStrategy: DuplicateStrategy.Add,
                        includeSelf: false,
                        profile: null,
                        isScanned: true,
                        sourceLocation: type.Locations.Length > 0 ? type.Locations[0] : Location.None));

                    break; // first matching scan config wins
                }
            }
        }

        return results.ToImmutable();
    }

    private static ImmutableArray<ScanAssemblyConfig> GetScanAssemblyConfigs(Compilation compilation)
    {
        var referencedAssemblies = compilation.SourceModule.ReferencedAssemblySymbols;

        var configs = ImmutableArray.CreateBuilder<ScanAssemblyConfig>();
        foreach (var attr in compilation.Assembly.GetAttributes())
        {
            if (attr.AttributeClass?.ToDisplayString() != ScanAssemblyFqn) continue;

            var location = attr.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? Location.None;
            var markerDisplay = "<unresolved>";
            var isValid = false;
            IAssemblySymbol? targetAssembly = null;

            if (attr.ConstructorArguments.Length > 0 &&
                attr.ConstructorArguments[0].Value is ITypeSymbol markerType &&
                markerType.TypeKind != TypeKind.Error &&
                markerType.ContainingAssembly is IAssemblySymbol markerAssembly)
            {
                markerDisplay = markerType.ToDisplayString();
                foreach (var referencedAssembly in referencedAssemblies)
                {
                    if (!Equals(referencedAssembly.Identity, markerAssembly.Identity)) continue;
                    targetAssembly = referencedAssembly;
                    isValid = true;
                    break;
                }
            }
            else if (attr.ConstructorArguments.Length > 0 &&
                     attr.ConstructorArguments[0].Value is ITypeSymbol unresolvedMarkerType)
            {
                markerDisplay = unresolvedMarkerType.ToDisplayString();
            }

            configs.Add(new ScanAssemblyConfig(targetAssembly, location, markerDisplay, isValid));
        }

        return configs.ToImmutable();
    }

    private static IEnumerable<RegistrationInfo> GetRegistrationInfosFromType(INamedTypeSymbol type)
    {
        foreach (var attr in type.GetAttributes())
        {
            if (!TryGetRegistrationAttributeInfo(attr, out var lifetime, out var duplicateStrategy)) continue;

            var registration = TransformSingle(type, attr, lifetime, duplicateStrategy);
            if (registration is not null)
                yield return registration;
        }
    }

    private static bool TryGetRegistrationAttributeInfo(
        AttributeData attr,
        out string lifetime,
        out DuplicateStrategy duplicateStrategy)
    {
        lifetime = string.Empty;
        duplicateStrategy = DuplicateStrategy.Add;

        switch (attr.AttributeClass?.ToDisplayString())
        {
            case ScopedFqn:
                lifetime = "Scoped";
                duplicateStrategy = DuplicateStrategy.Add;
                return true;
            case SingletonFqn:
                lifetime = "Singleton";
                duplicateStrategy = DuplicateStrategy.Add;
                return true;
            case TransientFqn:
                lifetime = "Transient";
                duplicateStrategy = DuplicateStrategy.Add;
                return true;
            case TryScopedFqn:
                lifetime = "Scoped";
                duplicateStrategy = DuplicateStrategy.Skip;
                return true;
            case TrySingletonFqn:
                lifetime = "Singleton";
                duplicateStrategy = DuplicateStrategy.Skip;
                return true;
            case TryTransientFqn:
                lifetime = "Transient";
                duplicateStrategy = DuplicateStrategy.Skip;
                return true;
            default:
                return false;
        }
    }

    private static bool HasScannableRegistrationAttributes(INamedTypeSymbol type) =>
        type.GetAttributes().Any(static attr => TryGetRegistrationAttributeInfo(attr, out _, out _));

    private static bool HasAnyRegistrationAttribute(INamedTypeSymbol type)
    {
        foreach (var attr in type.GetAttributes())
        {
            var fqn = attr.AttributeClass?.ToDisplayString();
            if (fqn == ScopedFqn || fqn == SingletonFqn || fqn == TransientFqn ||
                fqn == TryScopedFqn || fqn == TrySingletonFqn || fqn == TryTransientFqn ||
                fqn == DecorateScopedFqn || fqn == DecorateSingletonFqn || fqn == DecorateTransientFqn ||
                fqn == HostedServiceFqn)
                return true;
        }
        return false;
    }

    // ── AW002 helper ──────────────────────────────────────────────────────────

    private static void ReportDuplicateServiceDiagnostics(
        SourceProductionContext ctx,
        ImmutableArray<RegistrationInfo> registrations)
    {
        // Only warn when multiple Add-strategy (non-Skip, non-Replace) registrations share a service type.
        // Skip and Replace explicitly acknowledge the duplicate — no noise.
        var seenServices = new HashSet<string>();
        var seenKeyedServices = new HashSet<string>(StringComparer.Ordinal);

        foreach (var reg in registrations.Where(r => r.KeyExpression is null && r.DuplicateStrategy == DuplicateStrategy.Add && r.Profile is null && !r.IsScanned))
        {
            foreach (var svc in reg.ServiceTypes)
            {
                if (!seenServices.Add(svc))
                    ctx.ReportDiagnostic(Diagnostic.Create(AW002DuplicateService, reg.GetLocation(), svc));
            }
        }

        foreach (var reg in registrations.Where(r => r.KeyExpression is not null && r.DuplicateStrategy == DuplicateStrategy.Add && r.Profile is null && !r.IsScanned))
        {
            foreach (var svc in reg.ServiceTypes)
            {
                var duplicateKey = $"{svc}::{reg.KeyExpression}";
                if (!seenKeyedServices.Add(duplicateKey))
                    ctx.ReportDiagnostic(Diagnostic.Create(AW019DuplicateKeyedService, reg.GetLocation(), svc, reg.KeyExpression!));
            }
        }
    }

    private static void ReportRuntimeConditionDiagnostics(
        SourceProductionContext ctx,
        ImmutableArray<RegistrationInfo> registrations,
        bool hasConfigurationType)
    {
        foreach (var reg in registrations)
        {
            if (reg.Condition is null) continue;

            if (!reg.Condition.StartsWith("config:", StringComparison.OrdinalIgnoreCase))
                continue;

            if (!TryParseRuntimeCondition(reg.Condition, out _, out _))
            {
                ctx.ReportDiagnostic(Diagnostic.Create(
                    AW022InvalidRuntimeCondition,
                    reg.GetLocation(),
                    reg.Condition,
                    reg.ImplementationType.Replace("global::", "")));
                continue;
            }

            if (!hasConfigurationType)
            {
                ctx.ReportDiagnostic(Diagnostic.Create(
                    AW023RuntimeConditionRequiresConfiguration,
                    reg.GetLocation(),
                    reg.Condition,
                    reg.ImplementationType.Replace("global::", "")));
            }
        }
    }

    private static void ReportConditionalPolicyDiagnostics(
        SourceProductionContext ctx,
        ImmutableArray<RegistrationInfo> registrations)
    {
        foreach (var reg in registrations)
        {
            if (reg.Profile is not null && string.IsNullOrWhiteSpace(reg.Profile))
            {
                ctx.ReportDiagnostic(Diagnostic.Create(
                    AW024EmptyProfile,
                    reg.GetLocation(),
                    reg.ImplementationType.Replace("global::", "")));
            }
        }
    }

    // ── Decorator collection ───────────────────────────────────────────────────

    private static IncrementalValuesProvider<DecoratorInfo> CollectDecorators(
        IncrementalGeneratorInitializationContext context,
        string attributeFqn,
        string lifetime)
    {
        return context.SyntaxProvider
            .ForAttributeWithMetadataName(
                attributeFqn,
                predicate: static (node, _) => node is ClassDeclarationSyntax,
                transform: (ctx, _) => TransformAllDecorators(ctx, lifetime))
            .SelectMany(static (arr, _) => arr);
    }

    private static ImmutableArray<DecoratorInfo> TransformAllDecorators(
        GeneratorAttributeSyntaxContext ctx,
        string lifetime)
    {
        if (ctx.TargetSymbol is not INamedTypeSymbol classSymbol) return ImmutableArray<DecoratorInfo>.Empty;
        if (classSymbol.IsAbstract) return ImmutableArray<DecoratorInfo>.Empty;

        var builder = ImmutableArray.CreateBuilder<DecoratorInfo>(ctx.Attributes.Length);
        foreach (var attr in ctx.Attributes)
        {
            if (attr.ConstructorArguments.Length == 0) continue;
            if (attr.ConstructorArguments[0].Value is not ITypeSymbol serviceType) continue;

            var order = 0;
            foreach (var namedArg in attr.NamedArguments)
                if (namedArg.Key == "Order" && namedArg.Value.Value is int o)
                    order = o;

            var info = CreateDecoratorInfo(classSymbol, serviceType, lifetime, order);
            if (info is not null)
                builder.Add(info);
        }
        return builder.ToImmutable();
    }

    // ── Registration collection ────────────────────────────────────────────────

    private static IncrementalValuesProvider<FactoryInfo> CollectFactories(
        IncrementalGeneratorInitializationContext context)
    {
        return context.SyntaxProvider
            .ForAttributeWithMetadataName(
                FactoryFqn,
                predicate: static (node, _) => node is ClassDeclarationSyntax,
                transform: static (ctx, _) => TransformAllFactories(ctx))
            .SelectMany(static (arr, _) => arr);
    }

    private static ImmutableArray<FactoryInfo> TransformAllFactories(
        GeneratorAttributeSyntaxContext ctx)
    {
        if (ctx.TargetSymbol is not INamedTypeSymbol classSymbol) return ImmutableArray<FactoryInfo>.Empty;
        if (classSymbol.IsAbstract) return ImmutableArray<FactoryInfo>.Empty;

        var factoryFqn = ToFullyQualified(classSymbol);
        var builder = ImmutableArray.CreateBuilder<FactoryInfo>(ctx.Attributes.Length);
        foreach (var attr in ctx.Attributes)
        {
            if (attr.ConstructorArguments.Length == 0) continue;
            if (attr.ConstructorArguments[0].Value is not ITypeSymbol productType) continue;

            var productLifetime = "Scoped";
            var factoryLifetime = "Singleton";
            foreach (var na in attr.NamedArguments)
            {
                if (na.Key == "Lifetime" && na.Value.Value is string l &&
                    (l == "Scoped" || l == "Singleton" || l == "Transient"))
                    productLifetime = l;
                else if (na.Key == "FactoryLifetime" && na.Value.Value is string fl &&
                    (fl == "Scoped" || fl == "Singleton" || fl == "Transient"))
                    factoryLifetime = fl;
            }

            builder.Add(new FactoryInfo(factoryFqn, ToFullyQualified(productType), productLifetime, factoryLifetime));
        }
        return builder.ToImmutable();
    }

    // ── Options collection ─────────────────────────────────────────────────────

    private static IncrementalValuesProvider<OptionsInfo> CollectOptions(
        IncrementalGeneratorInitializationContext context)
    {
        return context.SyntaxProvider
            .ForAttributeWithMetadataName(
                OptionsBindingFqn,
                predicate: static (node, _) => node is ClassDeclarationSyntax,
                transform: static (ctx, _) =>
                {
                    if (ctx.TargetSymbol is not INamedTypeSymbol classSymbol) return null;
                    var attr = ctx.Attributes[0];

                    // Section: constructor arg or derive from class name
                    string? section = null;
                    if (attr.ConstructorArguments.Length > 0 && attr.ConstructorArguments[0].Value is string s && s.Length > 0)
                        section = s;

                    if (section is null)
                    {
                        // Strip trailing "Options" from class name: DatabaseOptions → Database
                        var name = classSymbol.Name;
                        section = name.EndsWith("Options", StringComparison.Ordinal) && name.Length > 7
                            ? name.Substring(0, name.Length - 7)
                            : name;
                    }

                    var validateAnnotations = true;
                    var validateOnStart = true;
                    foreach (var na in attr.NamedArguments)
                    {
                        if (na.Key == "ValidateDataAnnotations" && na.Value.Value is bool va)
                            validateAnnotations = va;
                        else if (na.Key == "ValidateOnStart" && na.Value.Value is bool vs)
                            validateOnStart = vs;
                    }

                    return new OptionsInfo(
                        ToFullyQualified(classSymbol),
                        section,
                        validateAnnotations,
                        validateOnStart);
                })
            .Where(static o => o is not null)
            .Select(static (o, _) => o!);
    }

    // ── HttpClient collection ──────────────────────────────────────────────────

    private static IncrementalValuesProvider<HttpClientInfo> CollectHttpClients(
        IncrementalGeneratorInitializationContext context)
    {
        return context.SyntaxProvider
            .ForAttributeWithMetadataName(
                HttpClientFqn,
                predicate: static (node, _) => node is ClassDeclarationSyntax,
                transform: static (ctx, _) =>
                {
                    if (ctx.TargetSymbol is not INamedTypeSymbol classSymbol) return null;
                    var attr = ctx.Attributes[0];

                    string? name = null;
                    string? baseAddress = null;
                    var resilience = false;
                    int? timeoutSeconds = null;
                    var headersBuilder = ImmutableArray.CreateBuilder<string>();
                    var useFactory = false;

                    foreach (var na in attr.NamedArguments)
                    {
                        if (na.Key == "Name" && na.Value.Value is string n && n.Length > 0)
                            name = n;
                        else if (na.Key == "BaseAddress" && na.Value.Value is string b && b.Length > 0)
                            baseAddress = b;
                        else if (na.Key == "Resilience" && na.Value.Value is bool r)
                            resilience = r;
                        else if (na.Key == "Timeout" && na.Value.Value is int t && t > 0)
                            timeoutSeconds = t;
                        else if (na.Key == "DefaultHeaders" && na.Value.Kind == TypedConstantKind.Array)
                        {
                            foreach (var item in na.Value.Values)
                                if (item.Value is string hdr && hdr.Length > 0)
                                    headersBuilder.Add(hdr);
                        }
                        else if (na.Key == "UseFactory" && na.Value.Value is bool uf)
                            useFactory = uf;
                    }

                    return new HttpClientInfo(ToFullyQualified(classSymbol), name, baseAddress, resilience, timeoutSeconds, headersBuilder.ToImmutable(), useFactory);
                })
            .Where(static h => h is not null)
            .Select(static (h, _) => h!);
    }

    // ── Validator collection ───────────────────────────────────────────────────

    private static IncrementalValuesProvider<ValidatorInfo> CollectValidators(
        IncrementalGeneratorInitializationContext context)
    {
        return context.SyntaxProvider
            .ForAttributeWithMetadataName(
                ValidateFqn,
                predicate: static (node, _) => node is ClassDeclarationSyntax,
                transform: static (ctx, _) =>
                {
                    if (ctx.TargetSymbol is not INamedTypeSymbol classSymbol) return null;

                    // Walk the inheritance chain to find AbstractValidator<T>
                    var baseType = classSymbol.BaseType;
                    while (baseType is not null)
                    {
                        var baseFqn = baseType.OriginalDefinition?.ToDisplayString();
                        if (baseFqn == "FluentValidation.AbstractValidator<T>" ||
                            (baseType.Name == "AbstractValidator" && baseType.IsGenericType && baseType.TypeArguments.Length == 1))
                        {
                            var validatedType = baseType.TypeArguments[0];
                            return new ValidatorInfo(
                                ToFullyQualified(classSymbol),
                                ToFullyQualified(validatedType));
                        }
                        baseType = baseType.BaseType;
                    }

                    return null;
                })
            .Where(static v => v is not null)
            .Select(static (v, _) => v!);
    }

    // ── Interceptor collection ─────────────────────────────────────────────────

    private static IncrementalValuesProvider<InterceptorInfo> CollectInterceptors(
        IncrementalGeneratorInitializationContext context)
    {
        return context.SyntaxProvider
            .ForAttributeWithMetadataName(
                InterceptorFqn,
                predicate: static (node, _) => node is ClassDeclarationSyntax,
                transform: static (ctx, _) => TransformAllInterceptors(ctx))
            .SelectMany(static (arr, _) => arr);
    }

    private static ImmutableArray<InterceptorInfo> TransformAllInterceptors(
        GeneratorAttributeSyntaxContext ctx)
    {
        if (ctx.TargetSymbol is not INamedTypeSymbol interceptorSymbol)
            return ImmutableArray<InterceptorInfo>.Empty;

        var builder = ImmutableArray.CreateBuilder<InterceptorInfo>(ctx.Attributes.Length);
        foreach (var attr in ctx.Attributes)
        {
            if (attr.ConstructorArguments.Length == 0) continue;
            if (attr.ConstructorArguments[0].Value is not ITypeSymbol serviceTypeSymbol) continue;
            if (serviceTypeSymbol is not INamedTypeSymbol namedService) continue;

            var lifetime = "Scoped";
            foreach (var na in attr.NamedArguments)
                if (na.Key == "Lifetime" && na.Value.Value is string l &&
                    (l == "Scoped" || l == "Singleton" || l == "Transient"))
                    lifetime = l;

            var interceptorFqn = ToFullyQualified(interceptorSymbol);
            var serviceFqn = ToFullyQualified(serviceTypeSymbol);

            // Build a safe proxy class name: AutoWire_Proxy_IMyService_with_LoggingInterceptor
            var interceptorSimple = interceptorSymbol.Name;
            var serviceSimple = namedService.Name.TrimStart('I');
            var proxyClassName = $"AutoWire_Proxy_{serviceSimple}_with_{interceptorSimple}";

            // Collect all non-generic instance methods from the interface
            var methods = ImmutableArray.CreateBuilder<MethodSignature>();
            foreach (var member in namedService.GetMembers().OfType<IMethodSymbol>())
            {
                if (member.IsStatic || member.MethodKind != MethodKind.Ordinary) continue;
                if (member.IsGenericMethod) continue; // skip generic methods for now

                var returnFqn = member.ReturnType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                var isVoid = member.ReturnsVoid;

                var isTask = !isVoid &&
                    (member.ReturnType.ToDisplayString() == "System.Threading.Tasks.Task" ||
                     member.ReturnType.ToDisplayString() == "System.Threading.Tasks.ValueTask");
                var isTaskOfT = !isVoid && !isTask &&
                    member.ReturnType is INamedTypeSymbol rt && rt.IsGenericType &&
                    (rt.OriginalDefinition.ToDisplayString() == "System.Threading.Tasks.Task<TResult>" ||
                     rt.OriginalDefinition.ToDisplayString() == "System.Threading.Tasks.ValueTask<TResult>");

                string? taskResultType = null;
                if (isTaskOfT && member.ReturnType is INamedTypeSymbol rtGeneric)
                    taskResultType = rtGeneric.TypeArguments[0].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

                var parameters = ImmutableArray.CreateBuilder<(string, string)>(member.Parameters.Length);
                var hasRefOrOut = false;
                foreach (var p in member.Parameters)
                {
                    if (p.RefKind != RefKind.None) { hasRefOrOut = true; break; }
                    parameters.Add((p.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), p.Name));
                }
                if (hasRefOrOut) continue; // skip ref/out for now

                methods.Add(new MethodSignature(
                    member.Name, returnFqn, parameters.ToImmutable(),
                    isVoid, isTask, isTaskOfT, taskResultType));
            }

            builder.Add(new InterceptorInfo(interceptorFqn, serviceFqn, lifetime, proxyClassName, methods.ToImmutable()));
        }
        return builder.ToImmutable();
    }

    // ── Endpoint collection ─────────────────────────────────────────────────────

    private static IncrementalValuesProvider<EndpointInfo> CollectEndpoints(
        IncrementalGeneratorInitializationContext context)
    {
        return context.SyntaxProvider
            .ForAttributeWithMetadataName(
                EndpointFqn,
                predicate: static (node, _) => node is ClassDeclarationSyntax,
                transform: static (ctx, _) =>
                {
                    if (ctx.TargetSymbol is not INamedTypeSymbol classSymbol) return null;
                    var attr = ctx.Attributes[0];
                    if (attr.ConstructorArguments.Length < 2) return null;
                    if (attr.ConstructorArguments[0].Value is not string method || method.Length == 0) return null;
                    if (attr.ConstructorArguments[1].Value is not string route || route.Length == 0) return null;

                    string? handlerName = null;
                    foreach (var member in classSymbol.GetMembers())
                    {
                        if (member is IMethodSymbol { IsStatic: true, DeclaredAccessibility: Accessibility.Public } m &&
                            (m.Name == "Handle" || m.Name == "HandleAsync"))
                        {
                            handlerName = m.Name;
                            break;
                        }
                    }
                    if (handlerName is null) return null; // no eligible handler method — silently skip

                    return new EndpointInfo(ToFullyQualified(classSymbol), method.ToUpperInvariant(), route, handlerName);
                })
            .Where(static e => e is not null)
            .Select(static (e, _) => e!);
    }

    private static IncrementalValuesProvider<RegistrationInfo> CollectRegistrations(
        IncrementalGeneratorInitializationContext context,
        string attributeFqn,
        string lifetime,
        DuplicateStrategy defaultStrategy)
    {
        return context.SyntaxProvider
            .ForAttributeWithMetadataName(
                attributeFqn,
                predicate: static (node, _) => node is ClassDeclarationSyntax,
                transform: (ctx, _) => TransformAll(ctx, lifetime, defaultStrategy))
            .SelectMany(static (arr, _) => arr);
    }

    // ── Transform ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Produces one <see cref="RegistrationInfo"/> per attribute instance on the class,
    /// enabling AllowMultiple scenarios such as registering one class against several explicit types.
    /// </summary>
    private static ImmutableArray<RegistrationInfo> TransformAll(
        GeneratorAttributeSyntaxContext ctx,
        string lifetime,
        DuplicateStrategy defaultStrategy)
    {
        if (ctx.TargetSymbol is not INamedTypeSymbol classSymbol) return ImmutableArray<RegistrationInfo>.Empty;
        if (classSymbol.IsAbstract) return ImmutableArray<RegistrationInfo>.Empty; // AW001 reported separately

        var builder = ImmutableArray.CreateBuilder<RegistrationInfo>(ctx.Attributes.Length);
        foreach (var attr in ctx.Attributes)
        {
            var info = TransformSingle(classSymbol, attr, lifetime, defaultStrategy);
            if (info is not null) builder.Add(info);
        }
        return builder.ToImmutable();
    }

    private static RegistrationInfo? TransformSingle(
        INamedTypeSymbol classSymbol,
        AttributeData attr,
        string lifetime,
        DuplicateStrategy defaultStrategy)
    {
        // ── Read explicit service type(s) from constructor args ───────────────
        // Single-type: ctor(Type serviceType) → ConstructorArguments[0].Kind = Type
        // Multi-type:  ctor(Type t1, Type t2, params Type[] rest) →
        //   ConstructorArguments[0] = t1, [1] = t2, [2] = array (rest)
        ITypeSymbol? explicitServiceType = null;
        var extraServiceTypes = new List<ITypeSymbol>();

        if (attr.ConstructorArguments.Length == 1 && attr.ConstructorArguments[0].Value is ITypeSymbol st0)
        {
            explicitServiceType = st0;
        }
        else if (attr.ConstructorArguments.Length >= 2)
        {
            // Multi-type constructor
            if (attr.ConstructorArguments[0].Value is ITypeSymbol t1) { explicitServiceType = t1; extraServiceTypes.Add(t1); }
            if (attr.ConstructorArguments[1].Value is ITypeSymbol t2) extraServiceTypes.Add(t2);
            // Third arg is params Type[] rest
            if (attr.ConstructorArguments.Length >= 3 &&
                attr.ConstructorArguments[2].Kind == TypedConstantKind.Array)
            {
                foreach (var item in attr.ConstructorArguments[2].Values)
                    if (item.Value is ITypeSymbol tx) extraServiceTypes.Add(tx);
            }
        }

        string? keyExpression = null;
        var duplicateStrategy = defaultStrategy;
        var includeSelf = false;
        string? profile = null;
        string? condition = null;
        var includeLazy = false;
        string? module = null;
        string? configKey = null;

        foreach (var namedArg in attr.NamedArguments)
        {
            if (namedArg.Key == "Key")
                keyExpression = BuildKeyExpression(namedArg.Value);
            else if (namedArg.Key == "Duplicate" && namedArg.Value.Value is int d)
                duplicateStrategy = (DuplicateStrategy)d;
            else if (namedArg.Key == "IncludeSelf" && namedArg.Value.Value is bool b)
                includeSelf = b;
            else if (namedArg.Key == "Profile" && namedArg.Value.Value is string p)
                profile = p;
            else if (namedArg.Key == "Condition" && namedArg.Value.Value is string c)
                condition = c;
            else if (namedArg.Key == "IncludeLazy" && namedArg.Value.Value is bool il)
                includeLazy = il;
            else if (namedArg.Key == "Module" && namedArg.Value.Value is string m)
                module = m;
            else if (namedArg.Key == "ConfigKey" && namedArg.Value.Value is string ck)
                configKey = ck;
        }

        // ── Open generic path ─────────────────────────────────────────────────
        if (classSymbol.IsGenericType)
        {
            var implName = GetOpenGenericName(classSymbol);
            var serviceTypes = new List<string>();

            if (explicitServiceType is INamedTypeSymbol namedExplicit && namedExplicit.IsGenericType)
            {
                serviceTypes.Add(GetOpenGenericName(namedExplicit));
            }
            else if (explicitServiceType is null)
            {
                foreach (var iface in classSymbol.AllInterfaces)
                {
                    var ns = iface.ContainingNamespace?.ToDisplayString() ?? string.Empty;
                    if (IsSystemNamespace(ns)) continue;
                    if (!iface.IsGenericType) continue;
                    if (!IsAccessibleFrom(iface, classSymbol)) continue;
                    var compatible = true;
                    foreach (var ta in iface.TypeArguments)
                        if (ta is not ITypeParameterSymbol) { compatible = false; break; }
                    if (compatible)
                        serviceTypes.Add(GetOpenGenericName(iface));
                }
                if (serviceTypes.Count == 0)
                    serviceTypes.Add(implName);
            }

            return new RegistrationInfo(
                implName,
                serviceTypes.ToImmutableArray(),
                lifetime,
                keyExpression,
                true,
                duplicateStrategy,
                includeSelf,
                profile,
                isScanned: false,
                condition,
                includeLazy,
                module,
                configKey,
                sourceLocation: attr.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? classSymbol.Locations.FirstOrDefault());
        }

        // ── Closed type path ──────────────────────────────────────────────────
        var closedServiceTypes = new List<string>();

        if (extraServiceTypes.Count > 0)
        {
            // Multi-type constructor: register against all specified types
            foreach (var st in extraServiceTypes)
                closedServiceTypes.Add(ToFullyQualified(st));
        }
        else if (explicitServiceType is not null)
        {
            closedServiceTypes.Add(ToFullyQualified(explicitServiceType));
        }
        else
        {
            foreach (var iface in classSymbol.AllInterfaces)
            {
                var ns = iface.ContainingNamespace?.ToDisplayString() ?? string.Empty;
                if (IsSystemNamespace(ns)) continue;
                if (!IsAccessibleFrom(iface, classSymbol)) continue;
                closedServiceTypes.Add(ToFullyQualified(iface));
            }
            if (closedServiceTypes.Count == 0)
                closedServiceTypes.Add(ToFullyQualified(classSymbol));
        }

        return new RegistrationInfo(
            ToFullyQualified(classSymbol),
            closedServiceTypes.ToImmutableArray(),
            lifetime,
            keyExpression,
            false,
            duplicateStrategy,
            includeSelf,
            profile,
            isScanned: false,
            condition,
            includeLazy,
            module,
            configKey,
            sourceLocation: attr.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? classSymbol.Locations.FirstOrDefault());
    }

    // ── Key expression builder ─────────────────────────────────────────────────

    /// <summary>
    /// Converts a <see cref="TypedConstant"/> Key value into the expression to emit verbatim in the generated code.
    /// Strings become quoted literals; enum values become their fully-qualified member access.
    /// </summary>
    private static string? BuildKeyExpression(TypedConstant tc)
    {
        if (tc.IsNull || tc.Value is null) return null;

        switch (tc.Kind)
        {
            case TypedConstantKind.Primitive when tc.Value is string s:
                // Escape backslashes and double-quotes, then wrap in double-quotes
                return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

            case TypedConstantKind.Enum when tc.Type is INamedTypeSymbol enumType:
            {
                var enumFqn = ToFullyQualified(enumType);
                // Find the enum member whose constant value matches
                foreach (var member in enumType.GetMembers().OfType<IFieldSymbol>())
                {
                    if (member.IsConst && member.HasConstantValue && Equals(member.ConstantValue, tc.Value))
                        return $"{enumFqn}.{member.Name}";
                }
                // Fallback: cast the underlying integer
                return $"({enumFqn}){tc.Value}";
            }

            default:
                // Integral / bool primitives — emit as-is
                return tc.Value.ToString();
        }
    }

    // ── Code generation ────────────────────────────────────────────────────────

    private static string GenerateSource(
        ImmutableArray<RegistrationInfo> registrations,
        ImmutableArray<DecoratorInfo> decorators,
        ImmutableArray<string> hostedServices,
        ImmutableArray<FactoryInfo> factories,
        ImmutableArray<OptionsInfo> options,
        ImmutableArray<HttpClientInfo> httpClients,
        ImmutableArray<ValidatorInfo> validators,
        ImmutableArray<InterceptorInfo> interceptors,
        string methodName,
        bool hasConfigurationType)
    {
        decorators = ExpandOpenGenericDecorators(decorators, registrations);
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated by AutoWire/>");
        sb.AppendLine("#nullable enable");
        sb.AppendLine("using Microsoft.Extensions.DependencyInjection;");
        sb.AppendLine("using Microsoft.Extensions.DependencyInjection.Extensions;");
        sb.AppendLine();
        sb.AppendLine("namespace AutoWire;");
        sb.AppendLine();
        sb.AppendLine("/// <summary>Auto-generated service registration. Source-generated by AutoWire — do not edit manually.</summary>");
        // Every AutoWire project generates AddAutoWireServices in this namespace, so a public default-named method
        // would be ambiguous (CS0121) in any project that references another AutoWire project. A custom
        // [AutoWireOptions(MethodName = ...)] name is unique, so it stays public for library authors to expose.
        var accessibility = methodName == DefaultMethodName ? "internal" : "public";
        sb.AppendLine($"{accessibility} static partial class ServiceCollectionExtensions");
        sb.AppendLine("{");
        sb.AppendLine("    /// <summary>");
        sb.AppendLine("    /// Registers all services decorated with <see cref=\"ScopedAttribute\"/>,");
        sb.AppendLine("    /// <see cref=\"SingletonAttribute\"/>, <see cref=\"TransientAttribute\"/>,");
        sb.AppendLine("    /// <see cref=\"TryScopedAttribute\"/>, <see cref=\"TrySingletonAttribute\"/>,");
        sb.AppendLine("    /// or <see cref=\"TryTransientAttribute\"/>.");
        sb.AppendLine("    /// </summary>");
        sb.AppendLine("    /// <param name=\"services\">The service collection to populate.</param>");
        sb.AppendLine("    /// <param name=\"profile\">When provided, also registers services whose <c>Profile</c> matches this value. Services with no profile are always registered.</param>");
        sb.AppendLine("    /// <param name=\"diagnostics\">When <see langword=\"true\"/>, emits a compile-time registration summary (and dependency graph text) to <paramref name=\"diagnosticsSink\"/> for startup diagnostics mode.</param>");
        sb.AppendLine("    /// <param name=\"diagnosticsSink\">Optional sink for diagnostics-mode output. Defaults to a no-op when null.</param>");
        var mainRegs = registrations.Where(static r => r.Module is null).ToList();
        if (hasConfigurationType)
            sb.AppendLine("    /// <param name=\"configuration\">Optional configuration source used to resolve <c>ConfigKey</c>-driven lifetimes at runtime (see <c>AutoWire:Lifetime:{ConfigKey}</c>). Services without a <c>ConfigKey</c> ignore this parameter.</param>");
        AppendRegistrationRemarks(sb, mainRegs);
        sb.AppendLine($"    public static global::Microsoft.Extensions.DependencyInjection.IServiceCollection {methodName}(");
        sb.AppendLine("        this global::Microsoft.Extensions.DependencyInjection.IServiceCollection services,");
        sb.AppendLine(hasConfigurationType
            ? "        string? profile = null,"
            : "        string? profile = null,");
        sb.AppendLine("        bool diagnostics = false,");
        sb.AppendLine(hasConfigurationType
            ? "        global::System.Action<string>? diagnosticsSink = null,"
            : "        global::System.Action<string>? diagnosticsSink = null)");
        if (hasConfigurationType)
            sb.AppendLine("        global::Microsoft.Extensions.Configuration.IConfiguration? configuration = null)");
        sb.AppendLine("    {");

        // ── No-profile, no-module registrations (always active) ───────────────
        // Ordering: Add(0) first so Skip/Replace see them already registered, then Skip(1), then Replace(2).
        foreach (var reg in registrations
            .Where(static r => r.Profile is null && r.Module is null)
            .OrderBy(static r => (int)r.DuplicateStrategy)
            .ThenBy(static r => r.Lifetime)
            .ThenBy(static r => r.ImplementationType))
        {
            var runtimeKey = string.Empty;
            var runtimeValue = string.Empty;
            var useRuntimeCondition = hasConfigurationType
                && IsRuntimeCondition(reg.Condition)
                && TryParseRuntimeCondition(reg.Condition!, out runtimeKey, out runtimeValue);
            var usePreprocessorCondition = reg.Condition is not null && !IsRuntimeCondition(reg.Condition);

            if (usePreprocessorCondition) sb.AppendLine($"#if {reg.Condition}");
            if (useRuntimeCondition) sb.AppendLine($"        if (global::System.StringComparer.OrdinalIgnoreCase.Equals(configuration?[\"{EscapeCSharpStringLiteral(runtimeKey)}\"], \"{EscapeCSharpStringLiteral(runtimeValue)}\"))");
            if (useRuntimeCondition) sb.AppendLine("        {");
            var runtimeIndent = useRuntimeCondition ? "            " : "        ";

            foreach (var svc in reg.ServiceTypes)
            {
                EmitLine(sb, reg, svc, hasConfigurationType, runtimeIndent);
                if (reg.IncludeLazy && !reg.IsOpenGeneric)
                    sb.AppendLine($"{runtimeIndent}services.AddTransient<global::System.Lazy<{svc}>>(sp => new global::System.Lazy<{svc}>(() => sp.GetRequiredService<{svc}>()));");
            }
            if (reg.IncludeSelf && !reg.ServiceTypes.Contains(reg.ImplementationType))
                EmitLine(sb, reg, reg.ImplementationType, hasConfigurationType, runtimeIndent);

            if (useRuntimeCondition) sb.AppendLine("        }");
            if (usePreprocessorCondition) sb.AppendLine($"#endif");
        }

        // ── Profile-conditional registrations (excluding module services) ─────
        var profileGroups = new Dictionary<string, List<RegistrationInfo>>(StringComparer.Ordinal);
        foreach (var reg in registrations.Where(static r => r.Profile is not null && r.Module is null))
        {
            if (!profileGroups.TryGetValue(reg.Profile!, out var list))
                profileGroups[reg.Profile!] = list = new List<RegistrationInfo>();
            list.Add(reg);
        }

        foreach (var kvp in profileGroups.OrderBy(static g => g.Key))
        {
            sb.AppendLine();
            sb.AppendLine($"        if (profile == \"{kvp.Key}\")");
            sb.AppendLine("        {");
            foreach (var reg in kvp.Value
                .OrderBy(static r => (int)r.DuplicateStrategy)
                .ThenBy(static r => r.Lifetime)
                .ThenBy(static r => r.ImplementationType))
            {
                var runtimeKey = string.Empty;
                var runtimeValue = string.Empty;
                var useRuntimeCondition = hasConfigurationType
                    && IsRuntimeCondition(reg.Condition)
                    && TryParseRuntimeCondition(reg.Condition!, out runtimeKey, out runtimeValue);
                var usePreprocessorCondition = reg.Condition is not null && !IsRuntimeCondition(reg.Condition);

                if (usePreprocessorCondition) sb.AppendLine($"#if {reg.Condition}");
                if (useRuntimeCondition) sb.AppendLine($"            if (global::System.StringComparer.OrdinalIgnoreCase.Equals(configuration?[\"{EscapeCSharpStringLiteral(runtimeKey)}\"], \"{EscapeCSharpStringLiteral(runtimeValue)}\"))");
                if (useRuntimeCondition) sb.AppendLine("            {");
                var runtimeIndent = useRuntimeCondition ? "                " : "            ";

                foreach (var svc in reg.ServiceTypes)
                {
                    EmitLine(sb, reg, svc, hasConfigurationType, runtimeIndent);
                    if (reg.IncludeLazy && !reg.IsOpenGeneric)
                        sb.AppendLine($"{runtimeIndent}services.AddTransient<global::System.Lazy<{svc}>>(sp => new global::System.Lazy<{svc}>(() => sp.GetRequiredService<{svc}>()));");
                }
                if (reg.IncludeSelf && !reg.ServiceTypes.Contains(reg.ImplementationType))
                    EmitLine(sb, reg, reg.ImplementationType, hasConfigurationType, runtimeIndent);

                if (useRuntimeCondition) sb.AppendLine("            }");
                if (usePreprocessorCondition) sb.AppendLine($"#endif");
            }
            sb.AppendLine("        }");
        }

        // ── Decorators (always after normal registrations so the inner service is present) ──
        if (!decorators.IsEmpty)
        {
            // Build compile-time map: service type → known concrete implementation type
            var serviceToConcreteMap = new Dictionary<string, string>();
            foreach (var reg in registrations.Where(static r => r.KeyExpression is null && !r.IsOpenGeneric))
                foreach (var svc in reg.ServiceTypes)
                    if (svc != reg.ImplementationType)
                        serviceToConcreteMap[svc] = reg.ImplementationType;

            // Group by (Lifetime, ServiceType) so multiple decorators targeting the same service
            // are emitted as a single chain sorted by Order (lowest = innermost).
            var groups = new Dictionary<string, List<DecoratorInfo>>(StringComparer.Ordinal);
            foreach (var dec in decorators)
            {
                var key = dec.Lifetime + "::" + dec.ServiceType;
                if (!groups.TryGetValue(key, out var list))
                    groups[key] = list = new List<DecoratorInfo>();
                list.Add(dec);
            }

            var idx = 0;
            foreach (var kvp in groups.OrderBy(static g => g.Key))
            {
                sb.AppendLine();
                var chain = kvp.Value.OrderBy(static d => d.Order).ThenBy(static d => d.DecoratorType).ToList();
                EmitDecoratorChain(sb, chain, serviceToConcreteMap, ref idx);
            }
        }

        // ── Hosted services ────────────────────────────────────────────────────
        if (!hostedServices.IsEmpty)
        {
            sb.AppendLine();
            foreach (var hs in hostedServices.OrderBy(static s => s))
                sb.AppendLine($"        services.AddHostedService<{hs}>();");
        }

        // ── Factory registrations ──────────────────────────────────────────────
        if (!factories.IsEmpty)
        {
            sb.AppendLine();
            foreach (var f in factories.OrderBy(static f => f.FactoryType).ThenBy(static f => f.ProductType))
            {
                sb.AppendLine($"        services.Add{f.FactoryLifetime}<{f.FactoryType}>();");
                sb.AppendLine($"        services.Add{f.ProductLifetime}<{f.ProductType}>(sp => sp.GetRequiredService<{f.FactoryType}>().Create());");
            }
        }

        // ── Options registrations ──────────────────────────────────────────────
        if (!options.IsEmpty)
        {
            sb.AppendLine();
            foreach (var opt in options.OrderBy(static o => o.ImplementationType))
            {
                var chain = $"        services.AddOptions<{opt.ImplementationType}>()";
                chain += $"\n            .BindConfiguration(\"{opt.Section}\")";
                if (opt.ValidateDataAnnotations)
                    chain += "\n            .ValidateDataAnnotations()";
                if (opt.ValidateOnStart)
                    chain += "\n            .ValidateOnStart()";
                sb.AppendLine(chain + ";");
            }
        }

        // ── HttpClient registrations ───────────────────────────────────────────
        if (!httpClients.IsEmpty)
        {
            sb.AppendLine();
            foreach (var hc in httpClients.OrderBy(static h => h.ImplementationType))
            {
                string clientChain;
                var hasConfig = hc.BaseAddress is not null || hc.TimeoutSeconds.HasValue || !hc.DefaultHeaders.IsEmpty;
                string configLambda;

                // UseFactory mode: register named client + IHttpClientFactory factory delegate
                if (hc.UseFactory && hc.Name is not null)
                {
                    var factoryLine = $"        services.AddHttpClient(\"{hc.Name}\")";
                    if (hc.Resilience)
                        factoryLine += "\n            .AddStandardResilienceHandler()";
                    sb.AppendLine(factoryLine + ";");
                    sb.AppendLine($"        services.AddScoped(sp =>");
                    sb.AppendLine($"            sp.GetRequiredService<global::Microsoft.Extensions.Http.IHttpClientFactory>().CreateClient(\"{hc.Name}\"));");
                    continue;
                }

                if (hasConfig)
                {
                    var lambdaLines = new System.Collections.Generic.List<string>();
                    if (hc.BaseAddress is not null)
                        lambdaLines.Add($"c.BaseAddress = new global::System.Uri(\"{hc.BaseAddress}\");");
                    if (hc.TimeoutSeconds.HasValue)
                        lambdaLines.Add($"c.Timeout = global::System.TimeSpan.FromSeconds({hc.TimeoutSeconds.Value});");
                    foreach (var header in hc.DefaultHeaders)
                    {
                        var sep = header.IndexOf(':');
                        if (sep <= 0) continue;
                        var key = header.Substring(0, sep).Trim();
                        var val = header.Substring(sep + 1).Trim();
                        lambdaLines.Add($"c.DefaultRequestHeaders.Add(\"{key}\", \"{val}\");");
                    }

                    if (lambdaLines.Count == 1)
                        configLambda = $"static c => {lambdaLines[0].TrimEnd(';')}";
                    else
                    {
                        var body = "static c => { " + string.Join(" ", lambdaLines) + " }";
                        configLambda = body;
                    }
                }
                else
                    configLambda = string.Empty;

                if (hc.Name is null && !hasConfig)
                {
                    clientChain = $"        services.AddHttpClient<{hc.ImplementationType}>()";
                }
                else if (hc.Name is not null && hasConfig)
                {
                    clientChain = $"        services.AddHttpClient(\"{hc.Name}\", {configLambda})\n            .AddTypedClient<{hc.ImplementationType}>()";
                }
                else if (hc.Name is not null)
                {
                    clientChain = $"        services.AddHttpClient(\"{hc.Name}\")\n            .AddTypedClient<{hc.ImplementationType}>()";
                }
                else
                {
                    clientChain = $"        services.AddHttpClient<{hc.ImplementationType}>({configLambda})";
                }

                if (hc.Resilience)
                    clientChain += "\n            .AddStandardResilienceHandler()";

                sb.AppendLine(clientChain + ";");
            }
        }

        if (!validators.IsEmpty)
        {
            sb.AppendLine();
            foreach (var v in validators.OrderBy(static v => v.ValidatorType))
                sb.AppendLine($"        services.AddScoped<global::FluentValidation.IValidator<{v.ValidatedType}>, {v.ValidatorType}>();");
        }

        if (!interceptors.IsEmpty)
        {
            sb.AppendLine();
            foreach (var intc in interceptors.OrderBy(static i => i.InterceptorType))
            {
                sb.AppendLine($"        services.Add{intc.Lifetime}<{intc.ServiceType}>(sp =>");
                sb.AppendLine($"            new {intc.ProxyClassName}(");
                sb.AppendLine($"                sp.GetRequiredService<{intc.InterceptorType}>()));");
                sb.AppendLine($"        services.Add{intc.Lifetime}<{intc.InterceptorType}>();");
            }
        }

        sb.AppendLine();
        sb.AppendLine("        if (diagnostics)");
        sb.AppendLine("        {");
        sb.AppendLine("            var __sink = diagnosticsSink ?? (_ => { });");
        sb.AppendLine("            __sink($\"AutoWire registrations: total={RegistrationSummary.TotalCount}, scoped={RegistrationSummary.ScopedCount}, singleton={RegistrationSummary.SingletonCount}, transient={RegistrationSummary.TransientCount}, hosted={RegistrationSummary.HostedServiceCount}, factories={RegistrationSummary.FactoryCount}, httpClients={RegistrationSummary.HttpClientCount}, modules={RegistrationSummary.ModuleServiceCount}\");");
        if (registrations.Length > 0)
        {
            sb.AppendLine("            __sink(\"AutoWire dependency graph (Mermaid):\");");
            sb.AppendLine("            __sink(AutoWireDependencyGraph.Mermaid);");
        }
        sb.AppendLine("        }");

        sb.AppendLine("        return services;");
        sb.AppendLine("    }");

        // ── Proxy classes ─────────────────────────────────────────────────────
        foreach (var intc in interceptors)
            EmitProxyClass(sb, intc);

        // ── Module methods ────────────────────────────────────────────────────
        var moduleGroups = new Dictionary<string, List<RegistrationInfo>>(StringComparer.Ordinal);
        foreach (var reg in registrations.Where(static r => r.Module is not null))
        {
            if (!moduleGroups.TryGetValue(reg.Module!, out var list))
                moduleGroups[reg.Module!] = list = new List<RegistrationInfo>();
            list.Add(reg);
        }

        foreach (var kvp in moduleGroups.OrderBy(static g => g.Key))
        {
            var modName = kvp.Key;
            // Sanitise module name for use as a C# identifier
            var safeModName = new string(modName.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
            var hasProfileRegs = kvp.Value.Any(static r => r.Profile is not null);
            sb.AppendLine();
            sb.AppendLine($"    /// <summary>Registers the <b>{modName}</b> module services. Call this explicitly alongside <c>{methodName}()</c> or instead of it to selectively activate this module.</summary>");
            sb.AppendLine("    /// <param name=\"services\">The service collection to populate.</param>");
            if (hasConfigurationType)
                sb.AppendLine("    /// <param name=\"configuration\">Optional configuration source used to resolve <c>ConfigKey</c>-driven lifetimes at runtime.</param>");
            if (hasProfileRegs)
                sb.AppendLine("    /// <param name=\"profile\">When provided, also registers module services whose <c>Profile</c> matches this value. Module services with no profile are always registered.</param>");
            AppendRegistrationRemarks(sb, kvp.Value);
            sb.AppendLine($"    public static global::Microsoft.Extensions.DependencyInjection.IServiceCollection Add{safeModName}Module(");
            var moduleParameters = new List<string>
            {
                "this global::Microsoft.Extensions.DependencyInjection.IServiceCollection services"
            };
            if (hasConfigurationType)
                moduleParameters.Add("global::Microsoft.Extensions.Configuration.IConfiguration? configuration = null");
            if (hasProfileRegs)
                moduleParameters.Add("string? profile = null");
            for (var p = 0; p < moduleParameters.Count; p++)
                sb.AppendLine($"        {moduleParameters[p]}{(p == moduleParameters.Count - 1 ? ")" : ",")}");
            sb.AppendLine("    {");

            var orderedModuleRegs = kvp.Value
                .OrderBy(static r => (int)r.DuplicateStrategy)
                .ThenBy(static r => r.Lifetime)
                .ThenBy(static r => r.ImplementationType)
                .ToList();

            foreach (var reg in orderedModuleRegs.Where(static r => r.Profile is null))
                EmitModuleRegistration(sb, reg, hasConfigurationType, "        ");

            foreach (var profileGroup in orderedModuleRegs
                .Where(static r => r.Profile is not null)
                .GroupBy(static r => r.Profile!, StringComparer.Ordinal)
                .OrderBy(static g => g.Key, StringComparer.Ordinal))
            {
                sb.AppendLine();
                sb.AppendLine($"        if (profile == \"{EscapeCSharpStringLiteral(profileGroup.Key)}\")");
                sb.AppendLine("        {");
                foreach (var reg in profileGroup)
                    EmitModuleRegistration(sb, reg, hasConfigurationType, "            ");
                sb.AppendLine("        }");
            }

            sb.AppendLine("        return services;");
            sb.AppendLine("    }");
        }

        sb.AppendLine("}");
        return sb.ToString();
    }

    private static void EmitModuleRegistration(StringBuilder sb, RegistrationInfo reg, bool hasConfigurationType, string baseIndent)
    {
        var runtimeKey = string.Empty;
        var runtimeValue = string.Empty;
        var useRuntimeCondition = hasConfigurationType
            && IsRuntimeCondition(reg.Condition)
            && TryParseRuntimeCondition(reg.Condition!, out runtimeKey, out runtimeValue);
        var usePreprocessorCondition = reg.Condition is not null && !IsRuntimeCondition(reg.Condition);

        if (usePreprocessorCondition) sb.AppendLine($"#if {reg.Condition}");
        if (useRuntimeCondition) sb.AppendLine($"{baseIndent}if (global::System.StringComparer.OrdinalIgnoreCase.Equals(configuration?[\"{EscapeCSharpStringLiteral(runtimeKey)}\"], \"{EscapeCSharpStringLiteral(runtimeValue)}\"))");
        if (useRuntimeCondition) sb.AppendLine($"{baseIndent}{{");
        var runtimeIndent = useRuntimeCondition ? baseIndent + "    " : baseIndent;

        foreach (var svc in reg.ServiceTypes)
        {
            EmitLine(sb, reg, svc, hasConfigurationType, runtimeIndent);
            if (reg.IncludeLazy && !reg.IsOpenGeneric)
                sb.AppendLine($"{runtimeIndent}services.AddTransient<global::System.Lazy<{svc}>>(sp => new global::System.Lazy<{svc}>(() => sp.GetRequiredService<{svc}>()));");
        }
        if (reg.IncludeSelf && !reg.ServiceTypes.Contains(reg.ImplementationType))
            EmitLine(sb, reg, reg.ImplementationType, hasConfigurationType, runtimeIndent);

        if (useRuntimeCondition) sb.AppendLine($"{baseIndent}}}");
        if (usePreprocessorCondition) sb.AppendLine("#endif");
    }

    /// <summary>
    /// Emits an XML doc <c>&lt;remarks&gt;</c> block above a generated registration method listing
    /// each registered service as <c>- IFoo -&gt; Foo (Scoped)</c>, capped to keep IDE tooltips readable.
    /// </summary>
    private static void AppendRegistrationRemarks(StringBuilder sb, List<RegistrationInfo> regs)
    {
        const int cap = 50;
        var entries = regs
            .OrderBy(static r => r.ImplementationType)
            .SelectMany(static r => r.ServiceTypes.Select(svc => (Svc: svc, r.ImplementationType, r.Lifetime)))
            .Distinct()
            .ToList();

        if (entries.Count == 0) return;

        sb.AppendLine("    /// <remarks>");
        sb.AppendLine("    /// Registered services:");
        sb.AppendLine("    /// <list type=\"bullet\">");
        foreach (var (svc, impl, lifetime) in entries.Take(cap))
        {
            var svcName = EscapeXmlText(svc.Replace("global::", ""));
            var implName = EscapeXmlText(impl.Replace("global::", ""));
            var desc = svcName == implName ? svcName : $"{svcName} -&gt; {implName}";
            sb.AppendLine($"    /// <item>{desc} ({lifetime})</item>");
        }
        if (entries.Count > cap)
            sb.AppendLine($"    /// <item>... and {entries.Count - cap} more</item>");
        sb.AppendLine("    /// </list>");
        sb.AppendLine("    /// </remarks>");
    }

    /// <summary>Escapes the handful of characters that are not valid verbatim inside an XML doc comment body.</summary>
    private static string EscapeXmlText(string text) =>
        text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static string EscapeJsonString(string text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        return text
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"")
            .Replace("\r", "\\r")
            .Replace("\n", "\\n")
            .Replace("\t", "\\t");
    }

    private static bool TryParseRuntimeCondition(string condition, out string key, out string expectedValue)
    {
        key = string.Empty;
        expectedValue = "true";

        if (!condition.StartsWith("config:", StringComparison.OrdinalIgnoreCase))
            return false;

        var payload = condition.Substring("config:".Length).Trim();
        if (string.IsNullOrWhiteSpace(payload))
            return false;

        var equalsIndex = payload.IndexOf('=');
        if (equalsIndex < 0)
        {
            key = payload.Trim();
            return !string.IsNullOrWhiteSpace(key);
        }

        key = payload.Substring(0, equalsIndex).Trim();
        expectedValue = payload.Substring(equalsIndex + 1).Trim();

        if (string.IsNullOrWhiteSpace(key))
            return false;

        if (string.IsNullOrWhiteSpace(expectedValue))
            expectedValue = "true";

        return true;
    }

    private static bool IsRuntimeCondition(string? condition) =>
        condition is not null && condition.StartsWith("config:", StringComparison.OrdinalIgnoreCase);

    private static string EscapeCSharpStringLiteral(string text) =>
        text.Replace("\\", "\\\\").Replace("\"", "\\\"");

    // ── Registration summary generation ───────────────────────────────────────

    private static string GenerateSummary(
        ImmutableArray<RegistrationInfo> registrations,
        ImmutableArray<DecoratorInfo> decorators,
        ImmutableArray<string> hostedServices,
        ImmutableArray<FactoryInfo> factories,
        ImmutableArray<HttpClientInfo> httpClients)
    {
        decorators = ExpandOpenGenericDecorators(decorators, registrations);
        var all = registrations;
        var scopedCount     = all.Count(static r => r.Lifetime == "Scoped");
        var singletonCount  = all.Count(static r => r.Lifetime == "Singleton");
        var transientCount  = all.Count(static r => r.Lifetime == "Transient");
        var moduleCount     = all.Count(static r => r.Module is not null);

        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated by AutoWire/>");
        sb.AppendLine("#nullable enable");
        sb.AppendLine();
        sb.AppendLine("namespace AutoWire;");
        sb.AppendLine();
        sb.AppendLine("/// <summary>Compile-time summary of all AutoWire registrations. Useful for startup logging and diagnostics.</summary>");
        sb.AppendLine("internal static class RegistrationSummary");
        sb.AppendLine("{");
        sb.AppendLine($"    /// <summary>Total number of DI registrations emitted by AutoWire (excluding hosted services and factories).</summary>");
        sb.AppendLine($"    public const int TotalCount = {all.Length};");
        sb.AppendLine($"    public const int ScopedCount = {scopedCount};");
        sb.AppendLine($"    public const int SingletonCount = {singletonCount};");
        sb.AppendLine($"    public const int TransientCount = {transientCount};");
        sb.AppendLine($"    public const int HostedServiceCount = {hostedServices.Length};");
        sb.AppendLine($"    public const int FactoryCount = {factories.Length};");
        sb.AppendLine($"    public const int HttpClientCount = {httpClients.Length};");
        sb.AppendLine($"    public const int ModuleServiceCount = {moduleCount};");
        sb.AppendLine();
        sb.AppendLine("    /// <summary>Fully-qualified implementation type names for all registered services.</summary>");
        sb.Append("    public static readonly string[] RegisteredImplementations = {");
        var impls = all.Select(static r => r.ImplementationType).Distinct().OrderBy(static x => x).ToList();
        if (impls.Count > 0)
        {
            sb.AppendLine();
            foreach (var impl in impls)
                sb.AppendLine($"        \"{impl.Replace("global::", "")}\",");
            sb.Append("    }");
        }
        else
        {
            sb.Append(" }");
        }
        sb.AppendLine(";");
        sb.AppendLine();

        var manifestEntries = all
            .SelectMany(static reg => reg.ServiceTypes.Select(svc => new
            {
                Service = svc.Replace("global::", ""),
                Implementation = reg.ImplementationType.Replace("global::", ""),
                reg.Lifetime,
                Key = reg.KeyExpression ?? string.Empty,
                Duplicate = reg.DuplicateStrategy.ToString(),
                Module = reg.Module ?? string.Empty,
                Profile = reg.Profile ?? string.Empty,
                Condition = reg.Condition ?? string.Empty,
                reg.IsScanned,
                SourcePath = reg.SourceFilePath ?? string.Empty,
                SourceLine = reg.HasSourceLocation ? reg.SourceLineSpan.Start.Line + 1 : 0
            }))
            .OrderBy(static x => x.Lifetime, StringComparer.Ordinal)
            .ThenBy(static x => x.Service, StringComparer.Ordinal)
            .ThenBy(static x => x.Key, StringComparer.Ordinal)
            .ThenBy(static x => x.Implementation, StringComparer.Ordinal)
            .ToList();

        sb.AppendLine("    /// <summary>Deterministic per-registration lines for release diffing (lifetime|service|implementation|key|duplicate|module|profile|condition|isScanned|sourcePath:line).</summary>");
        sb.Append("    public static readonly string[] RegistrationManifestEntries = {");
        if (manifestEntries.Count > 0)
        {
            sb.AppendLine();
            foreach (var entry in manifestEntries)
            {
                var sourcePoint = $"{entry.SourcePath}:{entry.SourceLine}";
                var line = $"{entry.Lifetime}|{entry.Service}|{entry.Implementation}|{entry.Key}|{entry.Duplicate}|{entry.Module}|{entry.Profile}|{entry.Condition}|{entry.IsScanned}|{sourcePoint}";
                sb.AppendLine($"        \"{line.Replace("\\", "\\\\").Replace("\"", "\\\"")}\",");
            }
            sb.Append("    }");
        }
        else
        {
            sb.Append(" }");
        }
        sb.AppendLine(";");
        sb.AppendLine();

        var decoratorManifestEntries = decorators
            .OrderBy(static d => d.Lifetime, StringComparer.Ordinal)
            .ThenBy(static d => d.ServiceType, StringComparer.Ordinal)
            .ThenBy(static d => d.Order)
            .ThenBy(static d => d.DecoratorType, StringComparer.Ordinal)
            .ToList();

        sb.AppendLine("    /// <summary>Deterministic decorator chain lines for release diffing (lifetime|service|decorator|order).</summary>");
        sb.Append("    public static readonly string[] DecoratorManifestEntries = {");
        if (decoratorManifestEntries.Count > 0)
        {
            sb.AppendLine();
            foreach (var entry in decoratorManifestEntries)
            {
                var line = $"{entry.Lifetime}|{entry.ServiceType.Replace("global::", "")}|{entry.DecoratorType.Replace("global::", "")}|{entry.Order}";
                sb.AppendLine($"        \"{line.Replace("\\", "\\\\").Replace("\"", "\\\"")}\",");
            }
            sb.Append("    }");
        }
        else
        {
            sb.Append(" }");
        }
        sb.AppendLine(";");
        sb.AppendLine();

        var json = new StringBuilder();
        json.Append('[');
        for (var i = 0; i < manifestEntries.Count; i++)
        {
            var entry = manifestEntries[i];
            if (i > 0)
                json.Append(',');

            json.Append('{')
                .Append("\"kind\":\"registration\",")
                .Append("\"lifetime\":\"").Append(EscapeJsonString(entry.Lifetime)).Append("\",")
                .Append("\"service\":\"").Append(EscapeJsonString(entry.Service)).Append("\",")
                .Append("\"implementation\":\"").Append(EscapeJsonString(entry.Implementation)).Append("\",")
                .Append("\"key\":\"").Append(EscapeJsonString(entry.Key)).Append("\",")
                .Append("\"duplicateStrategy\":\"").Append(EscapeJsonString(entry.Duplicate)).Append("\",")
                .Append("\"module\":\"").Append(EscapeJsonString(entry.Module)).Append("\",")
                .Append("\"profile\":\"").Append(EscapeJsonString(entry.Profile)).Append("\",")
                .Append("\"condition\":\"").Append(EscapeJsonString(entry.Condition)).Append("\",")
                .Append("\"isScanned\":").Append(entry.IsScanned ? "true" : "false").Append(',')
                .Append("\"sourcePath\":\"").Append(EscapeJsonString(entry.SourcePath)).Append("\",")
                .Append("\"sourceLine\":").Append(entry.SourceLine)
                .Append('}');
        }

        foreach (var entry in decoratorManifestEntries)
        {
            if (json.Length > 1)
                json.Append(',');

            json.Append('{')
                .Append("\"kind\":\"decorator\",")
                .Append("\"lifetime\":\"").Append(EscapeJsonString(entry.Lifetime)).Append("\",")
                .Append("\"service\":\"").Append(EscapeJsonString(entry.ServiceType.Replace("global::", ""))).Append("\",")
                .Append("\"decorator\":\"").Append(EscapeJsonString(entry.DecoratorType.Replace("global::", ""))).Append("\",")
                .Append("\"order\":").Append(entry.Order)
                .Append('}');
        }

        json.Append(']');

        sb.AppendLine("    /// <summary>JSON manifest of generated registrations for CI/PR diff tooling.</summary>");
        sb.AppendLine($"    public const string RegistrationManifestJson = @\"{json.ToString().Replace("\"", "\"\"")}\";");
        sb.AppendLine("}");
        return sb.ToString();
    }

    private static void EmitDecoratorChain(
        StringBuilder sb,
        List<DecoratorInfo> chain,
        Dictionary<string, string> serviceToConcreteMap,
        ref int idx)
    {
        var serviceType = chain[0].ServiceType;
        var lifetime    = chain[0].Lifetime;

        sb.AppendLine($"        // [Decorate{lifetime}] chain for {serviceType} ({chain.Count} decorator(s), innermost first by Order)");

        if (serviceToConcreteMap.TryGetValue(serviceType, out var originalConcrete))
        {
            // Compile-time known inner type — emit the full chain type-safely.
            // chain[0] = innermost (lowest Order), chain[^1] = outermost (highest Order) → registered as IService.
            sb.AppendLine($"        services.RemoveAll<{serviceType}>();");
            sb.AppendLine($"        services.Add{lifetime}<{originalConcrete}>();");

            var previousType = originalConcrete;
            for (var i = 0; i < chain.Count - 1; i++)
            {
                var dec = chain[i];
                sb.AppendLine($"        services.Add{lifetime}<{dec.DecoratorType}>(sp =>");
                sb.AppendLine($"            ({dec.DecoratorType})global::Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance(");
                sb.AppendLine($"                sp, typeof({dec.DecoratorType}), sp.GetRequiredService<{previousType}>()));");
                previousType = dec.DecoratorType;
            }

            var last = chain[chain.Count - 1];
            sb.AppendLine($"        services.Add{lifetime}<{serviceType}>(sp =>");
            sb.AppendLine($"            ({serviceType})global::Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance(");
            sb.AppendLine($"                sp, typeof({last.DecoratorType}), sp.GetRequiredService<{previousType}>()));");
        }
        else
        {
            // Runtime fallback — apply decorators sequentially.
            // Each EmitDecorator call will self-register the prior concrete type, enabling the next in the chain to find it.
            foreach (var dec in chain)
            {
                EmitDecorator(sb, dec, serviceToConcreteMap, idx++);
                // After the first decorator, the concrete type it self-registered becomes the new inner for the next.
                serviceToConcreteMap[dec.ServiceType] = dec.DecoratorType;
            }
        }
    }

    private static void EmitDecorator(
        StringBuilder sb,
        DecoratorInfo dec,
        Dictionary<string, string> serviceToConcreteMap,
        int index)
    {
        sb.AppendLine($"        // [Decorate{dec.Lifetime}] {dec.DecoratorType} wraps {dec.ServiceType}");

        if (serviceToConcreteMap.TryGetValue(dec.ServiceType, out var concreteType))
        {
            // Compile-time known inner type — fully type-safe generated code.
            sb.AppendLine($"        services.RemoveAll<{dec.ServiceType}>();");
            sb.AppendLine($"        services.Add{dec.Lifetime}<{concreteType}>();");
            sb.AppendLine($"        services.Add{dec.Lifetime}<{dec.ServiceType}>(sp =>");
            sb.AppendLine($"            ({dec.ServiceType})global::Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance(");
            sb.AppendLine($"                sp, typeof({dec.DecoratorType}), sp.GetRequiredService<{concreteType}>()));");
        }
        else
        {
            // Runtime fallback — inner type not registered via AutoWire (e.g. manually registered).
            sb.AppendLine($"        {{");
            sb.AppendLine($"            global::Microsoft.Extensions.DependencyInjection.ServiceDescriptor? __aw_dec{index} = null;");
            sb.AppendLine($"            for (var __i = services.Count - 1; __i >= 0; __i--)");
            sb.AppendLine($"                if (services[__i].ServiceType == typeof({dec.ServiceType}) && services[__i].ImplementationType != null)");
            sb.AppendLine($"                {{ __aw_dec{index} = services[__i]; break; }}");
            sb.AppendLine($"            if (__aw_dec{index} != null)");
            sb.AppendLine($"            {{");
            sb.AppendLine($"                var __aw_inner{index} = __aw_dec{index}.ImplementationType!;");
            sb.AppendLine($"                services.Remove(__aw_dec{index});");
            sb.AppendLine($"                services.Add(global::Microsoft.Extensions.DependencyInjection.ServiceDescriptor.Describe(");
            sb.AppendLine($"                    __aw_inner{index}, __aw_inner{index}, __aw_dec{index}.Lifetime));");
            sb.AppendLine($"                services.Add{dec.Lifetime}<{dec.ServiceType}>(sp =>");
            sb.AppendLine($"                    ({dec.ServiceType})global::Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance(");
            sb.AppendLine($"                        sp, typeof({dec.DecoratorType}), sp.GetRequiredService(__aw_inner{index})));");
            sb.AppendLine($"            }}");
            sb.AppendLine($"            else");
            sb.AppendLine($"            {{");
            sb.AppendLine($"                services.Add{dec.Lifetime}<{dec.ServiceType}, {dec.DecoratorType}>();");
            sb.AppendLine($"            }}");
            sb.AppendLine($"        }}");
        }
    }

    // ── Proxy class emitter ───────────────────────────────────────────────────

    private static void EmitProxyClass(StringBuilder sb, InterceptorInfo intc)
    {
        sb.AppendLine();
        sb.AppendLine($"file sealed class {intc.ProxyClassName} : {intc.ServiceType}");
        sb.AppendLine("{");
        sb.AppendLine($"    private readonly {intc.InterceptorType} _interceptor;");
        sb.AppendLine($"    public {intc.ProxyClassName}({intc.InterceptorType} interceptor)");
        sb.AppendLine("    {");
        sb.AppendLine("        _interceptor = interceptor;");
        sb.AppendLine("    }");

        foreach (var method in intc.Methods)
        {
            var paramDecl = string.Join(", ", method.Parameters.Select(static p => $"{p.Type} {p.Name}"));
            var paramNames = string.Join(", ", method.Parameters.Select(static p => p.Name));
            var retType = method.IsVoid ? "void" : method.ReturnType;
            sb.AppendLine();
            sb.AppendLine($"    public {retType} {method.Name}({paramDecl})");
            sb.AppendLine("    {");
            sb.AppendLine($"        var __inv = new global::AutoWire.AutoWireInvocation(\"{method.Name}\", new object?[] {{ {paramNames} }});");
            if (method.IsVoid)
            {
                sb.AppendLine("        _interceptor.Intercept(__inv);");
            }
            else if (method.IsTask)
            {
                sb.AppendLine("        _interceptor.Intercept(__inv);");
                sb.AppendLine($"        return __inv.Result is System.Threading.Tasks.Task t ? t : {method.ReturnType}.CompletedTask;");
            }
            else if (method.IsTaskOfT && method.TaskResultType is not null)
            {
                sb.AppendLine("        _interceptor.Intercept(__inv);");
                sb.AppendLine($"        return __inv.Result is System.Threading.Tasks.Task<{method.TaskResultType}> t ? t : System.Threading.Tasks.Task.FromResult(({method.TaskResultType})__inv.Result!);");
            }
            else
            {
                sb.AppendLine("        _interceptor.Intercept(__inv);");
                sb.AppendLine($"        return ({method.ReturnType})__inv.Result!;");
            }
            sb.AppendLine("    }");
        }

        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine($"file sealed class AutoWireInvocation : global::AutoWire.IAutoWireInvocation");
        sb.AppendLine("{");
        sb.AppendLine("    public string MethodName { get; }");
        sb.AppendLine("    public object?[] Arguments { get; }");
        sb.AppendLine("    public object? Result { get; set; }");
        sb.AppendLine("    public AutoWireInvocation(string methodName, object?[] arguments)");
        sb.AppendLine("    {");
        sb.AppendLine("        MethodName = methodName;");
        sb.AppendLine("        Arguments = arguments;");
        sb.AppendLine("    }");
        sb.AppendLine("}");
    }

    private static void EmitLine(StringBuilder sb, RegistrationInfo reg, string svc, bool hasConfigurationType, string indent = "        ")
    {
        var isSelf = svc == reg.ImplementationType;
        var key = reg.KeyExpression; // ready-to-emit expression (no extra quoting needed)

        // ConfigKey overrides the emitted lifetime at runtime for simple (non-keyed, non-open-generic) registrations.
        if (reg.ConfigKey is not null && hasConfigurationType && key is null && !reg.IsOpenGeneric)
        {
            EmitConfigDrivenLine(sb, reg, svc, isSelf, indent);
            return;
        }

        switch (reg.DuplicateStrategy)
        {
            case DuplicateStrategy.Replace:
                // Remove all existing registrations for this service type, then add.
                if (reg.IsOpenGeneric)
                {
                    sb.AppendLine($"{indent}services.RemoveAll(typeof({svc}));");
                    sb.AppendLine(isSelf
                        ? $"{indent}services.Add{reg.Lifetime}(typeof({svc}));"
                        : $"{indent}services.Add{reg.Lifetime}(typeof({svc}), typeof({reg.ImplementationType}));");
                }
                else
                {
                    sb.AppendLine($"{indent}services.RemoveAll<{svc}>();");
                    sb.AppendLine(key is not null
                        ? (isSelf
                            ? $"{indent}services.AddKeyed{reg.Lifetime}<{svc}>({key});"
                            : $"{indent}services.AddKeyed{reg.Lifetime}<{svc}, {reg.ImplementationType}>({key});")
                        : (isSelf
                            ? $"{indent}services.Add{reg.Lifetime}<{svc}>();"
                            : $"{indent}services.Add{reg.Lifetime}<{svc}, {reg.ImplementationType}>();"));
                }
                break;

            case DuplicateStrategy.Skip:
                // TryAdd — skip if service type already registered.
                if (reg.IsOpenGeneric)
                {
                    sb.AppendLine(key is not null
                        ? (isSelf
                            ? $"{indent}services.TryAddKeyed{reg.Lifetime}(typeof({svc}), {key});"
                            : $"{indent}services.TryAddKeyed{reg.Lifetime}(typeof({svc}), {key}, typeof({reg.ImplementationType}));")
                        : (isSelf
                            ? $"{indent}services.TryAdd{reg.Lifetime}(typeof({svc}));"
                            : $"{indent}services.TryAdd{reg.Lifetime}(typeof({svc}), typeof({reg.ImplementationType}));"));
                }
                else
                {
                    sb.AppendLine(key is not null
                        ? (isSelf
                            ? $"{indent}services.TryAddKeyed{reg.Lifetime}<{svc}>({key});"
                            : $"{indent}services.TryAddKeyed{reg.Lifetime}<{svc}, {reg.ImplementationType}>({key});")
                        : (isSelf
                            ? $"{indent}services.TryAdd{reg.Lifetime}<{svc}>();"
                            : $"{indent}services.TryAdd{reg.Lifetime}<{svc}, {reg.ImplementationType}>();"));
                }
                break;

            default: // DuplicateStrategy.Add
                if (reg.IsOpenGeneric)
                {
                    sb.AppendLine(key is not null
                        ? (isSelf
                            ? $"{indent}services.AddKeyed{reg.Lifetime}(typeof({svc}), {key});"
                            : $"{indent}services.AddKeyed{reg.Lifetime}(typeof({svc}), {key}, typeof({reg.ImplementationType}));")
                        : (isSelf
                            ? $"{indent}services.Add{reg.Lifetime}(typeof({svc}));"
                            : $"{indent}services.Add{reg.Lifetime}(typeof({svc}), typeof({reg.ImplementationType}));"));
                }
                else if (key is not null)
                {
                    sb.AppendLine(isSelf
                        ? $"{indent}services.AddKeyed{reg.Lifetime}<{svc}>({key});"
                        : $"{indent}services.AddKeyed{reg.Lifetime}<{svc}, {reg.ImplementationType}>({key});");
                }
                else
                {
                    sb.AppendLine(isSelf
                        ? $"{indent}services.Add{reg.Lifetime}<{svc}>();"
                        : $"{indent}services.Add{reg.Lifetime}<{svc}, {reg.ImplementationType}>();");
                }
                break;
        }
    }

    /// <summary>
    /// Emits a runtime <c>switch</c> over <c>configuration["AutoWire:Lifetime:{ConfigKey}"]</c> that
    /// chooses between Scoped/Singleton/Transient, falling back to the attribute's declared lifetime.
    /// </summary>
    private static void EmitConfigDrivenLine(StringBuilder sb, RegistrationInfo reg, string svc, bool isSelf, string indent)
    {
        sb.AppendLine($"{indent}switch (configuration?[\"AutoWire:Lifetime:{reg.ConfigKey}\"]?.Trim().ToLowerInvariant())");
        sb.AppendLine($"{indent}{{");
        sb.AppendLine($"{indent}    case \"scoped\":");
        EmitConfigDrivenRegistration(sb, "Scoped", reg, svc, isSelf, indent + "        ");
        sb.AppendLine($"{indent}        break;");
        sb.AppendLine($"{indent}    case \"singleton\":");
        EmitConfigDrivenRegistration(sb, "Singleton", reg, svc, isSelf, indent + "        ");
        sb.AppendLine($"{indent}        break;");
        sb.AppendLine($"{indent}    case \"transient\":");
        EmitConfigDrivenRegistration(sb, "Transient", reg, svc, isSelf, indent + "        ");
        sb.AppendLine($"{indent}        break;");
        sb.AppendLine($"{indent}    default:");
        EmitConfigDrivenRegistration(sb, reg.Lifetime, reg, svc, isSelf, indent + "        ");
        sb.AppendLine($"{indent}        break;");
        sb.AppendLine($"{indent}}}");
    }

    private static void EmitConfigDrivenRegistration(StringBuilder sb, string lifetime, RegistrationInfo reg, string svc, bool isSelf, string indent)
    {
        switch (reg.DuplicateStrategy)
        {
            case DuplicateStrategy.Replace:
                sb.AppendLine($"{indent}services.RemoveAll<{svc}>();");
                sb.AppendLine(isSelf
                    ? $"{indent}services.Add{lifetime}<{svc}>();"
                    : $"{indent}services.Add{lifetime}<{svc}, {reg.ImplementationType}>();");
                break;
            case DuplicateStrategy.Skip:
                sb.AppendLine(isSelf
                    ? $"{indent}services.TryAdd{lifetime}<{svc}>();"
                    : $"{indent}services.TryAdd{lifetime}<{svc}, {reg.ImplementationType}>();");
                break;
            default:
                sb.AppendLine(isSelf
                    ? $"{indent}services.Add{lifetime}<{svc}>();"
                    : $"{indent}services.Add{lifetime}<{svc}, {reg.ImplementationType}>();");
                break;
        }
    }

    // ── Helpers ────────────────────────────────────────────────────────────────

    private static bool IsSystemNamespace(string ns) =>
        ns == "System" || ns.StartsWith("System.", StringComparison.Ordinal);

    private static bool IsPubliclyVisible(INamedTypeSymbol type)
    {
        for (ISymbol? current = type; current is INamedTypeSymbol named; current = named.ContainingType)
            if (named.DeclaredAccessibility != Accessibility.Public)
                return false;

        return true;
    }

    private static string GetTypeSortKey(INamedTypeSymbol type) =>
        type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

    private static string ToFullyQualified(ITypeSymbol symbol) =>
        symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

    /// <summary>
    /// Returns the open-generic typeof() string, e.g. <c>global::MyApp.IRepository&lt;&gt;</c>.
    /// </summary>
    private static string GetOpenGenericName(INamedTypeSymbol symbol)
    {
        var ns = symbol.ContainingNamespace is { IsGlobalNamespace: false } nsSym
            ? nsSym.ToDisplayString()
            : null;
        var commas = new string(',', symbol.Arity - 1);
        var prefix = ns is not null ? $"global::{ns}." : "global::";
        return $"{prefix}{symbol.Name}<{commas}>";
    }
}
