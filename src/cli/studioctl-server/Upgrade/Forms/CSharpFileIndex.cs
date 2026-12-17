using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.Forms;

/// <summary>
/// A cached summary of the identifier tokens, disabled preprocessor text, using aliases, and XML doc references
/// present in a single syntax tree root, so C# migrations and detectors can skip trees that cannot match without
/// repeatedly walking every node and trivia.
/// </summary>
internal sealed partial class CSharpFileIndex
{
    private static readonly ConditionalWeakTable<SyntaxNode, CSharpFileIndex> _cache = new();

    private readonly SyntaxNode _root;
    private readonly HashSet<string> _identifiers;
    private string[]? _unescapedDisabledTexts;
    private bool? _hasXmlCref;

    private CSharpFileIndex(
        SyntaxNode root,
        HashSet<string> identifiers,
        bool hasUsingAlias,
        bool hasImplicitObjectCreation
    )
    {
        _root = root;
        _identifiers = identifiers;
        HasUsingAlias = hasUsingAlias;
        HasImplicitObjectCreation = hasImplicitObjectCreation;
    }

    public static CSharpFileIndex Of(SyntaxNode root) => _cache.GetValue(root, Scan);

    /// <summary>Whether the file declares any aliased <c>using Alias = ...;</c> directive.</summary>
    public bool HasUsingAlias { get; }

    /// <summary>Whether the tree contains any target-typed <c>new(...)</c> expression.</summary>
    public bool HasImplicitObjectCreation { get; }

    /// <summary>Whether the syntax tree contains any identifier token with <paramref name="name"/> as its value text.</summary>
    public bool HasIdentifier(string name) => _identifiers.Contains(name);

    /// <summary>Whether the syntax tree contains any identifier token in <paramref name="names"/>.</summary>
    public bool HasAnyIdentifier(IReadOnlySet<string> names)
    {
        if (names.Count == 0 || _identifiers.Count == 0)
            return false;
        if (names.Count <= _identifiers.Count)
        {
            foreach (var name in names)
            {
                if (_identifiers.Contains(name))
                    return true;
            }
            return false;
        }
        foreach (var id in _identifiers)
        {
            if (names.Contains(id))
                return true;
        }
        return false;
    }

    /// <summary>Whether the syntax tree contains any identifier token in <paramref name="names"/>.</summary>
    public bool HasAnyIdentifier(ReadOnlySpan<string> names)
    {
        if (_identifiers.Count == 0)
            return false;
        foreach (var name in names)
        {
            if (_identifiers.Contains(name))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Whether every dotted segment of <paramref name="namespace"/> appears as an identifier token in the tree.
    /// Checked right-to-left so the most specific trailing segment rejects non-matching files on the first lookup.
    /// </summary>
    public bool HasNamespaceTokens(string @namespace)
    {
        if (_identifiers.Count == 0 || @namespace.Length == 0)
            return false;
        var lookup = _identifiers.GetAlternateLookup<ReadOnlySpan<char>>();
        var span = @namespace.AsSpan();
        var end = span.Length;
        while (end > 0)
        {
            var dot = span[..end].LastIndexOf('.');
            var segment = dot >= 0 ? span[(dot + 1)..end] : span[..end];
            if (!lookup.Contains(segment))
                return false;
            end = dot;
        }
        return true;
    }

    /// <summary>Whether the tree has any <see cref="SyntaxKind.DisabledTextTrivia"/>.</summary>
    public bool HasDisabledText => _root.ContainsDirectives && UnescapedDisabledTexts.Length > 0;

    /// <summary>
    /// Every <see cref="SyntaxKind.DisabledTextTrivia"/> in the tree with C# Unicode escapes decoded, computed once
    /// when the tree contains preprocessor directives.
    /// </summary>
    public string[] UnescapedDisabledTexts
    {
        get
        {
            if (_unescapedDisabledTexts is { } cached)
                return cached;
            if (!_root.ContainsDirectives)
                return _unescapedDisabledTexts = [];

            List<string>? texts = null;
            foreach (var trivia in _root.DescendantTrivia(descendIntoTrivia: true))
            {
                if (!trivia.IsKind(SyntaxKind.DisabledTextTrivia))
                    continue;
                texts ??= [];
                texts.Add(UnicodeEscape().Replace(trivia.ToString(), Unescaped));
            }
            return _unescapedDisabledTexts = texts is null ? [] : [.. texts];
        }
    }

    /// <summary>Whether the tree has any XML documentation <c>cref</c> attribute.</summary>
    public bool HasXmlCref
    {
        get
        {
            if (_hasXmlCref is { } cached)
                return cached;
            if (!_root.HasStructuredTrivia)
            {
                _hasXmlCref = false;
                return false;
            }
            foreach (var trivia in _root.DescendantTrivia(descendIntoTrivia: false))
            {
                if (
                    trivia.Kind()
                        is SyntaxKind.SingleLineDocumentationCommentTrivia
                            or SyntaxKind.MultiLineDocumentationCommentTrivia
                    && trivia.GetStructure() is { } structure
                    && structure.DescendantNodes().OfType<XmlCrefAttributeSyntax>().Any()
                )
                {
                    _hasXmlCref = true;
                    return true;
                }
            }
            _hasXmlCref = false;
            return false;
        }
    }

    private static CSharpFileIndex Scan(SyntaxNode root)
    {
        var identifiers = new HashSet<string>(StringComparer.Ordinal);
        var prevWasNew = false;
        var hasImplicitNew = false;
        foreach (var token in root.DescendantTokens())
        {
            var kind = token.Kind();
            if (kind == SyntaxKind.IdentifierToken)
                identifiers.Add(token.ValueText);
            else if (prevWasNew && kind == SyntaxKind.OpenParenToken)
                hasImplicitNew = true;
            prevWasNew = kind == SyntaxKind.NewKeyword;
        }
        return new CSharpFileIndex(root, identifiers, FindUsingAlias(root), hasImplicitNew);
    }

    private static bool FindUsingAlias(SyntaxNode node)
    {
        switch (node)
        {
            case CompilationUnitSyntax unit:
                foreach (var directive in unit.Usings)
                {
                    if (directive.Alias is not null)
                        return true;
                }
                foreach (var member in unit.Members)
                {
                    if (member is BaseNamespaceDeclarationSyntax ns && FindUsingAlias(ns))
                        return true;
                }
                return false;
            case BaseNamespaceDeclarationSyntax ns:
                foreach (var directive in ns.Usings)
                {
                    if (directive.Alias is not null)
                        return true;
                }
                foreach (var member in ns.Members)
                {
                    if (member is BaseNamespaceDeclarationSyntax nested && FindUsingAlias(nested))
                        return true;
                }
                return false;
            default:
                return false;
        }
    }

    [GeneratedRegex(@"\\(?:u[0-9A-Fa-f]{4}|U[0-9A-Fa-f]{8})")]
    private static partial Regex UnicodeEscape();

    private static string Unescaped(Match escape)
    {
        var code = uint.Parse(escape.ValueSpan[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return code is > 0x10FFFF or (>= 0xD800 and <= 0xDFFF) ? escape.Value : char.ConvertFromUtf32((int)code);
    }
}
