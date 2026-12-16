using Altinn.Studio.Cli.UpgradeV2.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// v9's <c>PlatformHttpException</c> keeps a copy of the response instead of the response itself. The factory that
/// copies a response is <c>Create</c> instead of <c>CreateAsync</c>, and the constructor takes a status code instead
/// of a response. A response the code builds from a status code only to give the constructor is replaced with that
/// status code.
/// </summary>
/// <remarks>
/// A response that comes from anywhere else may have a body and headers, which only <c>Create</c> copies, and
/// <c>Create</c> is awaited where the constructor is not. A person chooses. <c>Response.StatusCode</c> reads the same in
/// v9 and is left.
/// </remarks>
internal sealed class PlatformHttpExceptionApis : IMigration
{
    private const string Exception = "Altinn.App.Core.Helpers.PlatformHttpException";
    private const string ExceptionType = "PlatformHttpException";
    private const string Response = "System.Net.Http.HttpResponseMessage";
    private const string ResponseType = "HttpResponseMessage";

    public string Id => "csharp.platformHttpExceptionApis";
    public string Name => "PlatformHttpException APIs";
    public string CleanMessage => "No changed PlatformHttpException APIs in use";

    public void Define(MigrationBuilder migration)
    {
        var code = migration.Edits(V8Code.Files);
        migration.Runs(run =>
        {
            var files = run.Open(code);
            var names = CSharpNames.Of(files.Select(file => file.Root));
            foreach (var file in files)
            {
                var meaning = new Meaning(file.Semantics, names);
                var factories = file
                    .Root.DescendantNodes()
                    .OfType<InvocationExpressionSyntax>()
                    .Select(meaning.CreateAsync)
                    .OfType<SimpleNameSyntax>()
                    .ToList();
                var built = new List<ArgumentSyntax>();
                foreach (var creation in file.Root.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>())
                {
                    if (!meaning.CreatesException(creation) || ResponseArgument(creation) is not { } argument)
                        continue;
                    switch (meaning.Classify(argument.Expression))
                    {
                        case Given.Built:
                            built.Add(argument);
                            break;
                        case Given.Response:
                            run.Report(GivenResponse(file, creation));
                            break;
                    }
                }
                if (factories.Count == 0 && built.Count == 0)
                    continue;

                foreach (var factory in factories)
                    run.Report(Renamed(file, factory));
                foreach (var argument in built)
                    run.Report(Unwrapped(file, argument));
                file.Replace(
                    file.Root.ReplaceSyntax(
                        built,
                        (_, rewritten) => StatusCode((ArgumentSyntax)rewritten),
                        factories.Select(factory => factory.Identifier),
                        (_, token) => SyntaxFactory.Identifier("Create").WithTriviaFrom(token),
                        [],
                        (_, trivia) => trivia
                    )
                );
            }
        });
    }

    private enum Given
    {
        Other,
        Built,
        Response,
    }

    // What the compiler says a name in the file means, or else what the code of the app says.
    private sealed class Meaning(SemanticModel? semantics, CSharpNames names)
    {
        // The name of the method of a call of v8's PlatformHttpException.CreateAsync.
        public SimpleNameSyntax? CreateAsync(InvocationExpressionSyntax call)
        {
            if (call.Expression is not MemberAccessExpressionSyntax { Name: IdentifierNameSyntax name } access)
                return null;
            if (name.Identifier.Text != "CreateAsync")
                return null;
            bool library = semantics is null
                ? names.Refers(access.Expression, Exception)
                : semantics.GetSymbolInfo(call).Symbol is IMethodSymbol method && IsException(method.ContainingType);
            return library ? name : null;
        }

        public bool CreatesException(BaseObjectCreationExpressionSyntax creation)
        {
            if (semantics is not null)
                return IsException(semantics.GetTypeInfo(creation).Type);
            return Target(creation) is { } type && names.Refers(type, Exception);
        }

        // A response built from a status code alone can be replaced with the status code. Any other response may
        // carry a body or headers.
        public Given Classify(ExpressionSyntax argument)
        {
            if (semantics is not null)
            {
                if (!IsResponse(semantics.GetTypeInfo(argument).Type))
                    return Given.Other;
                return argument is BaseObjectCreationExpressionSyntax built && FromStatusCode(built)
                    ? Given.Built
                    : Given.Response;
            }

            switch (argument)
            {
                // v8 takes a response first, so new(..) there builds one.
                case ImplicitObjectCreationExpressionSyntax built:
                    return FromStatusCode(built) ? Given.Built : Given.Response;
                case ObjectCreationExpressionSyntax built when IsResponse(built.Type):
                    return FromStatusCode(built) ? Given.Built : Given.Response;
                case IdentifierNameSyntax identifier:
                    var declared = CSharpNames.Declarations(identifier, identifier.Identifier.Text, inMember: true);
                    return declared.Count > 0 && declared.All(type => type is not null && IsResponse(type))
                        ? Given.Response
                        : Given.Other;
                default:
                    return Given.Other;
            }
        }

        // The SDK imports System.Net.Http for the app, without a using directive in its code.
        private bool IsResponse(TypeSyntax type) =>
            type switch
            {
                NullableTypeSyntax nullable => IsResponse(nullable.ElementType),
                IdentifierNameSyntax identifier => identifier.Identifier.Text == ResponseType
                    && !names.Declares(ResponseType),
                _ => names.Refers(type, Response),
            };

        // The type new(..) takes from where it is written: a declaration, or the member it is returned from.
        private static TypeSyntax? Target(BaseObjectCreationExpressionSyntax creation)
        {
            if (creation is ObjectCreationExpressionSyntax { Type: var type })
                return type;
            return creation.Parent switch
            {
                EqualsValueClauseSyntax
                {
                    Parent: VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax declaration },
                } => declaration.Type,
                EqualsValueClauseSyntax { Parent: PropertyDeclarationSyntax property } => property.Type,
                ReturnStatementSyntax or ArrowExpressionClauseSyntax => creation
                    .Ancestors()
                    .FirstOrDefault(node =>
                        node
                            is AnonymousFunctionExpressionSyntax
                                or LocalFunctionStatementSyntax
                                or AccessorDeclarationSyntax
                                or MemberDeclarationSyntax
                    ) switch
                {
                    MethodDeclarationSyntax method => method.ReturnType,
                    LocalFunctionStatementSyntax function => function.ReturnType,
                    PropertyDeclarationSyntax property => property.Type,
                    AccessorDeclarationSyntax
                    {
                        Keyword.Text: "get",
                        Parent.Parent: PropertyDeclarationSyntax property
                    } => property.Type,
                    _ => null,
                },
                _ => null,
            };
        }

        // A response built with one argument, its status code, and nothing set on it.
        private static bool FromStatusCode(BaseObjectCreationExpressionSyntax built) =>
            built
                is {
                    Initializer: null,
                    ArgumentList.Arguments: [{ NameColon: null or { Name.Identifier.Text: "statusCode" } }],
                };

        private static bool IsException(ITypeSymbol? type) =>
            type is { Name: ExceptionType } && type.ToDisplayString() == Exception && AppLibrary.Declares(type);

        private static bool IsResponse(ITypeSymbol? type) => type?.ToDisplayString() == Response;
    }

    // The argument v8 takes the response in: the one named response, or else the first when it has no name.
    private static ArgumentSyntax? ResponseArgument(BaseObjectCreationExpressionSyntax creation)
    {
        if (creation.ArgumentList is not { Arguments: [var first, ..] } arguments)
            return null;
        return arguments.Arguments.FirstOrDefault(argument => argument.NameColon?.Name.Identifier.Text == "response")
            ?? (first.NameColon is null ? first : null);
    }

    // The status code the response was built with, under the name v9 gives the parameter.
    private static ArgumentSyntax StatusCode(ArgumentSyntax argument)
    {
        var built = (BaseObjectCreationExpressionSyntax)argument.Expression;
        if (built.ArgumentList is not { Arguments: [var code] })
            throw new InvalidOperationException("The response was not built from a status code.");
        var status = argument.WithExpression(code.Expression.WithTriviaFrom(built));
        return status.NameColon is { } name
            ? status.WithNameColon(name.WithName(SyntaxFactory.IdentifierName("statusCode").WithTriviaFrom(name.Name)))
            : status;
    }

    private static Finding Renamed(CSharpFile file, SimpleNameSyntax factory) =>
        Finding.Changed(
            "csharp.rewrite.replaceHttpResponse",
            $"Replaced PlatformHttpException.CreateAsync with Create in {file.Path}, which is what v9 calls it.",
            [new Evidence(file.Path, Line(factory), "PlatformHttpException.CreateAsync")]
        );

    private static Finding Unwrapped(CSharpFile file, ArgumentSyntax argument) =>
        Finding.Changed(
            "csharp.rewrite.replaceHttpResponse",
            $"Gave new PlatformHttpException(..) in {file.Path} the status code its response was built with, since "
                + "v9 takes a status code. Where the body and headers of a response matter, use "
                + "await PlatformHttpException.Create(response, message), which copies them.",
            [new Evidence(file.Path, Line(argument), ExceptionType)]
        );

    private static Finding GivenResponse(CSharpFile file, BaseObjectCreationExpressionSyntax creation) =>
        Finding.Manual(
            "csharp.rewrite.reviewHttpResponse",
            $"{file.Path} gives new PlatformHttpException(..) a response, and v9 takes a status code. Use "
                + "await PlatformHttpException.Create(response, message) to keep the body and headers of the response, "
                + "or new PlatformHttpException(response.StatusCode, message).",
            [new Evidence(file.Path, Line(creation), ExceptionType)]
        );

    private static int Line(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
}
