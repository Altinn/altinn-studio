using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

/// <summary>
/// Removes arguments v9 dropped from SDK methods:
/// <list type="bullet">
/// <item>The <c>RowRemovalOption</c> argument of <c>LayoutEvaluator.RemoveHiddenData</c>,
/// <c>IInstanceDataAccessor.GetCleanAccessor</c>, <c>LayoutEvaluatorState.RemoveDataField</c> and
/// <c>IFormDataWrapper.RemoveField</c>. v9 always deletes hidden rows.</item>
/// <item>The <c>language</c> argument of <c>IValidationService.ValidateInstanceAtTask</c> and
/// <c>ValidateIncrementalFormData</c>. v9 validates and translates in the language of the data accessor.</item>
/// </list>
/// </summary>
/// <remarks>
/// <p>Runs after <see cref="AsyncSuffixApiMigration"/>, which renames <c>RemoveHiddenDataAsync</c> and adds
/// <c>evaluateRemoveWhenHidden: false</c> to its two-argument calls while the option is still there. A synchronous
/// two-argument <c>RemoveHiddenData</c> call it could not await is left for that step's report, so that each call
/// gets one report.</p>
/// <p>An argument is only removed when the semantic model binds the call to the SDK and the argument to the removed
/// parameter: one of the SDK's <c>RowRemovalOption</c> type, or one named <c>language</c>.
/// <c>DeleteRow</c> does what v9 does. Other values, and <c>GetCleanAccessor()</c> without an argument, which
/// defaulted to <c>SetToNull</c>, kept hidden rows, so the rows after them now get a lower index: those calls are
/// reported for the developer to check. A call with a <c>dynamic</c> receiver or argument, or one that does not bind
/// to a method, is reported instead of rewritten, since which argument goes to which parameter is not known. Without a
/// semantic model nothing is rewritten, since an app method or enum of the same name cannot be told apart, and the
/// calls that look like they pass a removed argument are reported. Every other reference to the SDK's
/// <c>RowRemovalOption</c>, and every app type that implements <c>IValidationService</c>, is reported, since they no
/// longer compile against v9.</p>
/// </remarks>
internal sealed class RemovedArgumentMigration
{
    private const string TypeName = "RowRemovalOption";
    private const string TypeNamespace = "Altinn.App.Core.Helpers";
    private const string ParameterName = "rowRemovalOption";
    private const string DeleteRow = "DeleteRow";
    private const string GetCleanAccessor = "GetCleanAccessor";
    private const string RemoveHiddenData = "RemoveHiddenData";
    private const string LanguageParameter = "language";

    /// <summary>The validation methods that lost their trailing <c>language</c> parameter, with their v8 arity</summary>
    private static readonly Dictionary<string, int> _validationMethods = new(StringComparer.Ordinal)
    {
        ["ValidateInstanceAtTask"] = 5,
        ["ValidateIncrementalFormData"] = 5,
    };

    private const string ValidationInterface = "IValidationService";
    private const string ValidationNamespace = "Altinn.App.Core.Internal.Validation";

    private static readonly HashSet<string> _validationTypes = new(StringComparer.Ordinal)
    {
        ValidationInterface,
        "ValidationService",
    };

    private static readonly HashSet<string> _validationInterface = new(StringComparer.Ordinal) { ValidationInterface };

    private const string RowsKeptAdvice =
        "v9 deletes hidden repeating group rows instead of keeping them, so the rows after a hidden row get a lower "
        + "index. Check code that uses row indexes from this data; ToOriginalField on the clean accessor finds the "
        + "same field in the original data.";

    private static readonly HashSet<string> _methods = new(StringComparer.Ordinal)
    {
        RemoveHiddenData,
        "RemoveHiddenDataAsync",
        GetCleanAccessor,
        "RemoveDataField",
        "RemoveField",
    };

    private readonly CSharpSourceScanner _scanner;

    public RemovedArgumentMigration(CSharpSourceScanner scanner)
    {
        _scanner = scanner;
    }

    public MigrationResult Migrate()
    {
        var rewrites = new List<(CSharpLocation Location, string Symbol, string Message)>();
        var rowsKept = new List<UpgradeFinding>();
        var unverified = new List<UpgradeFinding>();
        var languageRewrites = new List<(CSharpLocation Location, string Symbol, string Message)>();
        var languageUnverified = new List<UpgradeFinding>();
        var implementations = new List<UpgradeFinding>();
        var remaining = new List<UpgradeFinding>();

        // Snapshot: Update replaces list entries, which would invalidate a live enumerator.
        foreach (var file in _scanner.Files.ToArray())
        {
            var semanticModel = file.SemanticModel;
            implementations.AddRange(ValidationServiceImplementations(file, semanticModel));
            var removed = new List<ArgumentSyntax>();
            var reported = new HashSet<SyntaxNode>();
            var fileLanguageRewrites = new List<(CSharpLocation Location, string Symbol, string Message)>();
            var fileRewrites = new List<(CSharpLocation Location, string Symbol, string Message)>();
            var fileRowsKept = new List<UpgradeFinding>();
            foreach (var invocation in file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (CSharpSemanticQueries.InvokedName(invocation)?.Identifier.ValueText is not { } name)
                {
                    continue;
                }

                var site = file.At(invocation);
                if (_validationMethods.TryGetValue(name, out var v8Arity))
                {
                    if (semanticModel is null)
                    {
                        if (invocation.ArgumentList.Arguments.Count == v8Arity)
                        {
                            languageUnverified.Add(
                                UpgradeFinding.Manual(
                                    "csharp.rewrite.checkValidationLanguage",
                                    $"{site.Format()}: {Describe(invocation)} - if this calls IValidationService, "
                                        + "remove the language argument, which v9 removed. Validators run in the "
                                        + "Language of the data accessor.",
                                    [site.Evidence(name)]
                                )
                            );
                        }
                    }
                    else if (LanguageArgument(invocation, semanticModel) is { } languageArgument)
                    {
                        removed.Add(languageArgument);
                        fileLanguageRewrites.Add(
                            (site, name, $"{site.Format()}: removed {languageArgument.Expression} from {name}")
                        );
                    }
                    continue;
                }

                if (!_methods.Contains(name))
                {
                    continue;
                }

                // A synchronous call the Async suffix step could not await, which that step reports
                if (AsyncSuffixApiMigration.IsSyncRemoveHiddenDataCall(invocation, semanticModel))
                {
                    reported.Add(Statement(invocation));
                    continue;
                }

                if (semanticModel is null)
                {
                    if (invocation.ArgumentList.Arguments.Any(LooksLikeRowRemovalOption))
                    {
                        unverified.Add(UnverifiedRowRemovalFinding(site, name, invocation));
                        reported.Add(Statement(invocation));
                    }
                    continue;
                }

                var info = semanticModel.GetSymbolInfo(invocation);
                ImmutableArray<ISymbol> candidates = info.Symbol is { } symbol ? [symbol] : info.CandidateSymbols;
                if (candidates.Length > 0 && !candidates.Any(CSharpSemanticQueries.IsAltinnAppSymbol))
                {
                    continue;
                }

                // A dynamic receiver or argument, or a call that does not bind: which argument goes to which
                // parameter is not known
                if (
                    info.CandidateReason == CandidateReason.LateBound
                    || semanticModel.GetOperation(invocation) is IDynamicInvocationOperation
                    || candidates.FirstOrDefault() is not IMethodSymbol method
                )
                {
                    if (MayPassRowRemovalOption(invocation, candidates, semanticModel))
                    {
                        unverified.Add(UnverifiedRowRemovalFinding(site, name, invocation));
                        reported.Add(Statement(invocation));
                    }
                    continue;
                }

                if (
                    name == GetCleanAccessor
                    && invocation.ArgumentList.Arguments.Count == 0
                    && method.Parameters.Any(parameter => IsSdkRowRemovalOption(parameter.Type))
                )
                {
                    rowsKept.Add(
                        UpgradeFinding.Warning(
                            "csharp.rewrite.rowRemovalOptionRowsKept",
                            $"{site.Format()}: {GetCleanAccessor}() kept hidden rows as null in v8 - {RowsKeptAdvice}",
                            [site.Evidence(GetCleanAccessor)]
                        )
                    );
                    continue;
                }

                foreach (var argument in invocation.ArgumentList.Arguments)
                {
                    if (!IsSdkRowRemovalOption(BoundParameter(argument, method, semanticModel)?.Type))
                    {
                        continue;
                    }

                    removed.Add(argument);
                    var rewrite = $"{site.Format()}: removed {argument.Expression} from {name}";
                    if (IsDeleteRow(argument, semanticModel))
                    {
                        fileRewrites.Add((site, name, rewrite));
                    }
                    else
                    {
                        fileRowsKept.Add(
                            UpgradeFinding.Warning(
                                "csharp.rewrite.rowRemovalOptionRowsKept",
                                $"{rewrite} - {RowsKeptAdvice}",
                                [site.Evidence(name)]
                            )
                        );
                    }
                }
            }

            var current = file;
            if (removed.Count > 0)
            {
                var updated = file.Root.ReplaceNodes(
                    removed.Select(argument => argument.Parent).OfType<ArgumentListSyntax>().Distinct(),
                    (original, rewritten) => WithoutArguments(original, rewritten, removed)
                );
                current = _scanner.Update(file, updated);
                if (current != file)
                {
                    languageRewrites.AddRange(fileLanguageRewrites);
                    rewrites.AddRange(fileRewrites);
                    rowsKept.AddRange(fileRowsKept);
                }
            }

            foreach (var reference in References(current))
            {
                if (!reported.Contains(reference))
                {
                    var site = current.At(reference);
                    remaining.Add(
                        UpgradeFinding.Manual(
                            "csharp.rewrite.removedRowRemovalOptionType",
                            $"{site.Format()}: {Describe(reference)} - RowRemovalOption was removed in v9, which always "
                                + "deletes hidden repeating group rows. Remove the use.",
                            [site.Evidence(TypeName)]
                        )
                    );
                }
            }
        }

        var findings = new List<UpgradeFinding>();
        CSharpLocation.AddGroup(
            findings,
            "csharp.rewrite.removedRowRemovalOption",
            "v9 always deletes hidden repeating group rows, as RowRemovalOption.DeleteRow did. Removed the argument:",
            rewrites
        );
        findings.AddRange(rowsKept);
        findings.AddRange(unverified);
        CSharpLocation.AddGroup(
            findings,
            "csharp.rewrite.removedValidationLanguage",
            "v9 validates, and translates the issues, in the Language of the data accessor. Removed the language "
                + "argument from IValidationService calls; check that the accessor has the language that was passed:",
            languageRewrites
        );
        findings.AddRange(languageUnverified);
        findings.AddRange(implementations);
        findings.AddRange(remaining);

        return new MigrationResult(findings: findings);
    }

    private static UpgradeFinding UnverifiedRowRemovalFinding(
        CSharpLocation site,
        string name,
        InvocationExpressionSyntax invocation
    ) =>
        UpgradeFinding.Manual(
            "csharp.rewrite.checkRowRemovalOption",
            $"{site.Format()}: {Describe(invocation)} - if this calls the SDK, remove the RowRemovalOption argument, "
                + $"which v9 removed. If it passed anything but RowRemovalOption.DeleteRow: {RowsKeptAdvice}",
            [site.Evidence(name)]
        );

    /// <summary>
    /// The argument a call to the SDK's validation service passes to the removed <c>language</c> parameter, by position
    /// or by name.
    /// </summary>
    private static ArgumentSyntax? LanguageArgument(InvocationExpressionSyntax invocation, SemanticModel semanticModel)
    {
        if (
            BoundMethod(invocation, semanticModel) is not { } method
            || !_validationTypes.Contains(method.ContainingType.Name)
            || !CSharpSemanticQueries.IsAltinnAppSymbol(method)
        )
        {
            return null;
        }

        return invocation.ArgumentList.Arguments.FirstOrDefault(argument =>
            semanticModel.GetOperation(argument) is IArgumentOperation { Parameter.Name: LanguageParameter }
        );
    }

    /// <summary>
    /// The parameter <paramref name="argument"/> binds to. A call the Async suffix step completed with
    /// <c>evaluateRemoveWhenHidden</c> no longer binds against v8, so the argument is matched to the parameters of
    /// the candidate method by name or position.
    /// </summary>
    private static IParameterSymbol? BoundParameter(
        ArgumentSyntax argument,
        IMethodSymbol method,
        SemanticModel semanticModel
    )
    {
        if (semanticModel.GetOperation(argument) is IArgumentOperation { Parameter: { } parameter })
        {
            return parameter;
        }

        if (argument.NameColon is { } nameColon)
        {
            return method.Parameters.FirstOrDefault(parameter => parameter.Name == nameColon.Name.Identifier.ValueText);
        }

        var index = argument.Parent is ArgumentListSyntax list ? list.Arguments.IndexOf(argument) : -1;
        return index >= 0 && index < method.Parameters.Length ? method.Parameters[index] : null;
    }

    /// <summary>
    /// For a call that is not bound to one method: whether an argument is or looks like a <c>RowRemovalOption</c>,
    /// or a candidate SDK method takes one.
    /// </summary>
    private static bool MayPassRowRemovalOption(
        InvocationExpressionSyntax invocation,
        ImmutableArray<ISymbol> candidates,
        SemanticModel semanticModel
    ) =>
        invocation.ArgumentList.Arguments.Any(argument =>
            LooksLikeRowRemovalOption(argument)
            || IsSdkRowRemovalOption(semanticModel.GetTypeInfo(argument.Expression).Type)
        )
        || candidates
            .OfType<IMethodSymbol>()
            .Any(candidate =>
                CSharpSemanticQueries.IsAltinnAppSymbol(candidate)
                && candidate.Parameters.Any(parameter => IsSdkRowRemovalOption(parameter.Type))
            );

    /// <summary>
    /// The app types that implement the SDK's <c>IValidationService</c>, whose methods lost their <c>language</c>
    /// parameter. Without a semantic model, the types that list an interface of that name, which may be the app's own.
    /// </summary>
    private static IEnumerable<UpgradeFinding> ValidationServiceImplementations(
        ScannedCSharpFile file,
        SemanticModel? semanticModel
    )
    {
        if (semanticModel is null)
        {
            return CSharpSyntaxQueries
                .TypesImplementing(file, _validationInterface)
                .Select(match =>
                    UpgradeFinding.Manual(
                        "csharp.rewrite.validationServiceImplementation",
                        $"{match.Site.Format()}: {match.Symbol}, if it is the SDK's IValidationService - v9 removed the "
                            + "language parameter from IValidationService.ValidateInstanceAtTask and "
                            + "ValidateIncrementalFormData. Remove it from the implementation; validation runs in the "
                            + "Language of the data accessor.",
                        [match.Site.Evidence(ValidationInterface)]
                    )
                );
        }

        return file
            .Root.DescendantNodes()
            .OfType<TypeDeclarationSyntax>()
            .Where(type =>
                type.BaseList?.Types.Any(baseType =>
                    semanticModel.GetTypeInfo(baseType.Type).Type is INamedTypeSymbol named
                    && (IsSdkValidationService(named) || named.AllInterfaces.Any(IsSdkValidationService))
                ) == true
            )
            .Select(type =>
            {
                var site = file.At(type);
                return UpgradeFinding.Manual(
                    "csharp.rewrite.validationServiceImplementation",
                    $"{site.Format()}: {type.Identifier.ValueText} - v9 removed the language parameter from "
                        + "IValidationService.ValidateInstanceAtTask and ValidateIncrementalFormData. Remove it from "
                        + "the implementation; validation runs in the Language of the data accessor.",
                    [site.Evidence(ValidationInterface)]
                );
            });
    }

    private static bool IsSdkValidationService(INamedTypeSymbol type) =>
        type is { Name: ValidationInterface, TypeKind: TypeKind.Interface }
        && type.ContainingNamespace?.ToDisplayString() == ValidationNamespace
        && CSharpSemanticQueries.IsAltinnAppSymbol(type);

    private static IMethodSymbol? BoundMethod(InvocationExpressionSyntax invocation, SemanticModel semanticModel)
    {
        var info = semanticModel.GetSymbolInfo(invocation);
        return (info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) as IMethodSymbol;
    }

    private static bool IsSdkRowRemovalOption(ITypeSymbol? type) =>
        type is { TypeKind: not TypeKind.Error, Name: TypeName }
        && type.ContainingNamespace?.ToDisplayString() == TypeNamespace
        && CSharpSemanticQueries.IsAltinnAppSymbol(type);

    private static bool IsDeleteRow(ArgumentSyntax argument, SemanticModel semanticModel) =>
        semanticModel.GetSymbolInfo(argument.Expression).Symbol is IFieldSymbol { Name: DeleteRow } field
        && IsSdkRowRemovalOption(field.ContainingType);

    /// <summary>
    /// Without a semantic model: an argument named <c>rowRemovalOption:</c> or one that reads a <c>RowRemovalOption</c>
    /// member, which may be the app's own.
    /// </summary>
    private static bool LooksLikeRowRemovalOption(ArgumentSyntax argument) =>
        argument.NameColon?.Name.Identifier.ValueText == ParameterName
        || argument.Expression is MemberAccessExpressionSyntax { Expression: var receiver }
            && TrailingName(receiver) == TypeName;

    /// <summary>
    /// <paramref name="rewritten"/> without the arguments in <paramref name="removed"/>, matched by position in
    /// <paramref name="original"/>, since <c>ReplaceNodes</c> hands over a copy. Comments around a removed argument
    /// are kept, on the argument before or after it, or before the closing parenthesis.
    /// </summary>
    private static ArgumentListSyntax WithoutArguments(
        ArgumentListSyntax original,
        ArgumentListSyntax rewritten,
        List<ArgumentSyntax> removed
    )
    {
        var arguments = rewritten.Arguments;
        var closeParen = rewritten.CloseParenToken;
        for (var index = original.Arguments.Count - 1; index >= 0; index--)
        {
            if (!removed.Contains(original.Arguments[index]))
            {
                continue;
            }

            var comments = Comments(arguments, index);
            var isLast = index == arguments.Count - 1;

            // Removing the last argument also removes the comma before it. Keep a comment after that comma, and the
            // line break, so that the closing parenthesis of a one-argument-per-line call stays on its own line.
            var afterComma = isLast && index > 0 ? AfterSeparator(arguments.GetSeparator(index - 1)) : [];
            arguments = arguments.RemoveAt(index);
            if (afterComma.Count > 0)
            {
                var last = arguments[^1];
                arguments = arguments.Replace(
                    last,
                    last.WithTrailingTrivia(last.GetTrailingTrivia().AddRange(afterComma))
                );
            }

            if (comments.Count == 0)
            {
                continue;
            }

            if (isLast)
            {
                closeParen = closeParen.WithLeadingTrivia(comments.AddRange(closeParen.LeadingTrivia));
            }
            else
            {
                var next = arguments[index];
                arguments = arguments.Replace(next, next.WithLeadingTrivia(comments.AddRange(next.GetLeadingTrivia())));
            }
        }

        return rewritten.WithArguments(arguments).WithCloseParenToken(closeParen);
    }

    /// <summary>
    /// The trivia after <paramref name="separator"/> to keep when it is removed: its line break, and a comment with
    /// the space before it, such as the <c>/* note */</c> in <c>Foo(a, /* note */ b)</c>.
    /// </summary>
    private static List<SyntaxTrivia> AfterSeparator(SyntaxToken separator)
    {
        var trivia = separator.TrailingTrivia;
        if (!trivia.Any(IsComment))
        {
            return trivia.Where(item => item.IsKind(SyntaxKind.EndOfLineTrivia)).ToList();
        }

        // Without the space before the argument, which is removed with it
        var lastKept = trivia.LastOrDefault(item => !item.IsKind(SyntaxKind.WhitespaceTrivia));
        return [.. trivia.Take(trivia.IndexOf(lastKept) + 1)];
    }

    /// <summary>
    /// The comments around the argument at <paramref name="index"/>, as trivia to put before the token that follows
    /// it: the lines before the argument, and a comment after it on the same line. Empty when there is no comment.
    /// </summary>
    private static SyntaxTriviaList Comments(SeparatedSyntaxList<ArgumentSyntax> arguments, int index)
    {
        var argument = arguments[index];
        var after =
            index < arguments.SeparatorCount
                ? argument.GetTrailingTrivia().AddRange(arguments.GetSeparator(index).TrailingTrivia)
                : argument.GetTrailingTrivia();
        var leading = argument.GetLeadingTrivia();
        if (!leading.Any(IsComment) && !after.Any(IsComment))
        {
            return [];
        }

        // The lines before the argument, without the indentation of the argument itself
        var result = leading
            .Reverse()
            .SkipWhile(trivia => trivia.IsKind(SyntaxKind.WhitespaceTrivia))
            .Reverse()
            .ToList();
        var comment = after
            .SkipWhile(trivia => trivia.IsKind(SyntaxKind.WhitespaceTrivia))
            .TakeWhile(trivia => !trivia.IsKind(SyntaxKind.EndOfLineTrivia))
            .ToList();
        if (comment.Count > 0)
        {
            var lineBreak = after.FirstOrDefault(trivia => trivia.IsKind(SyntaxKind.EndOfLineTrivia));
            if (lineBreak.IsKind(SyntaxKind.EndOfLineTrivia))
            {
                // On a line of its own, indented like the argument was
                result.AddRange(leading.Reverse().TakeWhile(trivia => trivia.IsKind(SyntaxKind.WhitespaceTrivia)));
                result.AddRange(comment);
                result.Add(lineBreak);
            }
            else if (index == arguments.Count - 1)
            {
                result.Add(SyntaxFactory.Space);
                result.AddRange(comment);
            }
            else
            {
                result.AddRange(comment);
                result.Add(SyntaxFactory.Space);
            }
        }

        return SyntaxFactory.TriviaList(result);
    }

    private static bool IsComment(SyntaxTrivia trivia) =>
        trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) || trivia.IsKind(SyntaxKind.MultiLineCommentTrivia);

    /// <summary>
    /// The statements and members that mention <c>RowRemovalOption</c>, one per statement or member. With a semantic
    /// model, a name that binds to something else, such as the app's own type of that name, is left out.
    /// </summary>
    private static IEnumerable<SyntaxNode> References(ScannedCSharpFile file)
    {
        var semanticModel = file.SemanticModel;
        return file
            .Root.DescendantNodes()
            .OfType<IdentifierNameSyntax>()
            .Where(identifier =>
                identifier.Identifier.ValueText == TypeName
                && (semanticModel is null || MayBindToSdkType(identifier, semanticModel))
            )
            .Select(Statement)
            .Distinct();
    }

    private static bool MayBindToSdkType(IdentifierNameSyntax identifier, SemanticModel semanticModel)
    {
        var info = semanticModel.GetSymbolInfo(identifier);
        var symbol = info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
        // A name that does not bind may be the SDK type without its using directive
        return symbol is null || symbol is ITypeSymbol type && IsSdkRowRemovalOption(type);
    }

    private static SyntaxNode Statement(SyntaxNode node) =>
        node.FirstAncestorOrSelf<StatementSyntax>()
        ?? (SyntaxNode?)node.FirstAncestorOrSelf<MemberDeclarationSyntax>()
        ?? node;

    private static string Describe(SyntaxNode node, int maxLength = 100)
    {
        var text = string.Join(" ", node.ToString().Split((char[])['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
        return text.Length <= maxLength ? text : text[..maxLength] + "...";
    }

    private static string TrailingName(ExpressionSyntax expression) =>
        expression switch
        {
            MemberAccessExpressionSyntax memberAccess => memberAccess.Name.Identifier.ValueText,
            AliasQualifiedNameSyntax aliased => aliased.Name.Identifier.ValueText,
            SimpleNameSyntax simple => simple.Identifier.ValueText,
            _ => expression.ToString(),
        };
}
