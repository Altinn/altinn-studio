using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// The section of the app's configuration that v8 binds the settings of Fiks Arkiv from. It is
/// <c>FiksArkivSettings</c> unless the code names another with <c>WithFiksArkivConfig("...")</c> or
/// <c>ConfigureFiksArkiv("...")</c>. The overloads that take a delegate configure in code and name no section.
/// </summary>
internal sealed class FiksArkivSection
{
    private const string Library = "Altinn.App.Clients.Fiks";
    private const string Extensions = Library + ".Extensions";
    private const string Configuration = Library + ".Configuration";
    private const string SectionParameter = "configSectionPath";
    private static readonly HashSet<string> _methods = new(StringComparer.Ordinal)
    {
        "WithFiksArkivConfig",
        "ConfigureFiksArkiv",
    };

    private FiksArkivSection(string? name, Evidence? namedAt)
    {
        Name = name;
        NamedAt = namedAt;
    }

    /// <summary>
    /// The path of the section, or <c>null</c> when the code names it with something other than a text the upgrade
    /// can read, such as a variable, or names more than one.
    /// </summary>
    public string? Name { get; }

    /// <summary>Where the code names the section, or <c>null</c> when it names none.</summary>
    public Evidence? NamedAt { get; }

    /// <summary>The section, as the code of the app before the upgrade names it.</summary>
    public static FiksArkivSection Of(ValueList<CSharpSource> code)
    {
        var names = CSharpNames.Of(code.Select(file => file.Root));
        // A method of the app with the name could be called in place of the library's.
        var declared = code.Any(file =>
            file.Root.DescendantNodes()
                .OfType<MethodDeclarationSyntax>()
                .Any(method => _methods.Contains(method.Identifier.Text))
        );

        string? named = null;
        Evidence? namedAt = null;
        foreach (var file in code)
        {
            foreach (var call in file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (Named(call, file.Semantics, names, declared) is not var (method, section))
                    continue;

                var where = new Evidence(
                    file.Path,
                    call.GetLocation().GetLineSpan().StartLinePosition.Line + 1,
                    method
                );
                // Configuration takes the section of the call that runs last, which the order of files does not tell.
                if (
                    section is null
                    || named is not null && !string.Equals(named, section, StringComparison.OrdinalIgnoreCase)
                )
                    return new FiksArkivSection(null, where);
                named = section;
                namedAt ??= where;
            }
        }

        return new FiksArkivSection(named ?? V8Settings.FiksArkivSection, namedAt);
    }

    // A call that names the section: the method, and the section when it can be read. Null for a call that names
    // none.
    private static (string Method, string? Section)? Named(
        InvocationExpressionSyntax call,
        SemanticModel? semantics,
        CSharpNames names,
        bool declared
    )
    {
        var (receiver, method) = call.Expression switch
        {
            MemberAccessExpressionSyntax access => (access.Expression, access.Name),
            MemberBindingExpressionSyntax binding => (null, binding.Name),
            SimpleNameSyntax simple => (null, simple),
            _ => ((ExpressionSyntax?)null, (SimpleNameSyntax?)null),
        };
        if (method is null || !_methods.Contains(method.Identifier.Text))
            return null;
        var name = method.Identifier.Text;

        if (semantics is not null)
        {
            var info = semantics.GetSymbolInfo(call);
            if (info.Symbol is not IMethodSymbol symbol)
                return info.CandidateSymbols.Any(IsLibrary) ? (name, null) : null;
            if (!IsLibrary(symbol))
                return null;
            if (symbol.Parameters.FirstOrDefault(parameter => parameter.Name == SectionParameter) is not { } parameter)
                return null;
            var value = Argument(call, parameter.Ordinal) is { } given
                ? semantics.GetConstantValue(given.Expression)
                : default;
            return (name, value is { HasValue: true, Value: string section } ? section : null);
        }

        var library =
            !declared
            && (
                names.Imports(call, Extensions)
                || names.Imports(call, Configuration)
                || receiver is not null && names.Refers(receiver, Extensions + ".ServiceCollectionExtensions")
            );
        if (!library)
            return (name, null);

        // The section is the last argument, of the extension method and of the builder's method alike.
        var argument = Argument(call, -1) ?? call.ArgumentList.Arguments.LastOrDefault();
        return argument?.Expression switch
        {
            AnonymousFunctionExpressionSyntax => null,
            LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.StringLiteralExpression) => (
                name,
                literal.Token.ValueText
            ),
            _ => (name, null),
        };
    }

    private static bool IsLibrary(ISymbol symbol) =>
        _methods.Contains(symbol.Name) && symbol.ContainingAssembly?.Name == Library;

    // The argument given for the section: by its name, or else at its place.
    private static ArgumentSyntax? Argument(InvocationExpressionSyntax call, int position)
    {
        var arguments = call.ArgumentList.Arguments;
        return arguments.FirstOrDefault(argument => argument.NameColon?.Name.Identifier.Text == SectionParameter)
            ?? (
                position >= 0 && position < arguments.Count && arguments[position].NameColon is null
                    ? arguments[position]
                    : null
            );
    }
}
