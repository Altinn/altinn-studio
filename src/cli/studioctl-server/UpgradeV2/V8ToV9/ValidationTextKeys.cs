using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Moves the text key a validation issue gives as its description to where v9 looks a text key up. v8 looked the
/// <c>Description</c> of a <c>ValidationIssue</c> up as a text key. v9 shows it as text, and looks the message up by
/// <c>CustomTextKey</c>, from which it sets the description itself. So a key left in <c>Description</c> would show as
/// the key, and a description beside the key is not used.
/// <para>
/// In an object initializer, a <c>Description</c> that is a string with the id of one of the app's texts moves to
/// <c>CustomTextKey</c>, as the key the text has after the upgrade. One set beside <c>CustomTextKey</c> is removed when
/// it is the same, and left to a person when it is not. The <c>description</c> argument of
/// <c>GenericFormDataValidator.CreateValidationIssue</c>, which sets <c>CustomTextKey</c> from <c>textKey</c>, is
/// handled the same way.
/// </para>
/// </summary>
/// <remarks>
/// Without the project, only an initializer of a type written <c>ValidationIssue</c>, and a call in a class whose base
/// is written <c>GenericFormDataValidator&lt;...&gt;</c>, are taken to be the app library's.
/// </remarks>
internal sealed class ValidationTextKeys : IMigration
{
    private const string ValidationIssue = "ValidationIssue";
    private const string Description = "Description";
    private const string CustomTextKey = "CustomTextKey";
    private const string CreateValidationIssue = "CreateValidationIssue";
    private const string Validator = "GenericFormDataValidator";
    private const string Unverified = " The compiler did not confirm it, since the app's project could not be loaded.";

    // The parameters of CreateValidationIssue, which are the same in v8 and v9.
    private static readonly string[] _parameters =
    [
        "selector",
        "textKey",
        "severity",
        "description",
        "code",
        "customTextParameters",
    ];
    private const int TextKey = 1;
    private const int DescriptionParameter = 3;

    public string Id => "app.validationDescriptionTextKeys";
    public string Name => "Validation issue text keys";
    public string CleanMessage => "No validation issue sets Description to a text key or next to CustomTextKey";

    public void Define(MigrationBuilder migration)
    {
        // The texts as the renaming of text keys left them, so that a description with a renamed key moves to the key
        // the text has now.
        var texts = migration.Reads(FormsAppFiles.TextResources);
        var code = migration.Edits(V8Code.Files);
        migration.Runs(run =>
        {
            var ids = Ids(run.Read(texts));
            foreach (var file in run.Open(code))
            {
                var note = file.Semantics is null ? Unverified : "";
                var changes = new Dictionary<SyntaxNode, Func<SyntaxNode, SyntaxNode>>();
                foreach (var (initializer, description) in Initializers(file))
                {
                    var line = Line(description);
                    if (Assignment(initializer, CustomTextKey) is { } customTextKey)
                    {
                        if (SyntaxFactory.AreEquivalent(description.Right, customTextKey.Right))
                        {
                            changes[initializer] = node => WithoutDescription((InitializerExpressionSyntax)node);
                            run.Report(RemovedDescription(file.Path, line, note));
                        }
                        else
                            run.Report(BothSet(file.Path, line, note));
                    }
                    else if (
                        description.Right is LiteralExpressionSyntax literal
                        && literal.IsKind(SyntaxKind.StringLiteralExpression)
                        && KeyOf(literal.Token.ValueText, ids) is { } key
                    )
                    {
                        var renamed = key == literal.Token.ValueText ? null : key;
                        changes[initializer] = node => ToCustomTextKey((InitializerExpressionSyntax)node, renamed);
                        run.Report(Moved(file.Path, line, literal.Token.ValueText, renamed, note));
                    }
                }

                foreach (var (call, description, textKey) in DescriptionArguments(file))
                {
                    var line = Line(description);
                    if (SyntaxFactory.AreEquivalent(description.Expression, textKey.Expression))
                    {
                        changes[call] = node => WithoutDescriptionArgument((InvocationExpressionSyntax)node);
                        run.Report(RemovedArgument(file.Path, line, note));
                    }
                    else
                        run.Report(BothPassed(file.Path, line, note));
                }

                if (changes.Count > 0)
                    file.Replace(file.Root.ReplaceNodes(changes.Keys, (original, node) => changes[original](node)));
            }
        });
    }

    // The ids of the texts in every language. A text that does not parse has no id, and the TextResources check
    // reports it.
    private static HashSet<string> Ids(ValueList<ReadFile<FormsTextResourcesDocument>> files)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var parser = new FormsTextResourcesParser(file.Document);
            foreach (var resource in file.Document.Resources)
            {
                if (parser.TryParse(resource, out var text, out _))
                    ids.Add(text.Id);
            }
        }
        return ids;
    }

    // The key a description names: its own when the app has a text by it, or the one the upgrade renamed it to when
    // the app has a text by that.
    private static string? KeyOf(string description, HashSet<string> ids)
    {
        if (ids.Contains(description))
            return description;
        foreach (var (v8, v9) in TextKeys.Renamed)
        {
            if (v8 == description && ids.Contains(v9))
                return v9;
        }
        return null;
    }

    // The object initializers that set Description of the app library's ValidationIssue.
    private static IEnumerable<(
        InitializerExpressionSyntax Initializer,
        AssignmentExpressionSyntax Description
    )> Initializers(CSharpFile file)
    {
        foreach (var creation in file.Root.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>())
        {
            if (
                creation.Initializer is { } initializer
                && initializer.IsKind(SyntaxKind.ObjectInitializerExpression)
                && Assignment(initializer, Description) is { Left: IdentifierNameSyntax member } description
                && IsValidationIssue(creation, member, file.Semantics)
            )
                yield return (initializer, description);
        }
    }

    private static bool IsValidationIssue(
        BaseObjectCreationExpressionSyntax creation,
        IdentifierNameSyntax description,
        SemanticModel? semantics
    )
    {
        if (semantics is not null)
        {
            var info = semantics.GetSymbolInfo(description);
            return (info.Symbol ?? info.CandidateSymbols.FirstOrDefault())
                    is IPropertySymbol { Name: Description, ContainingType.Name: ValidationIssue } property
                && AppLibrary.Declares(property);
        }

        // A target-typed new does not say its type.
        return creation is ObjectCreationExpressionSyntax { Type: var type }
            && type switch
            {
                IdentifierNameSyntax name => name.Identifier.Text == ValidationIssue,
                QualifiedNameSyntax qualified => qualified.Right.Identifier.Text == ValidationIssue,
                AliasQualifiedNameSyntax aliased => aliased.Name.Identifier.Text == ValidationIssue,
                _ => false,
            };
    }

    private static AssignmentExpressionSyntax DescriptionOf(InitializerExpressionSyntax initializer) =>
        Assignment(initializer, Description)
        ?? throw new InvalidOperationException("The initializer sets no description.");

    private static AssignmentExpressionSyntax? Assignment(InitializerExpressionSyntax initializer, string member) =>
        initializer
            .Expressions.OfType<AssignmentExpressionSyntax>()
            .FirstOrDefault(assignment =>
                assignment.IsKind(SyntaxKind.SimpleAssignmentExpression)
                && assignment.Left is IdentifierNameSyntax name
                && name.Identifier.Text == member
            );

    // The calls of the app library's CreateValidationIssue that pass a description that is not null, with it and the
    // text key.
    private static IEnumerable<(
        InvocationExpressionSyntax Call,
        ArgumentSyntax Description,
        ArgumentSyntax TextKey
    )> DescriptionArguments(CSharpFile file)
    {
        foreach (var call in file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var name = call.Expression switch
            {
                SimpleNameSyntax simple => simple,
                MemberAccessExpressionSyntax access => access.Name,
                _ => null,
            };
            if (
                name?.Identifier.Text == CreateValidationIssue
                && IsCreateValidationIssue(call, file.Semantics)
                && Argument(call.ArgumentList, DescriptionParameter) is { } description
                && !description.Expression.IsKind(SyntaxKind.NullLiteralExpression)
                && Argument(call.ArgumentList, TextKey) is { } textKey
            )
                yield return (call, description, textKey);
        }
    }

    private static bool IsCreateValidationIssue(InvocationExpressionSyntax call, SemanticModel? semantics)
    {
        if (semantics is not null)
        {
            var info = semantics.GetSymbolInfo(call);
            return (info.Symbol ?? info.CandidateSymbols.FirstOrDefault())
                    is IMethodSymbol { Name: CreateValidationIssue } method
                && method.ContainingType.OriginalDefinition.Name == Validator
                && AppLibrary.Declares(method);
        }

        return call.FirstAncestorOrSelf<ClassDeclarationSyntax>()?.BaseList is { } bases
            && bases.Types.Any(type =>
                type.Type
                    is GenericNameSyntax { Identifier.Text: Validator }
                        or QualifiedNameSyntax { Right: GenericNameSyntax { Identifier.Text: Validator } }
            );
    }

    // The argument for a parameter, by its name or by its position.
    private static ArgumentSyntax? Argument(ArgumentListSyntax list, int parameter)
    {
        var arguments = list.Arguments;
        return arguments.FirstOrDefault(argument => argument.NameColon?.Name.Identifier.Text == _parameters[parameter])
            ?? (
                parameter < arguments.Count && arguments.Take(parameter + 1).All(argument => argument.NameColon is null)
                    ? arguments[parameter]
                    : null
            );
    }

    private static InitializerExpressionSyntax ToCustomTextKey(InitializerExpressionSyntax initializer, string? key)
    {
        var description = DescriptionOf(initializer);
        var value = key is null
            ? description.Right
            : SyntaxFactory
                .LiteralExpression(SyntaxKind.StringLiteralExpression, SyntaxFactory.Literal(key))
                .WithTriviaFrom(description.Right);
        return initializer.ReplaceNode(
            description,
            description
                .WithLeft(SyntaxFactory.IdentifierName(CustomTextKey).WithTriviaFrom(description.Left))
                .WithRight(value)
        );
    }

    private static InitializerExpressionSyntax WithoutDescription(InitializerExpressionSyntax initializer) =>
        initializer.WithExpressions(
            Without(initializer.Expressions, initializer.Expressions.IndexOf(DescriptionOf(initializer)))
        );

    // The arguments after the description are named, so that each still goes to its parameter.
    private static InvocationExpressionSyntax WithoutDescriptionArgument(InvocationExpressionSyntax call)
    {
        var arguments = call.ArgumentList.Arguments;
        var index = arguments.IndexOf(
            Argument(call.ArgumentList, DescriptionParameter)
                ?? throw new InvalidOperationException("The call passes no description.")
        );
        for (var i = index + 1; i < arguments.Count && i < _parameters.Length; i++)
        {
            var argument = arguments[i];
            if (argument.NameColon is not null)
                continue;
            arguments = arguments.Replace(
                argument,
                argument
                    .WithNameColon(
                        SyntaxFactory
                            .NameColon(
                                SyntaxFactory.IdentifierName(_parameters[i]),
                                SyntaxFactory.Token(SyntaxKind.ColonToken).WithTrailingTrivia(SyntaxFactory.Space)
                            )
                            .WithLeadingTrivia(argument.GetLeadingTrivia())
                    )
                    .WithExpression(argument.Expression.WithoutLeadingTrivia())
            );
        }
        return call.WithArgumentList(call.ArgumentList.WithArguments(Without(arguments, index)));
    }

    // A list without one item and its comma. When the last item goes and no comma follows it, what followed it, such
    // as the space before a closing brace, follows the item that is last now.
    private static SeparatedSyntaxList<T> Without<T>(SeparatedSyntaxList<T> list, int index)
        where T : SyntaxNode
    {
        var remaining = list.RemoveAt(index);
        if (index == list.Count - 1 && remaining.Count > 0 && list.SeparatorCount < list.Count)
            remaining = remaining.Replace(
                remaining[^1],
                remaining[^1].WithTrailingTrivia(list[index].GetTrailingTrivia())
            );
        return remaining;
    }

    private static int Line(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    private static Finding Moved(AppPath path, int line, string key, string? renamed, string note) =>
        Finding.Changed(
            "csharp.rewrite.moveValidationTextKey",
            $"Moved the text key '{key}' of a validation issue in {path} from Description to CustomTextKey"
                + (renamed is null ? "" : $", as '{renamed}', the key the upgrade gave the text")
                + ". The v9 form shows Description as text, and looks the message up by CustomTextKey."
                + note,
            [new Evidence(path, line, Description)]
        );

    private static Finding RemovedDescription(AppPath path, int line, string note) =>
        Finding.Changed(
            "csharp.rewrite.removeValidationDescription",
            $"Removed Description from a validation issue in {path} that sets it to the same as CustomTextKey. v9 uses "
                + "only CustomTextKey for the message, and sets Description from it."
                + note,
            [new Evidence(path, line, Description)]
        );

    private static Finding BothSet(AppPath path, int line, string note) =>
        Finding.Warning(
            "csharp.rewrite.reviewValidationDescription",
            $"A validation issue in {path} sets both Description and CustomTextKey. v9 uses only CustomTextKey for "
                + "the message, and sets Description from it. Remove Description."
                + note,
            [new Evidence(path, line, Description)]
        );

    private static Finding RemovedArgument(AppPath path, int line, string note) =>
        Finding.Changed(
            "csharp.rewrite.removeDescriptionArgument",
            $"Removed the description argument of a CreateValidationIssue call in {path}, which is the same as textKey. "
                + "v9 uses only textKey for the message, and sets the description from it."
                + note,
            [new Evidence(path, line, CreateValidationIssue)]
        );

    private static Finding BothPassed(AppPath path, int line, string note) =>
        Finding.Warning(
            "csharp.rewrite.reviewDescriptionArgument",
            $"A CreateValidationIssue call in {path} passes both textKey and description. v9 uses only textKey for the "
                + "message, and sets the description from it. Remove the description argument."
                + note,
            [new Evidence(path, line, CreateValidationIssue)]
        );
}
