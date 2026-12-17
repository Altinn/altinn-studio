using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V7ToV8;

/// <summary>v8 splits the interfaces between namespaces by service. The old names are obsolete with error.</summary>
internal sealed class V7Interfaces : IMigration
{
    private const string Old = "Altinn.App.Core.Interface";
    private static readonly Dictionary<string, string> _moved = new(StringComparer.Ordinal)
    {
        ["IAppEvents"] = "Altinn.App.Core.Internal.App.IAppEvents",
        ["IApplication"] = "Altinn.App.Core.Internal.App.IApplicationClient",
        ["IAppResources"] = "Altinn.App.Core.Internal.App.IAppResources",
        ["IAuthentication"] = "Altinn.App.Core.Internal.Auth.IAuthenticationClient",
        ["IAuthorization"] = "Altinn.App.Core.Internal.Auth.IAuthorizationClient",
        ["IData"] = "Altinn.App.Core.Internal.Data.IDataClient",
        ["IDSF"] = "Altinn.App.Core.Internal.Registers.IPersonClient",
        ["IPersonLookup"] = "Altinn.App.Core.Internal.Registers.IPersonClient",
        ["IPersonRetriever"] = "Altinn.App.Core.Internal.Registers.IPersonClient",
        ["IER"] = "Altinn.App.Core.Internal.Registers.IOrganizationClient",
        ["IRegister"] = "Altinn.App.Core.Internal.Registers.IAltinnPartyClient",
        ["IEvents"] = "Altinn.App.Core.Internal.Events.IEventsClient",
        ["IInstance"] = "Altinn.App.Core.Internal.Instances.IInstanceClient",
        ["IInstanceEvent"] = "Altinn.App.Core.Internal.Instances.IInstanceEventClient",
        ["IPrefill"] = "Altinn.App.Core.Internal.Prefill.IPrefill",
        ["IProcess"] = "Altinn.App.Core.Internal.Process.IProcessClient",
        ["IProfile"] = "Altinn.App.Core.Internal.Profile.IProfileClient",
        ["ISecrets"] = "Altinn.App.Core.Internal.Secrets.ISecretsClient",
        ["IUserTokenProvider"] = "Altinn.App.Core.Internal.Auth.IUserTokenProvider",
    };

    public string Id => "csharp.v7Interfaces";
    public string Name => "App library interfaces and imports";

    public void Define(MigrationBuilder migration)
    {
        var code = migration.Edits(V7Code.Files);
        migration.Runs(run =>
        {
            var files = run.Open(code);
            var names = CSharpNames.Of(files.Select(file => file.Root));
            foreach (var file in files)
                Move(file, names, run);
        });
    }

    private static void Move(CSharpFile file, CSharpNames names, MigrationRun run)
    {
        var imports = new HashSet<string>(StringComparer.Ordinal);
        var edits = new Dictionary<NameSyntax, TypeSyntax>();
        foreach (var name in file.Root.DescendantNodes().OfType<NameSyntax>())
        {
            if (name.Parent is QualifiedNameSyntax or AliasQualifiedNameSyntax or NameEqualsSyntax)
                continue;
            var simple = name.GetLastToken().ValueText;
            if (!_moved.ContainsKey(simple) && simple != "ITaskEvents")
                continue;

            var full = Old + "." + simple;
            if (file.Semantics is { } semantics)
            {
                var symbol = semantics.GetSymbolInfo(name, run.Token).Symbol;
                if (!AppLibrary.Declares(symbol) || symbol?.ToDisplayString() != full)
                    continue;
            }
            else if (!SyntaxFacts.IsInNamespaceOrTypeContext(name) || !names.Refers(name, full))
                continue;

            if (simple == "ITaskEvents")
            {
                // The replacement named by the obsolete attribute does not exist in 8.7.
                run.Report(
                    Finding.Manual(
                        "csharp.taskEvents",
                        $"Replace ITaskEvents in {file.Path} with the process task event handlers. v8.7 has no ITaskEvents implementation contract.",
                        [V7Code.At(file, name)]
                    )
                );
                continue;
            }

            var target = _moved[simple];
            // The compiler finds the old interface by its name, and that is the one whose import goes away. So it is
            // asked only about an interface that has a new name.
            bool renamed = !target.EndsWith("." + simple, StringComparison.Ordinal);
            var written =
                renamed && file.Semantics is not null
                    ? TypeName.Written(target, name, file.Semantics, names, [])
                    : TypeName.OfTheNewLibrary(target, name, names, []);
            if (written.Import is { } ns)
                imports.Add(ns);
            edits.Add(name, written.Name.WithTriviaFrom(name));
            run.Report(
                Finding.Changed(
                    "csharp.moveInterface",
                    $"Changed {name} to {target} in {file.Path}.",
                    [V7Code.At(file, name)]
                )
            );
        }
        var root = file.Root.ReplaceNodes(edits.Keys, (before, _) => edits[before]);
        var old = root.DescendantNodes()
            .OfType<UsingDirectiveSyntax>()
            .Where(u => u.Alias is null && u.Name?.ToString() is Old or "global::Altinn.App.Core.Interface")
            .ToList();
        if (old.Count == 0 && edits.Count == 0)
            return;
        foreach (var directive in old)
            run.Report(
                Finding.Changed(
                    "csharp.removeInterfaceImport",
                    $"Removed using {Old} in {file.Path}.",
                    [V7Code.At(file, directive)]
                )
            );
        root = root.RemoveNodes(old, SyntaxRemoveOptions.KeepExteriorTrivia) ?? root;
        root = UsingDirectives.Add(root, imports);
        file.Replace(root);
    }
}
