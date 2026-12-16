using Altinn.Studio.Cli.UpgradeV2.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Removes the arguments of parameters v9 removed. v9 has no <c>RowRemovalOption</c>: <c>LayoutEvaluator.RemoveHiddenData</c>,
/// <c>IInstanceDataAccessor.GetCleanAccessor</c>, <c>LayoutEvaluatorState.RemoveDataField</c> and
/// <c>IFormDataWrapper.RemoveField</c> always delete hidden rows, as <c>DeleteRow</c> did. And
/// <c>IValidationService.ValidateInstanceAtTask</c> and <c>ValidateIncrementalFormData</c> have no <c>language</c>:
/// v9 validates in the language of the data accessor.
/// </summary>
/// <remarks>
/// An argument is removed only where the compiler says the call is the app library's and the argument is given to the
/// removed parameter. Without the app's project a method or enum of the app with the same name cannot be told from the
/// library's, so the calls that look like they pass a removed argument are reported instead. Any other option than
/// <c>DeleteRow</c>, and <c>GetCleanAccessor()</c>, whose default was <c>SetToNull</c>, kept hidden rows, so the rows
/// after them get a lower index in v9. A person checks the code that uses those indexes.
/// </remarks>
internal sealed class RemovedArguments : IMigration
{
    private const string Option = "Altinn.App.Core.Helpers.RowRemovalOption";
    private const string OptionType = "RowRemovalOption";
    private const string Validation = "Altinn.App.Core.Internal.Validation.IValidationService";
    private const string ValidationType = "IValidationService";
    private const string GetCleanAccessor = "GetCleanAccessor";
    private const string RemoveHiddenData = "RemoveHiddenData";

    private const string RowsKept =
        "v9 deletes hidden repeating group rows instead of keeping them, so the rows after a hidden row get a lower "
        + "index. Check the code that uses row indexes from this data. ToOriginalField on the clean accessor finds the "
        + "same field in the original data.";

    private static readonly HashSet<string> _optionMethods = new(StringComparer.Ordinal)
    {
        RemoveHiddenData,
        "RemoveHiddenDataAsync",
        GetCleanAccessor,
        "RemoveDataField",
        "RemoveField",
    };

    // The validation methods, with the number of arguments v8 takes, the language last.
    private static readonly Dictionary<string, int> _validationMethods = new(StringComparer.Ordinal)
    {
        ["ValidateInstanceAtTask"] = 5,
        ["ValidateIncrementalFormData"] = 5,
    };

    public string Id => "csharp.removedArguments";
    public string Name => "Removed arguments";
    public string CleanMessage => "No removed arguments in use";

    public void Define(MigrationBuilder migration)
    {
        var code = migration.Edits(V8Code.Files);
        migration.Runs(run =>
        {
            foreach (var file in run.Open(code))
            {
                var found = file.Semantics is { } semantics
                    ? new Compiled(file, semantics).Find()
                    : new Written(file).Find();
                foreach (var finding in found.Findings)
                    run.Report(finding);
                if (found.Removed.Count == 0)
                    continue;
                file.Replace(
                    file.Root.ReplaceNodes(
                        found.Removed.Select(argument => argument.Parent).OfType<ArgumentListSyntax>().Distinct(),
                        (original, rewritten) => Without(original, rewritten, found.Removed)
                    )
                );
            }
        });
    }

    private sealed record Found(List<ArgumentSyntax> Removed, List<Finding> Findings);

    /// <summary>What the compiler says the calls of a file are.</summary>
    private sealed class Compiled(CSharpFile file, SemanticModel semantics)
    {
        private readonly List<ArgumentSyntax> _removed = [];
        private readonly List<Finding> _findings = [];
        private readonly HashSet<SyntaxNode> _reported = [];

        public Found Find()
        {
            foreach (var type in file.Root.DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (type.BaseList?.Types.Any(listed => ImplementsValidation(listed.Type)) == true)
                    _findings.Add(Implementation(file, type, known: true));
            }
            foreach (var call in file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (Invoked(call) is not { } name)
                    continue;
                if (_validationMethods.ContainsKey(name))
                    RemoveLanguage(call, name);
                else if (_optionMethods.Contains(name))
                    RemoveOption(call, name);
            }
            _findings.AddRange(
                References(file, _removed, _reported, MayBeTheOption)
                    .Select(statement => RemainingOption(file, statement))
            );
            return new Found(_removed, _findings);
        }

        private void RemoveLanguage(InvocationExpressionSyntax call, string name)
        {
            var info = semantics.GetSymbolInfo(call);
            if (
                (info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) is not IMethodSymbol method
                || method.ContainingType.Name is not (ValidationType or "ValidationService")
                || !AppLibrary.Declares(method)
            )
                return;
            var language = call.ArgumentList.Arguments.FirstOrDefault(argument =>
                semantics.GetOperation(argument) is IArgumentOperation { Parameter.Name: "language" }
            );
            if (language is null)
                return;
            _removed.Add(language);
            _findings.Add(
                Finding.Changed(
                    "csharp.rewrite.removedValidationLanguage",
                    $"Removed the language argument {language.Expression} of {name} in {file.Path}. v9 validates, and "
                        + "translates the issues, in the language of the data accessor. Check that the accessor has the "
                        + "language that was passed.",
                    [new Evidence(file.Path, Line(language), name)]
                )
            );
        }

        private void RemoveOption(InvocationExpressionSyntax call, string name)
        {
            if (IsRemovedRemoveHiddenData(call))
            {
                _reported.Add(Statement(call));
                return;
            }

            var info = semantics.GetSymbolInfo(call);
            var candidates = info.Symbol is { } symbol ? [symbol] : info.CandidateSymbols;
            if (candidates.Length > 0 && !candidates.Any(AppLibrary.Declares))
                return;

            // Which argument is given to which parameter is not known for a dynamic call, or one that binds to no
            // method.
            if (
                info.CandidateReason == CandidateReason.LateBound
                || semantics.GetOperation(call) is IDynamicInvocationOperation
                || candidates.FirstOrDefault() is not IMethodSymbol method
            )
            {
                if (MayPassOption(call, candidates))
                {
                    _findings.Add(Unverified(file, call, name));
                    _reported.Add(Statement(call));
                }
                return;
            }

            if (
                name == GetCleanAccessor
                && call.ArgumentList.Arguments.Count == 0
                && method.Parameters.Any(parameter => IsOption(parameter.Type))
            )
            {
                _findings.Add(
                    Finding.Manual(
                        "csharp.rewrite.rowRemovalOptionRowsKept",
                        $"{GetCleanAccessor}() in {file.Path} kept hidden rows as null in v8. {RowsKept}",
                        [new Evidence(file.Path, Line(call), GetCleanAccessor)]
                    )
                );
                return;
            }

            foreach (var argument in call.ArgumentList.Arguments)
            {
                if (!IsOption(Parameter(argument, method)?.Type))
                    continue;
                _removed.Add(argument);
                var evidence = new Evidence(file.Path, Line(argument), name);
                _findings.Add(
                    IsDeleteRow(argument.Expression)
                        ? Finding.Changed(
                            "csharp.rewrite.removedRowRemovalOption",
                            $"Removed {argument.Expression} from {name} in {file.Path}. v9 always deletes hidden "
                                + "repeating group rows, as RowRemovalOption.DeleteRow did.",
                            [evidence]
                        )
                        : Finding.Manual(
                            "csharp.rewrite.rowRemovalOptionRowsKept",
                            $"Removed {argument.Expression} from {name} in {file.Path}. {RowsKept}",
                            [evidence]
                        )
                );
            }
        }

        // v8's synchronous RemoveHiddenData(state, option). v9 has only the asynchronous one, and the migration of
        // methods that lost the Async suffix awaits the call or reports it.
        private bool IsRemovedRemoveHiddenData(InvocationExpressionSyntax call) =>
            call.ArgumentList.Arguments.Count == 2
            && semantics.GetSymbolInfo(call).Symbol is IMethodSymbol { Name: RemoveHiddenData } method
            && method.ContainingType.Name == "LayoutEvaluator"
            && AppLibrary.Declares(method);

        // The parameter an argument is given to. A call that an earlier migration gave a v9 argument no longer binds
        // against v8, and then its arguments are matched to the parameters of the method it names, by name or place.
        // There only an argument that is an option itself is taken for one, since the v9 argument may now be where
        // the option was.
        private IParameterSymbol? Parameter(ArgumentSyntax argument, IMethodSymbol method)
        {
            if (semantics.GetOperation(argument) is IArgumentOperation { Parameter: { } parameter })
                return parameter;
            if (!IsOption(semantics.GetTypeInfo(argument.Expression).Type))
                return null;
            if (argument.NameColon is { } name)
                return method.Parameters.FirstOrDefault(parameter => parameter.Name == name.Name.Identifier.Text);
            int index = argument.Parent is ArgumentListSyntax list ? list.Arguments.IndexOf(argument) : -1;
            return index >= 0 && index < method.Parameters.Length ? method.Parameters[index] : null;
        }

        private bool MayPassOption(InvocationExpressionSyntax call, IEnumerable<ISymbol> candidates) =>
            call.ArgumentList.Arguments.Any(argument =>
                LooksLikeOption(argument) || IsOption(semantics.GetTypeInfo(argument.Expression).Type)
            )
            || candidates
                .OfType<IMethodSymbol>()
                .Any(candidate =>
                    AppLibrary.Declares(candidate) && candidate.Parameters.Any(parameter => IsOption(parameter.Type))
                );

        private bool ImplementsValidation(TypeSyntax listed) =>
            semantics.GetTypeInfo(listed).Type is INamedTypeSymbol type
            && (IsValidation(type) || type.AllInterfaces.Any(IsValidation));

        private bool IsDeleteRow(ExpressionSyntax value) =>
            semantics.GetSymbolInfo(value).Symbol is IFieldSymbol { Name: "DeleteRow" } field
            && IsOption(field.ContainingType);

        // A name that binds to nothing may be the library's type where the code lacks the using directive.
        private bool MayBeTheOption(IdentifierNameSyntax name)
        {
            var info = semantics.GetSymbolInfo(name);
            return (info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) switch
            {
                null => true,
                ITypeSymbol type => IsOption(type),
                _ => false,
            };
        }

        private static bool IsOption(ITypeSymbol? type) =>
            type is { TypeKind: not TypeKind.Error } && type.ToDisplayString() == Option && AppLibrary.Declares(type);

        private static bool IsValidation(INamedTypeSymbol type) =>
            type.TypeKind == TypeKind.Interface && type.ToDisplayString() == Validation && AppLibrary.Declares(type);
    }

    /// <summary>
    /// What a file says without the compiler. A name alone cannot tell the library's method or enum from the app's
    /// own, so nothing is removed, and the calls that look like they pass a removed argument are reported.
    /// </summary>
    private sealed class Written(CSharpFile file)
    {
        public Found Find()
        {
            var findings = new List<Finding>();
            var reported = new HashSet<SyntaxNode>();
            foreach (var type in file.Root.DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (type.BaseList?.Types.Any(listed => Simple(listed.Type) == ValidationType) == true)
                    findings.Add(Implementation(file, type, known: false));
            }
            foreach (var call in file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (Invoked(call) is not { } name)
                    continue;
                if (_validationMethods.TryGetValue(name, out int v8Arguments))
                {
                    if (call.ArgumentList.Arguments.Count == v8Arguments)
                        findings.Add(UnverifiedLanguage(call, name));
                }
                else if (_optionMethods.Contains(name))
                {
                    if (IsRemovedRemoveHiddenData(call))
                    {
                        reported.Add(Statement(call));
                    }
                    else if (call.ArgumentList.Arguments.Any(LooksLikeOption))
                    {
                        findings.Add(Unverified(file, call, name));
                        reported.Add(Statement(call));
                    }
                }
            }
            findings.AddRange(
                References(file, [], reported, _ => true).Select(statement => RemainingOption(file, statement))
            );
            return new Found([], findings);
        }

        private Finding UnverifiedLanguage(InvocationExpressionSyntax call, string name) =>
            Finding.Manual(
                "csharp.rewrite.checkValidationLanguage",
                $"{file.Path} calls {name} with a language. If this is IValidationService of the app library, remove "
                    + "the language argument, which v9 removed. v9 validates in the language of the data accessor.",
                [new Evidence(file.Path, Line(call), name)]
            );

        // v8's synchronous LayoutEvaluator.RemoveHiddenData(state, option), which the migration of methods that lost
        // the Async suffix awaits or reports.
        private static bool IsRemovedRemoveHiddenData(InvocationExpressionSyntax call) =>
            call.ArgumentList.Arguments.Count == 2
            && call.Expression switch
            {
                MemberAccessExpressionSyntax { Name.Identifier.Text: RemoveHiddenData, Expression: var receiver } =>
                    Simple(receiver) == "LayoutEvaluator",
                IdentifierNameSyntax { Identifier.Text: RemoveHiddenData } => ImportsLayoutEvaluator(call)
                    && !DeclaresMethod(call),
                _ => false,
            };

        private static bool ImportsLayoutEvaluator(SyntaxNode node) =>
            node
                .SyntaxTree.GetCompilationUnitRoot()
                .DescendantNodes()
                .OfType<UsingDirectiveSyntax>()
                .Any(directive =>
                    directive.StaticKeyword.IsKind(SyntaxKind.StaticKeyword)
                    && directive.Name is { } name
                    && Simple(name) == "LayoutEvaluator"
                );

        // A method of the type the call is in is called before a method imported with using static.
        private static bool DeclaresMethod(SyntaxNode node) =>
            node.FirstAncestorOrSelf<TypeDeclarationSyntax>() is { } type
            && type.Members.OfType<MethodDeclarationSyntax>().Any(method => method.Identifier.Text == RemoveHiddenData);
    }

    // The name of the method a call makes, however the call is written.
    private static string? Invoked(InvocationExpressionSyntax call) =>
        call.Expression switch
        {
            MemberAccessExpressionSyntax access => access.Name.Identifier.Text,
            MemberBindingExpressionSyntax binding => binding.Name.Identifier.Text,
            SimpleNameSyntax name => name.Identifier.Text,
            _ => null,
        };

    // An argument named as v8 names the option, or a member of a type named as the option is.
    private static bool LooksLikeOption(ArgumentSyntax argument) =>
        argument.NameColon?.Name.Identifier.Text == "rowRemovalOption"
        || argument.Expression is MemberAccessExpressionSyntax { Expression: var type } && Simple(type) == OptionType;

    // The statements and members that name RowRemovalOption, other than in an argument that is removed or a call that
    // is reported.
    private static IEnumerable<SyntaxNode> References(
        CSharpFile file,
        List<ArgumentSyntax> removed,
        HashSet<SyntaxNode> reported,
        Func<IdentifierNameSyntax, bool> mayBeTheOption
    ) =>
        file
            .Root.DescendantNodes()
            .OfType<IdentifierNameSyntax>()
            .Where(name =>
                name.Identifier.Text == OptionType
                && !name.Ancestors().Any(node => node is ArgumentSyntax argument && removed.Contains(argument))
                && mayBeTheOption(name)
            )
            .Select(Statement)
            .Distinct()
            .Where(statement => !reported.Contains(statement));

    // The list with the arguments removed. Comments around one stay where the argument was: on the line before the
    // next argument, or before the closing parenthesis. A line break after the comma before the last argument stays,
    // so that a parenthesis on a line of its own stays there.
    private static ArgumentListSyntax Without(
        ArgumentListSyntax original,
        ArgumentListSyntax rewritten,
        List<ArgumentSyntax> removed
    )
    {
        var arguments = rewritten.Arguments;
        var close = rewritten.CloseParenToken;
        for (int index = original.Arguments.Count - 1; index >= 0; index--)
        {
            if (!removed.Contains(original.Arguments[index]))
                continue;
            var argument = arguments[index];
            bool last = index == arguments.Count - 1;
            var after = last
                ? argument.GetTrailingTrivia()
                : argument.GetTrailingTrivia().AddRange(arguments.GetSeparator(index).TrailingTrivia);
            var comments = Comments(argument.GetLeadingTrivia(), after, last);
            // Removing the last argument removes the comma before it, with what follows that comma on its line.
            var afterComma = last && index > 0 ? KeptAfter(arguments.GetSeparator(index - 1).TrailingTrivia) : [];
            arguments = arguments.RemoveAt(index);
            if (afterComma.Count > 0)
            {
                var previous = arguments[index - 1];
                arguments = arguments.Replace(
                    previous,
                    previous.WithTrailingTrivia(previous.GetTrailingTrivia().AddRange(afterComma))
                );
            }
            if (comments.Count == 0)
                continue;
            if (last)
            {
                close = close.WithLeadingTrivia(comments.AddRange(close.LeadingTrivia));
            }
            else
            {
                var next = arguments[index];
                arguments = arguments.Replace(next, next.WithLeadingTrivia(comments.AddRange(next.GetLeadingTrivia())));
            }
        }
        return rewritten.WithArguments(arguments).WithCloseParenToken(close);
    }

    // What stays of the trivia after a comma that is removed: a comment, with the space before it, and the line break.
    private static SyntaxTriviaList KeptAfter(SyntaxTriviaList trivia)
    {
        if (!trivia.Any(IsComment))
            return [.. trivia.Where(item => item.IsKind(SyntaxKind.EndOfLineTrivia))];
        int end = trivia.IndexOf(trivia.Last(item => !item.IsKind(SyntaxKind.WhitespaceTrivia)));
        return [.. trivia.Take(end + 1)];
    }

    // The comments before and after a removed argument, as the trivia to put before what follows it. The lines before
    // it are kept without its own indentation. A comment after it on its line goes on a line of its own when a line
    // break follows, and otherwise stays on the line.
    private static SyntaxTriviaList Comments(SyntaxTriviaList before, SyntaxTriviaList after, bool last)
    {
        if (!before.Any(IsComment) && !after.Any(IsComment))
            return [];
        var indentation = before.Reverse().TakeWhile(item => item.IsKind(SyntaxKind.WhitespaceTrivia)).Reverse();
        var kept = before.Take(before.Count - indentation.Count()).ToList();
        var comment = after
            .SkipWhile(item => item.IsKind(SyntaxKind.WhitespaceTrivia))
            .TakeWhile(item => !item.IsKind(SyntaxKind.EndOfLineTrivia))
            .ToList();
        if (comment.Count > 0)
        {
            var lineBreak = after.FirstOrDefault(item => item.IsKind(SyntaxKind.EndOfLineTrivia));
            if (lineBreak.IsKind(SyntaxKind.EndOfLineTrivia))
                kept.AddRange([.. indentation, .. comment, lineBreak]);
            else if (last)
                kept.AddRange([SyntaxFactory.Space, .. comment]);
            else
                kept.AddRange([.. comment, SyntaxFactory.Space]);
        }
        return SyntaxFactory.TriviaList(kept);
    }

    private static bool IsComment(SyntaxTrivia trivia) =>
        trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) || trivia.IsKind(SyntaxKind.MultiLineCommentTrivia);

    private static Finding RemainingOption(CSharpFile file, SyntaxNode statement) =>
        Finding.Manual(
            "csharp.rewrite.removedRowRemovalOptionType",
            $"{file.Path} uses RowRemovalOption, which v9 removed. v9 always deletes hidden repeating group rows. "
                + "Remove the use.",
            [new Evidence(file.Path, Line(statement), OptionType)]
        );

    private static Finding Unverified(CSharpFile file, InvocationExpressionSyntax call, string name) =>
        Finding.Manual(
            "csharp.rewrite.checkRowRemovalOption",
            $"{file.Path} calls {name} with what may be a RowRemovalOption. If the method is the app library's, remove "
                + $"the argument, which v9 removed. If it was not RowRemovalOption.DeleteRow: {RowsKept}",
            [new Evidence(file.Path, Line(call), name)]
        );

    private static Finding Implementation(CSharpFile file, TypeDeclarationSyntax type, bool known) =>
        Finding.Manual(
            "csharp.rewrite.validationServiceImplementation",
            $"{type.Identifier.Text} in {file.Path} implements {(known ? "" : "an ")}IValidationService"
                + $"{(known ? "" : ", which may be the app library's")}. v9 removed the language parameter of "
                + "ValidateInstanceAtTask and ValidateIncrementalFormData. Remove it from the implementation. v9 "
                + "validates in the language of the data accessor.",
            [new Evidence(file.Path, Line(type), ValidationType)]
        );

    private static SyntaxNode Statement(SyntaxNode node) =>
        node.FirstAncestorOrSelf<StatementSyntax>()
        ?? (SyntaxNode?)node.FirstAncestorOrSelf<MemberDeclarationSyntax>()
        ?? node;

    private static string? Simple(SyntaxNode node) =>
        node switch
        {
            SimpleNameSyntax name => name.Identifier.Text,
            QualifiedNameSyntax qualified => qualified.Right.Identifier.Text,
            AliasQualifiedNameSyntax alias => alias.Name.Identifier.Text,
            MemberAccessExpressionSyntax access => access.Name.Identifier.Text,
            _ => null,
        };

    private static int Line(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
}
