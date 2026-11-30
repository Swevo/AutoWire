using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace AutoWire;

/// <summary>
/// Renders the <c>file sealed</c> proxy class for an <c>[Interceptor]</c> target interface. Every abstract instance
/// member is implemented explicitly, so overloads, inherited interfaces and generic constraints are honoured without
/// restating accessibility. Interceptable methods are routed through the interceptor; everything else (properties,
/// events, ref/out/in or ref-struct signatures) is forwarded directly to the inner service.
/// </summary>
internal static class InterceptorProxyEmitter
{
    internal const string InvocationClassName = "AutoWire_Invocation";

    private static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <summary>Methods whose arguments and return value can be boxed into an <c>IAutoWireInvocation</c>.</summary>
    internal static bool IsInterceptable(IMethodSymbol method)
    {
        if (method.ReturnsByRef || method.ReturnsByRefReadonly || !IsBoxable(method.ReturnType, method.ReturnsVoid))
            return false;

        foreach (var p in method.Parameters)
            if (p.RefKind != RefKind.None || !IsBoxable(p.Type, isVoid: false))
                return false;

        return true;
    }

    /// <summary>Abstract instance methods the proxy must implement, including those of inherited interfaces.</summary>
    internal static IEnumerable<IMethodSymbol> GetProxiedMethods(INamedTypeSymbol serviceType) =>
        GetAbstractMembers(serviceType).OfType<IMethodSymbol>().Where(static m => m.MethodKind == MethodKind.Ordinary);

    internal static string Render(INamedTypeSymbol serviceType, string serviceFqn, string interceptorFqn, string proxyClassName)
    {
        var sb = new StringBuilder();
        sb.AppendLine();
        sb.AppendLine($"file sealed class {proxyClassName} : {serviceFqn}");
        sb.AppendLine("{");
        sb.AppendLine($"    private readonly {interceptorFqn} _interceptor;");
        sb.AppendLine($"    private readonly {serviceFqn}? _inner;");
        sb.AppendLine();
        sb.AppendLine($"    public {proxyClassName}({interceptorFqn} interceptor, {serviceFqn}? inner)");
        sb.AppendLine("    {");
        sb.AppendLine("        _interceptor = interceptor;");
        sb.AppendLine("        _inner = inner;");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine($"    private {serviceFqn} Inner => _inner ?? throw new global::System.InvalidOperationException(");
        sb.AppendLine($"        \"No inner implementation of {Escape(serviceFqn.Replace("global::", ""))} was registered before the AutoWire registration method ran, so [Interceptor] proxy '{proxyClassName}' cannot proceed.\");");

        foreach (var member in GetAbstractMembers(serviceType))
        {
            switch (member)
            {
                case IMethodSymbol { MethodKind: MethodKind.Ordinary } method:
                    if (IsInterceptable(method))
                        EmitInterceptedMethod(sb, method);
                    else
                        EmitForwardedMethod(sb, method);
                    break;
                case IPropertySymbol property:
                    EmitForwardedProperty(sb, property);
                    break;
                case IEventSymbol @event:
                    EmitForwardedEvent(sb, @event);
                    break;
            }
        }

        sb.AppendLine("}");
        return sb.ToString();
    }

    /// <summary>The <c>IAutoWireInvocation</c> implementation shared by every proxy in the generated file.</summary>
    internal static void EmitInvocationClass(StringBuilder sb)
    {
        sb.AppendLine();
        sb.AppendLine($"file sealed class {InvocationClassName} : global::AutoWire.IAutoWireInvocation");
        sb.AppendLine("{");
        sb.AppendLine($"    private readonly global::System.Func<{InvocationClassName}, object?> _proceed;");
        sb.AppendLine();
        sb.AppendLine($"    public {InvocationClassName}(string methodName, object?[] arguments, global::System.Func<{InvocationClassName}, object?> proceed)");
        sb.AppendLine("    {");
        sb.AppendLine("        MethodName = methodName;");
        sb.AppendLine("        Arguments = arguments;");
        sb.AppendLine("        _proceed = proceed;");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine("    public string MethodName { get; }");
        sb.AppendLine("    public object?[] Arguments { get; }");
        sb.AppendLine("    public object? ReturnValue { get; set; }");
        sb.AppendLine("    public void Proceed() => ReturnValue = _proceed(this);");
        sb.AppendLine("}");
    }

    /// <summary>
    /// Emits the helper that swaps the existing registration of a service for its proxy. The inner registration is
    /// preserved (re-registered under its implementation type with its original lifetime) so the proxy wraps it.
    /// </summary>
    internal static void EmitRegistrationHelper(StringBuilder sb, bool supportsKeyedServices)
    {
        const string Di = "global::Microsoft.Extensions.DependencyInjection";
        var keyedFilter = supportsKeyedServices ? " && !__d.IsKeyedService" : "";
        sb.AppendLine();
        sb.AppendLine("file static class AutoWire_InterceptorRegistration");
        sb.AppendLine("{");
        sb.AppendLine($"    public static void Add<TService>({Di}.IServiceCollection services, {Di}.ServiceLifetime lifetime,");
        sb.AppendLine("        global::System.Func<global::System.IServiceProvider, TService?, TService> createProxy)");
        sb.AppendLine("        where TService : class");
        sb.AppendLine("    {");
        sb.AppendLine($"        {Di}.ServiceDescriptor? __inner = null;");
        sb.AppendLine("        for (var __i = services.Count - 1; __i >= 0; __i--)");
        sb.AppendLine("        {");
        sb.AppendLine("            var __d = services[__i];");
        sb.AppendLine($"            if (__d.ServiceType == typeof(TService){keyedFilter})");
        sb.AppendLine("            {");
        sb.AppendLine("                __inner = __d;");
        sb.AppendLine("                services.RemoveAt(__i);");
        sb.AppendLine("                break;");
        sb.AppendLine("            }");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        global::System.Func<global::System.IServiceProvider, TService?> resolveInner = static _ => null;");
        sb.AppendLine("        if (__inner?.ImplementationInstance is TService __instance)");
        sb.AppendLine("        {");
        sb.AppendLine("            resolveInner = _ => __instance;");
        sb.AppendLine("        }");
        sb.AppendLine("        else if (__inner?.ImplementationFactory is { } __factory)");
        sb.AppendLine("        {");
        sb.AppendLine("            resolveInner = sp => (TService)__factory(sp);");
        sb.AppendLine("        }");
        sb.AppendLine("        else if (__inner?.ImplementationType is { } __type)");
        sb.AppendLine("        {");
        sb.AppendLine($"            services.Add({Di}.ServiceDescriptor.Describe(__type, __inner.ImplementationType, __inner.Lifetime));");
        sb.AppendLine("            resolveInner = sp => (TService)sp.GetRequiredService(__type);");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine($"        services.Add({Di}.ServiceDescriptor.Describe(typeof(TService), sp => createProxy(sp, resolveInner(sp)), lifetime));");
        sb.AppendLine("    }");
        sb.AppendLine("}");
    }

    private static IEnumerable<ISymbol> GetAbstractMembers(INamedTypeSymbol serviceType) =>
        new[] { serviceType }.Concat(serviceType.AllInterfaces)
            .SelectMany(static i => i.GetMembers())
            .Where(static m => m.IsAbstract && !m.IsStatic);

    private static void EmitInterceptedMethod(StringBuilder sb, IMethodSymbol method)
    {
        var returnType = method.ReturnsVoid ? "void" : method.ReturnType.ToDisplayString(TypeFormat);
        var call = $"Inner.{Identifier(method.Name)}{TypeArgumentList(method)}";
        var castArgs = string.Join(", ", method.Parameters.Select(static (p, i) =>
            $"({p.Type.ToDisplayString(TypeFormat)})__i.Arguments[{i}]!"));
        var boxedArgs = string.Join(", ", method.Parameters.Select(static p => Identifier(p.Name)));

        sb.AppendLine();
        sb.AppendLine($"    {returnType} {ExplicitName(method)}{TypeParameterList(method)}({ParameterList(method)}){DefaultConstraints(method)}");
        sb.AppendLine("    {");
        sb.AppendLine($"        var __inv = new {InvocationClassName}(\"{method.Name}\", new object?[] {{ {boxedArgs} }},");
        sb.AppendLine(method.ReturnsVoid
            ? $"            __i => {{ {call}({castArgs}); return null; }});"
            : $"            __i => {call}({castArgs}));");
        sb.AppendLine("        _interceptor.Intercept(__inv);");

        if (!method.ReturnsVoid)
            sb.AppendLine($"        {ReturnStatement(method.ReturnType)}");

        sb.AppendLine("    }");
    }

    private static string ReturnStatement(ITypeSymbol returnType)
    {
        const string Tasks = "global::System.Threading.Tasks";
        var original = returnType.OriginalDefinition.ToDisplayString();
        var resultType = returnType is INamedTypeSymbol { TypeArguments.Length: 1 } named
            ? named.TypeArguments[0].ToDisplayString(TypeFormat)
            : null;

        return original switch
        {
            "System.Threading.Tasks.Task" =>
                $"return __inv.ReturnValue as {Tasks}.Task ?? {Tasks}.Task.CompletedTask;",
            "System.Threading.Tasks.ValueTask" =>
                $"return __inv.ReturnValue switch {{ {Tasks}.ValueTask __vt => __vt, {Tasks}.Task __t => new {Tasks}.ValueTask(__t), _ => default }};",
            "System.Threading.Tasks.Task<TResult>" =>
                $"return __inv.ReturnValue switch {{ {Tasks}.Task<{resultType}> __t => __t, null => {Tasks}.Task.FromResult<{resultType}>(default!), var __r => {Tasks}.Task.FromResult(({resultType})__r) }};",
            "System.Threading.Tasks.ValueTask<TResult>" =>
                $"return __inv.ReturnValue switch {{ {Tasks}.ValueTask<{resultType}> __vt => __vt, {Tasks}.Task<{resultType}> __t => new {Tasks}.ValueTask<{resultType}>(__t), null => default, var __r => new {Tasks}.ValueTask<{resultType}>(({resultType})__r) }};",
            _ =>
                $"return __inv.ReturnValue is null ? default! : ({returnType.ToDisplayString(TypeFormat)})__inv.ReturnValue;",
        };
    }

    private static void EmitForwardedMethod(StringBuilder sb, IMethodSymbol method)
    {
        var refPrefix = method.ReturnsByRefReadonly ? "ref readonly " : method.ReturnsByRef ? "ref " : "";
        var returnType = method.ReturnsVoid ? "void" : method.ReturnType.ToDisplayString(TypeFormat);
        var args = string.Join(", ", method.Parameters.Select(static p => ArgumentModifier(p.RefKind) + Identifier(p.Name)));
        var returnRef = method.ReturnsByRef || method.ReturnsByRefReadonly ? "ref " : "";

        sb.AppendLine();
        sb.AppendLine($"    {refPrefix}{returnType} {ExplicitName(method)}{TypeParameterList(method)}({ParameterList(method)}){DefaultConstraints(method)}");
        sb.AppendLine($"        => {returnRef}Inner.{Identifier(method.Name)}{TypeArgumentList(method)}({args});");
    }

    private static void EmitForwardedProperty(StringBuilder sb, IPropertySymbol property)
    {
        var type = property.Type.ToDisplayString(TypeFormat);
        var refPrefix = property.ReturnsByRefReadonly ? "ref readonly " : property.ReturnsByRef ? "ref " : "";
        string name, target;
        if (property.IsIndexer)
        {
            name = $"{property.ContainingType.ToDisplayString(TypeFormat)}.this[{ParameterList(property.Parameters)}]";
            target = $"Inner[{string.Join(", ", property.Parameters.Select(static p => ArgumentModifier(p.RefKind) + Identifier(p.Name)))}]";
        }
        else
        {
            name = $"{property.ContainingType.ToDisplayString(TypeFormat)}.{Identifier(property.Name)}";
            target = $"Inner.{Identifier(property.Name)}";
        }

        sb.AppendLine();
        sb.AppendLine($"    {refPrefix}{type} {name}");
        sb.AppendLine("    {");
        if (property.GetMethod is not null)
            sb.AppendLine($"        get => {(refPrefix.Length > 0 ? "ref " : "")}{target};");
        if (property.SetMethod is { IsInitOnly: true })
            sb.AppendLine($"        init => throw new global::System.NotSupportedException(\"Init-only members cannot be forwarded by an AutoWire interceptor proxy.\");");
        else if (property.SetMethod is not null)
            sb.AppendLine($"        set => {target} = value;");
        sb.AppendLine("    }");
    }

    private static void EmitForwardedEvent(StringBuilder sb, IEventSymbol @event)
    {
        var name = Identifier(@event.Name);
        sb.AppendLine();
        sb.AppendLine($"    event {@event.Type.ToDisplayString(TypeFormat)} {@event.ContainingType.ToDisplayString(TypeFormat)}.{name}");
        sb.AppendLine("    {");
        sb.AppendLine($"        add => Inner.{name} += value;");
        sb.AppendLine($"        remove => Inner.{name} -= value;");
        sb.AppendLine("    }");
    }

    private static bool IsBoxable(ITypeSymbol type, bool isVoid) =>
        isVoid || (!type.IsRefLikeType && type.TypeKind is not (TypeKind.Pointer or TypeKind.FunctionPointer));

    private static string ExplicitName(IMethodSymbol method) =>
        $"{method.ContainingType.ToDisplayString(TypeFormat)}.{Identifier(method.Name)}";

    private static string TypeParameterList(IMethodSymbol method) =>
        method.IsGenericMethod ? "<" + string.Join(", ", method.TypeParameters.Select(static t => Identifier(t.Name))) + ">" : "";

    private static string TypeArgumentList(IMethodSymbol method) => TypeParameterList(method);

    /// <summary>
    /// Explicit implementations inherit the interface's constraints, but <c>T?</c> on an unconstrained type
    /// parameter is only read as a nullable reference/default when <c>class</c> or <c>default</c> is restated.
    /// </summary>
    private static string DefaultConstraints(IMethodSymbol method)
    {
        var sb = new StringBuilder();
        foreach (var t in method.TypeParameters)
        {
            if (t.HasValueTypeConstraint || t.HasUnmanagedTypeConstraint) continue;
            sb.Append(t.HasReferenceTypeConstraint
                ? $" where {Identifier(t.Name)} : class{(t.ReferenceTypeConstraintNullableAnnotation == NullableAnnotation.Annotated ? "?" : "")}"
                : $" where {Identifier(t.Name)} : default");
        }
        return sb.ToString();
    }

    private static string ParameterList(IMethodSymbol method) => ParameterList(method.Parameters);

    private static string ParameterList(IEnumerable<IParameterSymbol> parameters) =>
        string.Join(", ", parameters.Select(static p =>
            $"{ParameterModifier(p.RefKind)}{p.Type.ToDisplayString(TypeFormat)} {Identifier(p.Name)}"));

    private static string ParameterModifier(RefKind refKind) => refKind switch
    {
        RefKind.Ref => "ref ",
        RefKind.Out => "out ",
        RefKind.In => "in ",
        RefKind.None => "",
        _ => "ref readonly ",
    };

    private static string ArgumentModifier(RefKind refKind) => refKind switch
    {
        RefKind.Ref => "ref ",
        RefKind.Out => "out ",
        RefKind.In => "in ",
        RefKind.None => "",
        _ => "in ",
    };

    private static string Identifier(string name) =>
        SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;

    private static string Escape(string value) => value.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
