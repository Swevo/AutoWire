using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace AutoWire;

internal sealed class RegistrationInfo
{
    public string ImplementationType { get; }
    public ImmutableArray<string> ServiceTypes { get; }
    public string Lifetime { get; }
    /// <summary>
    /// The ready-to-emit key expression. For string keys this is a quoted literal e.g. <c>"\"primary\""</c>.
    /// For enum keys this is the fully-qualified member expression e.g. <c>global::MyApp.Provider.Stripe</c>.
    /// Null when the service is not keyed.
    /// </summary>
    public string? KeyExpression { get; }
    public bool IsOpenGeneric { get; }
    public DuplicateStrategy DuplicateStrategy { get; }
    public bool IncludeSelf { get; }
    public string? Profile { get; }
    public bool IsScanned { get; }
    public string? Condition { get; }
    public bool IncludeLazy { get; }
    /// <summary>
    /// When set, this service is grouped into its own <c>Add{Module}Module()</c> extension method
    /// and is NOT included in the main <c>AddAutoWireServices()</c> call.
    /// </summary>
    public string? Module { get; }
    /// <summary>
    /// When set, the generated code reads <c>configuration?["AutoWire:Lifetime:" + ConfigKey]</c> at
    /// runtime and switches between Scoped/Singleton/Transient based on the value, falling back to
    /// <see cref="Lifetime"/> when the key is absent or unrecognized.
    /// </summary>
    public string? ConfigKey { get; }
    /// <summary>Kept so diagnostics get a real source location that honours .editorconfig severity (compared by reference).</summary>
    public SyntaxTree? SourceTree { get; }
    public string SourceFilePath { get; }
    public TextSpan SourceSpan { get; }
    public LinePositionSpan SourceLineSpan { get; }
    public bool HasSourceLocation { get; }

    public RegistrationInfo(
        string implementationType,
        ImmutableArray<string> serviceTypes,
        string lifetime,
        string? keyExpression,
        bool isOpenGeneric = false,
        DuplicateStrategy duplicateStrategy = DuplicateStrategy.Add,
        bool includeSelf = false,
        string? profile = null,
        bool isScanned = false,
        string? condition = null,
        bool includeLazy = false,
        string? module = null,
        string? configKey = null,
        Location? sourceLocation = null)
    {
        ImplementationType = implementationType;
        ServiceTypes = serviceTypes;
        Lifetime = lifetime;
        KeyExpression = keyExpression;
        IsOpenGeneric = isOpenGeneric;
        DuplicateStrategy = duplicateStrategy;
        IncludeSelf = includeSelf;
        Profile = profile;
        IsScanned = isScanned;
        Condition = condition;
        IncludeLazy = includeLazy;
        Module = module;
        ConfigKey = configKey;

        SourceTree = sourceLocation?.SourceTree;
        var mapped = sourceLocation?.GetLineSpan();
        SourceFilePath = mapped?.Path ?? string.Empty;
        SourceSpan = sourceLocation?.SourceSpan ?? default;
        SourceLineSpan = mapped?.Span ?? default;
        HasSourceLocation = sourceLocation is not null && sourceLocation != Location.None;
    }

    public override bool Equals(object? obj) =>
        obj is RegistrationInfo other &&
        ImplementationType == other.ImplementationType &&
        SequenceEqual(ServiceTypes, other.ServiceTypes) &&
        Lifetime == other.Lifetime &&
        KeyExpression == other.KeyExpression &&
        IsOpenGeneric == other.IsOpenGeneric &&
        DuplicateStrategy == other.DuplicateStrategy &&
        IncludeSelf == other.IncludeSelf &&
        Profile == other.Profile &&
        IsScanned == other.IsScanned &&
        Condition == other.Condition &&
        IncludeLazy == other.IncludeLazy &&
        Module == other.Module &&
        ConfigKey == other.ConfigKey &&
        ReferenceEquals(SourceTree, other.SourceTree) &&
        SourceFilePath == other.SourceFilePath &&
        SourceSpan.Equals(other.SourceSpan) &&
        HasSourceLocation == other.HasSourceLocation;

    public override int GetHashCode()
    {
        unchecked
        {
            var h = ImplementationType.GetHashCode();
            h = h * 397 ^ Lifetime.GetHashCode();
            h = h * 397 ^ (KeyExpression?.GetHashCode() ?? 0);
            h = h * 397 ^ IsOpenGeneric.GetHashCode();
            h = h * 397 ^ DuplicateStrategy.GetHashCode();
            h = h * 397 ^ IncludeSelf.GetHashCode();
            h = h * 397 ^ (Profile?.GetHashCode() ?? 0);
            h = h * 397 ^ IsScanned.GetHashCode();
            h = h * 397 ^ (Condition?.GetHashCode() ?? 0);
            h = h * 397 ^ IncludeLazy.GetHashCode();
            h = h * 397 ^ (Module?.GetHashCode() ?? 0);
            h = h * 397 ^ (ConfigKey?.GetHashCode() ?? 0);
            h = h * 397 ^ (SourceFilePath?.GetHashCode() ?? 0);
            h = h * 397 ^ SourceSpan.GetHashCode();
            h = h * 397 ^ HasSourceLocation.GetHashCode();
            foreach (var s in ServiceTypes)
                h = h * 397 ^ s.GetHashCode();
            return h;
        }
    }

    public Location GetLocation() =>
        !HasSourceLocation
            ? Location.None
            : SourceTree is not null
                ? Location.Create(SourceTree, SourceSpan)
                : Location.Create(SourceFilePath, SourceSpan, SourceLineSpan);

    private static bool SequenceEqual(ImmutableArray<string> a, ImmutableArray<string> b)
    {
        if (a.Length != b.Length) return false;
        for (var i = 0; i < a.Length; i++)
            if (a[i] != b[i]) return false;
        return true;
    }
}
