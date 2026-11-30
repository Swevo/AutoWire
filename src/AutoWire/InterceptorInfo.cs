namespace AutoWire;

internal sealed class InterceptorInfo
{
    public string InterceptorType { get; }
    public string ServiceType { get; }
    public string Lifetime { get; }
    public string ProxyClassName { get; }

    /// <summary>Fully rendered proxy class source; part of equality so interface changes regenerate the proxy.</summary>
    public string ProxySource { get; }

    /// <summary>Whether the consumer's <c>ServiceDescriptor</c> exposes <c>IsKeyedService</c> (DI 8+).</summary>
    public bool SupportsKeyedServices { get; }

    public InterceptorInfo(
        string interceptorType,
        string serviceType,
        string lifetime,
        string proxyClassName,
        string proxySource,
        bool supportsKeyedServices)
    {
        InterceptorType = interceptorType;
        ServiceType = serviceType;
        Lifetime = lifetime;
        ProxyClassName = proxyClassName;
        ProxySource = proxySource;
        SupportsKeyedServices = supportsKeyedServices;
    }

    public override bool Equals(object? obj) =>
        obj is InterceptorInfo other &&
        InterceptorType == other.InterceptorType &&
        ServiceType == other.ServiceType &&
        Lifetime == other.Lifetime &&
        ProxyClassName == other.ProxyClassName &&
        ProxySource == other.ProxySource &&
        SupportsKeyedServices == other.SupportsKeyedServices;

    public override int GetHashCode()
    {
        unchecked
        {
            var h = InterceptorType.GetHashCode();
            h = h * 397 ^ ServiceType.GetHashCode();
            h = h * 397 ^ Lifetime.GetHashCode();
            h = h * 397 ^ ProxySource.GetHashCode();
            return h;
        }
    }
}
