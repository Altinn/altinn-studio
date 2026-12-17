using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.Forms;

/// <summary>
/// The namespaces a project imports in every file of it: those the SDK imports with implicit usings, and those the
/// project's <c>Using</c> items import.
/// </summary>
/// <remarks>
/// A condition on the property or on an item is not read, so what it decides is taken to apply.
/// </remarks>
internal static class ProjectGlobalUsings
{
    // Microsoft.NET.Sdk, in Microsoft.NET.Sdk.CSharp.props.
    public static IReadOnlyList<string> Sdk { get; } =
    [
        "System",
        "System.Collections.Generic",
        "System.IO",
        "System.Linq",
        "System.Net.Http",
        "System.Threading",
        "System.Threading.Tasks",
    ];

    // Microsoft.NET.Sdk.Web, beside those of Microsoft.NET.Sdk.
    public static IReadOnlyList<string> WebSdk { get; } =
    [
        "System.Net.Http.Json",
        "Microsoft.AspNetCore.Builder",
        "Microsoft.AspNetCore.Hosting",
        "Microsoft.AspNetCore.Http",
        "Microsoft.AspNetCore.Routing",
        "Microsoft.Extensions.Configuration",
        "Microsoft.Extensions.DependencyInjection",
        "Microsoft.Extensions.Hosting",
        "Microsoft.Extensions.Logging",
    ];

    // Microsoft.NET.Sdk.Worker, beside those of Microsoft.NET.Sdk.
    private static readonly string[] _workerSdk =
    [
        "Microsoft.Extensions.Configuration",
        "Microsoft.Extensions.DependencyInjection",
        "Microsoft.Extensions.Hosting",
        "Microsoft.Extensions.Logging",
    ];

    public static IReadOnlySet<string> Of(ProjectFile project)
    {
        var namespaces = new HashSet<string>(StringComparer.Ordinal);
        if (ImplicitUsings(project))
        {
            namespaces.UnionWith(Sdk);
            var sdk = project.Sdk ?? "";
            if (sdk.Contains("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase))
                namespaces.UnionWith(WebSdk);
            else if (sdk.Contains("Microsoft.NET.Sdk.Worker", StringComparison.OrdinalIgnoreCase))
                namespaces.UnionWith(_workerSdk);
        }

        // The SDK adds its items before the project's, so a Remove item takes away one of them too. An aliased or
        // static item does not bring the types of a namespace into scope by their names.
        foreach (var global in project.Usings)
        {
            if (global.Operation == ProjectReferenceItems.Operation.Remove)
                namespaces.Remove(global.Name);
            else if (global.Operation == ProjectReferenceItems.Operation.Include && !global.Aliased && !global.Static)
                namespaces.Add(global.Name);
        }

        return namespaces;
    }

    // The last value the file sets is the one MSBuild reads. The SDK takes both values as on.
    private static bool ImplicitUsings(ProjectFile project) =>
        project
            .Properties.LastOrDefault(property =>
                string.Equals(property.Name, "ImplicitUsings", StringComparison.OrdinalIgnoreCase)
            )
            ?.Value
            is { } value
        && Enables(value);

    public static bool Enables(string value) =>
        (
            string.Equals(value, "enable", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
        );
}
