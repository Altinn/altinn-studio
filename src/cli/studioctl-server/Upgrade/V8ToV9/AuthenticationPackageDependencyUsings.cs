using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Removes the <c>using</c> directives of the namespaces of <see cref="Packages"/>, packages that v8 brought to the
/// app and v9 does not, from a file that uses nothing of the namespace. Such a directive, often one an IDE left, keeps
/// the app from compiling. <see cref="RemovedPlatformCredentialApis.AuthenticationPackageDependencies"/> reports the
/// directives that stay and the code that uses the packages.
/// </summary>
/// <remarks>
/// Only the compiler tells that nothing in a file uses a namespace, so without the project nothing is removed, and
/// <see cref="NamespaceUses.MayUse"/> says when the compiler cannot speak for a file. The file is read as it was before
/// the upgrade, as <see cref="UnusedApplicationInsightsUsings"/> does. An alias and a global using stay. Nothing is
/// removed of a package the app's project references itself, or references a package that brings it, since the app
/// keeps it.
/// </remarks>
internal sealed class AuthenticationPackageDependencyUsings : IMigration
{
    /// <summary>
    /// The packages the app libraries of v8 brought to the app, with <c>Azure.Identity</c>,
    /// <c>Altinn.Common.AccessTokenClient</c> and <c>JWTCookieAuthentication</c>, and v9 does not. The packages that
    /// other migrations handle, such as the Application Insights SDK, are not here.
    /// </summary>
    internal static readonly IReadOnlyList<DependencyPackage> Packages =
    [
        new(
            "Microsoft.Azure.KeyVault",
            [new("Microsoft.Azure.KeyVault")],
            ["Microsoft.Azure.KeyVault", "Microsoft.Azure.KeyVault.WebKey"],
            ["Microsoft.Azure.KeyVault", "Microsoft.Extensions.Configuration.AzureKeyVault"]
        ),
        new(
            "Microsoft.Rest.ClientRuntime",
            [new("Microsoft.Rest")],
            ["Microsoft.Rest.ClientRuntime", "Microsoft.Rest.ClientRuntime.Azure"],
            [
                "Microsoft.Rest.ClientRuntime",
                "Microsoft.Azure.KeyVault",
                "Microsoft.Extensions.Configuration.AzureKeyVault",
            ]
        ),
        new(
            "Microsoft.Azure.Services.AppAuthentication",
            [new("Microsoft.Azure.Services.AppAuthentication")],
            ["Microsoft.Azure.Services.AppAuthentication"],
            ["Microsoft.Azure.Services.AppAuthentication", "Microsoft.Extensions.Configuration.AzureKeyVault"]
        ),
        new(
            "Microsoft.IdentityModel.Clients.ActiveDirectory",
            [new("Microsoft.IdentityModel.Clients.ActiveDirectory")],
            ["Microsoft.IdentityModel.Clients.ActiveDirectory"],
            [
                "Microsoft.IdentityModel.Clients.ActiveDirectory",
                "Microsoft.Azure.Services.AppAuthentication",
                "Microsoft.Extensions.Configuration.AzureKeyVault",
            ]
        ),
        new(
            "Azure.Identity",
            [new("Azure.Identity")],
            ["Azure.Identity"],
            ["Azure.Identity", "Microsoft.Extensions.Azure"]
        ),
        new(
            "Azure.Security.KeyVault.Secrets",
            [new("Azure.Security.KeyVault.Secrets")],
            ["Azure.Security.KeyVault.Secrets"],
            ["Azure.Security.KeyVault.Secrets", "Azure.Extensions.AspNetCore.Configuration.Secrets"]
        ),
        // Every Azure SDK package brings Azure.Core. The namespaces in Azure that are not Azure.Core's are other
        // packages', which the app references or another migration handles.
        new(
            "Azure.Core",
            [new("Azure", Nested: false), new("Azure.Core"), new("Azure.Messaging")],
            ["Azure.Core"],
            ["Azure", "Microsoft.Extensions.Azure"]
        ),
        new(
            "Microsoft.Identity.Client",
            [new("Microsoft.Identity.Client")],
            ["Microsoft.Identity.Client", "Microsoft.Identity.Client.Extensions.Msal"],
            ["Microsoft.Identity", "Azure.Identity", "Microsoft.Data.SqlClient", "Microsoft.Extensions.Azure"]
        ),
        new("System.ClientModel", [new("System.ClientModel")], ["System.ClientModel"], ["System.ClientModel", "Azure"]),
        // BinaryData, in System.
        new("System.Memory.Data", [], ["System.Memory.Data"], ["System.Memory.Data", "System.ClientModel", "Azure"]),
        // Its types are mostly in System.Configuration, which .NET has too, so only the compiler finds a use of them.
        new(
            "System.Configuration.ConfigurationManager",
            [new("System.Configuration.Internal"), new("System.Configuration.Provider")],
            ["System.Configuration.ConfigurationManager"],
            ["System.Configuration.ConfigurationManager", "System.Runtime.Caching", "Microsoft.Data.SqlClient"]
        ),
        new(
            "System.Runtime.Caching",
            [new("System.Runtime.Caching")],
            ["System.Runtime.Caching"],
            ["System.Runtime.Caching", "Microsoft.Data.SqlClient"]
        ),
        new(
            "System.Drawing.Common",
            [
                new("System.Drawing.Design"),
                new("System.Drawing.Drawing2D"),
                new("System.Drawing.Imaging"),
                new("System.Drawing.Printing"),
                new("System.Drawing.Text"),
            ],
            ["System.Drawing.Common"],
            ["System.Drawing.Common"]
        ),
        new(
            "System.Security.Permissions",
            [],
            ["System.Security.Permissions"],
            ["System.Security.Permissions", "System.Configuration.ConfigurationManager"]
        ),
        new(
            "System.Windows.Extensions",
            [new("System.Media")],
            ["System.Windows.Extensions"],
            ["System.Windows.Extensions", "System.Security.Permissions"]
        ),
        new(
            "Microsoft.Win32.SystemEvents",
            [],
            ["Microsoft.Win32.SystemEvents"],
            ["Microsoft.Win32.SystemEvents", "System.Drawing.Common"]
        ),
        new(
            "System.Diagnostics.PerformanceCounter",
            [new("System.Diagnostics.PerformanceData")],
            ["System.Diagnostics.PerformanceCounter"],
            ["System.Diagnostics.PerformanceCounter"]
        ),
        new(
            "System.Security.Cryptography.ProtectedData",
            [],
            ["System.Security.Cryptography.ProtectedData"],
            ["System.Security.Cryptography.ProtectedData", "System.Configuration.ConfigurationManager"]
        ),
    ];

    public string Id => "csharp.authenticationPackageDependencyUsings";
    public string Name => "Unused usings of packages v9 does not bring";
    public string CleanMessage => "No unused using directives of packages v9 does not bring";

    public void Define(MigrationBuilder migration)
    {
        var project = migration.Reads(FormsAppFiles.Project);
        var code = migration.Edits(V8Code.Files);
        var source = migration.ReadsSource(V8Code.Files);
        migration.Runs(run =>
        {
            var projectRead = run.Read(project);
            var projectFile = projectRead is null ? null : ProjectFile.Read(projectRead.Document);
            var lost = Lost(projectFile).SelectMany(package => package.Namespaces).ToList();
            if (lost.Count == 0)
                return;

            var files = run.Open(code);
            if (!files.Any(file => Usings(file.Root, lost).Any()))
                return;

            var before = run.Read(source).ToDictionary(file => file.Path);
            foreach (var file in files)
            {
                if (!before.TryGetValue(file.Path, out var original))
                    continue;

                var used = lost.Where(@namespace => NamespaceUses.MayUse(original, @namespace.Declares)).ToHashSet();
                var directives = Usings(file.Root, lost)
                    .Where(directive => Imported(directive, lost) is { } @namespace && !used.Contains(@namespace))
                    .ToList();
                if (directives.Count == 0)
                    continue;

                run.Report(
                    Finding.Changed(
                        "v9.csharp.authenticationPackageDependencyUsings",
                        $"Removed the using directive(s) in {file.Path} of namespaces whose packages v9 app libraries do not bring: nothing in the file uses them.",
                        [
                            .. directives.Select(directive =>
                                CSharpFile.At(file.Path, directive, $"using {directive.NamespaceOrType}")
                            ),
                        ]
                    )
                );
                file.Replace(
                    RedundantUsings.WithoutBlankLinesAtTheTop(
                        UsingDirectives.RemoveTracked(file.Root.TrackNodes(directives), directives)
                    )
                );
            }
        });
    }

    /// <summary>The packages the app does not keep: those its project does not provide. Without the project, all.</summary>
    internal static IEnumerable<DependencyPackage> Lost(ProjectFile? project) =>
        Packages.Where(package => !package.ProvidedBy(project));

    /// <summary>
    /// The namespace of those a using directive imports, or the namespace of the type it names with an alias or
    /// <c>using static</c>.
    /// </summary>
    internal static PackageNamespace? Imported(UsingDirectiveSyntax directive, IEnumerable<PackageNamespace> namespaces)
    {
        if (directive.Name is not { } name)
            return null;
        var written = Written(name);
        var type = directive.Alias is not null || directive.StaticKeyword.IsKind(SyntaxKind.StaticKeyword);
        var dot = written.LastIndexOf('.');
        var parent = dot >= 0 ? written[..dot] : null;
        return namespaces
            .Where(@namespace =>
                @namespace.Declares(written) || type && parent is not null && @namespace.Declares(parent)
            )
            .OrderByDescending(@namespace => @namespace.Name.Length)
            .Cast<PackageNamespace?>()
            .FirstOrDefault();
    }

    // The plain directives, also with using static, that import one of the namespaces.
    private static IEnumerable<UsingDirectiveSyntax> Usings(
        CompilationUnitSyntax root,
        IReadOnlyList<PackageNamespace> lost
    )
    {
        var index = CSharpFileIndex.Of(root);
        if (!lost.Any(@namespace => index.HasNamespaceTokens(@namespace.Name)))
            return [];
        return root.DescendantNodes()
            .OfType<UsingDirectiveSyntax>()
            .Where(directive =>
                directive.Alias is null
                && directive.GlobalKeyword.IsKind(SyntaxKind.None)
                && Imported(directive, lost) is not null
            );
    }

    // The name without spaces, and without global:: in front, which names the same namespace.
    private static string Written(NameSyntax name)
    {
        var written = string.Concat(name.WithoutTrivia().ToString().Where(c => !char.IsWhiteSpace(c)));
        return written.StartsWith("global::", StringComparison.Ordinal) ? written["global::".Length..] : written;
    }
}

/// <summary>A package that v8 brought to the app, and v9 does not.</summary>
/// <param name="Name">The package, which the app references itself to keep what it uses of it.</param>
/// <param name="Namespaces">The namespaces of the package that .NET and v9 do not have.</param>
/// <param name="Assemblies">The assemblies of the package and of the packages that only it brings.</param>
/// <param name="Providers">
/// The packages that bring it: an app that references one, or a package whose name starts with one and a dot, keeps it.
/// </param>
internal sealed record DependencyPackage(
    string Name,
    IReadOnlyList<PackageNamespace> Namespaces,
    IReadOnlyList<string> Assemblies,
    IReadOnlyList<string> Providers
)
{
    /// <summary>Whether the app's project references a package that brings it. Without the project, it does not.</summary>
    public bool ProvidedBy(ProjectFile? project) =>
        project?.References.Packages.Any(package =>
            package.Operation == ProjectReferenceItems.Operation.Include
            && Providers.Any(provider =>
                package.Name.Equals(provider, StringComparison.OrdinalIgnoreCase)
                || package.Name.StartsWith(provider + ".", StringComparison.OrdinalIgnoreCase)
            )
        )
            is true;
}

/// <summary>A namespace of a <see cref="DependencyPackage"/>.</summary>
/// <param name="Name">The namespace.</param>
/// <param name="Nested">Whether the namespaces in it are the package's too.</param>
internal readonly record struct PackageNamespace(string Name, bool Nested = true)
{
    /// <summary>Whether a name is the namespace, or one in it that is the package's too.</summary>
    public bool Declares(string name) =>
        name == Name || Nested && name.StartsWith(Name + ".", StringComparison.Ordinal);
}
