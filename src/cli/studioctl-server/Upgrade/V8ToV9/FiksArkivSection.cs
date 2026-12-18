using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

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

    private static readonly HashSet<string> _optionMethods = new(StringComparer.Ordinal)
    {
        "Configure",
        "ConfigureAll",
        "PostConfigure",
        "PostConfigureAll",
        "AddOptions",
    };

    private FiksArkivSection(string? name, Evidence? namedAt, Evidence? configuredAt)
    {
        Name = name;
        NamedAt = namedAt;
        ConfiguredAt = configuredAt;
    }

    /// <summary>
    /// The path of the section, or <c>null</c> when the code names it with something other than a text the upgrade
    /// can read, such as a variable, or names more than one.
    /// </summary>
    public string? Name { get; }

    /// <summary>Where the code names the section, or <c>null</c> when it names none.</summary>
    public Evidence? NamedAt { get; }

    /// <summary>
    /// Where the code sets the settings itself, with a delegate or as options, or <c>null</c> when it does not. The
    /// section does not tell all of them then.
    /// </summary>
    public Evidence? ConfiguredAt { get; }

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
        Evidence? configuredAt = code.SelectMany(file =>
                file.Root.DescendantNodes()
                    .OfType<InvocationExpressionSyntax>()
                    .Where(call => ConfiguresInCode(call, file.Semantics))
                    .Select(call => CSharpFile.At(file.Path, call, V8Settings.FiksArkivSection))
            )
            .FirstOrDefault();
        foreach (var file in code)
        {
            foreach (var call in file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (Named(call, file.Semantics, names, declared) is not var (method, section))
                    continue;

                var where = CSharpFile.At(file.Path, call, method);
                // Configuration takes the section of the call that runs last, which the order of files does not tell.
                if (
                    section is null
                    || named is not null && !string.Equals(named, section, StringComparison.OrdinalIgnoreCase)
                )
                    return new FiksArkivSection(null, where, configuredAt);
                named = section;
                namedAt ??= where;
            }
        }

        return new FiksArkivSection(named ?? V8Settings.FiksArkivSection, namedAt, configuredAt);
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
            var value = ApiUses.Argument(call.ArgumentList.Arguments, SectionParameter, parameter.Ordinal) is { } given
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
        var argument =
            ApiUses.Argument(call.ArgumentList.Arguments, SectionParameter)
            ?? call.ArgumentList.Arguments.LastOrDefault();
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

    private static bool ConfiguresInCode(InvocationExpressionSyntax call, SemanticModel? semantics)
    {
        var method = call.Expression switch
        {
            MemberAccessExpressionSyntax access => access.Name,
            MemberBindingExpressionSyntax binding => binding.Name,
            SimpleNameSyntax simple => simple,
            _ => null,
        };
        if (method is GenericNameSyntax { TypeArgumentList.Arguments: [var options] } generic)
            return _optionMethods.Contains(generic.Identifier.Text)
                && options.DescendantTokens().Last().ValueText == V8Settings.FiksArkivSection;
        if (method is null || !_methods.Contains(method.Identifier.Text) || call.ArgumentList.Arguments.Count == 0)
            return false;
        return semantics?.GetSymbolInfo(call).Symbol is IMethodSymbol symbol
            ? IsLibrary(symbol) && symbol.Parameters.All(parameter => parameter.Name != SectionParameter)
            : call.ArgumentList.Arguments.Any(argument => argument.Expression is AnonymousFunctionExpressionSyntax);
    }

    private static bool IsLibrary(ISymbol symbol) =>
        _methods.Contains(symbol.Name) && symbol.ContainingAssembly?.Name == Library;
}
