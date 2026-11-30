using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace AutoWire;

/// <summary>
/// Equatable wrapper around a diagnostic, safe to pass through Roslyn incremental pipelines.
/// </summary>
/// <remarks>
/// The originating <see cref="SyntaxTree"/> is kept so the reported diagnostic has a real source location.
/// Without it the diagnostic would be an external-file location, which the compiler cannot match to
/// <c>.editorconfig</c> sections, so <c>dotnet_diagnostic.AWxxx.severity</c> would be ignored.
/// The tree is compared by reference: an unchanged document keeps the same tree, so caching still works,
/// and an edited document never replays a diagnostic pointing at a stale tree.
/// </remarks>
internal sealed class DiagnosticInfo
{
    private readonly string _id;
    private readonly string[] _messageArgs;
    private readonly SyntaxTree? _tree;
    private readonly string _filePath;
    private readonly TextSpan _sourceSpan;
    private readonly LinePositionSpan _lineSpan;

    public DiagnosticInfo(string id, Location location, string[] messageArgs)
    {
        _id = id;
        _messageArgs = messageArgs;
        _tree = location.SourceTree;
        var mapped = location.GetLineSpan();
        _filePath = mapped.Path ?? string.Empty;
        _sourceSpan = location.SourceSpan;
        _lineSpan = mapped.Span;
    }

    public Diagnostic Create(DiagnosticDescriptor descriptor) =>
        Diagnostic.Create(
            descriptor,
            _tree is not null
                ? Location.Create(_tree, _sourceSpan)
                : Location.Create(_filePath, _sourceSpan, _lineSpan),
            _messageArgs);

    public override bool Equals(object? obj) =>
        obj is DiagnosticInfo other &&
        _id == other._id &&
        ReferenceEquals(_tree, other._tree) &&
        _filePath == other._filePath &&
        _sourceSpan == other._sourceSpan;

    public override int GetHashCode()
    {
        unchecked
        {
            var h = _id?.GetHashCode() ?? 0;
            h = h * 397 ^ (_filePath?.GetHashCode() ?? 0);
            h = h * 397 ^ _sourceSpan.GetHashCode();
            return h;
        }
    }
}