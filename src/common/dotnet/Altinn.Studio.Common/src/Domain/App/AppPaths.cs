using System;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Conventional paths from the repository root, with forward slashes and no trailing separator.
/// A convention says where to look. Only a source can establish that a file exists and how its name is spelled.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
static class AppPaths
{
    /// <summary>The deployment specification.</summary>
    public const string Spec = "deployment/app.yaml";

    /// <summary>The container build file at the repository root.</summary>
    public const string Dockerfile = "Dockerfile";

    /// <summary>What the container build leaves out of what it copies, beside the Dockerfile at the root.</summary>
    public const string Dockerignore = ".dockerignore";

    /// <summary>The VS Code launch configuration relative to a workspace or project root.</summary>
    public const string VsCodeLaunch = ".vscode/launch.json";

    /// <summary>The app project directory in the template.</summary>
    public const string App = "App";

    /// <summary>The project created by the template. An app may rename it.</summary>
    public const string Project = App + "/App.csproj";

    /// <summary>The MSBuild properties file imported before the project.</summary>
    public const string BuildPropsName = "Directory.Build.props";

    /// <summary>The MSBuild targets file imported after the project.</summary>
    public const string BuildTargetsName = "Directory.Build.targets";

    /// <summary>The central NuGet package version declarations.</summary>
    public const string PackagesPropsName = "Directory.Packages.props";

    /// <summary>The local launch profiles, relative to a project's folder.</summary>
    public const string LaunchSettingsInProject = "Properties/launchSettings.json";

    /// <summary>The entry point in the template.</summary>
    public const string Program = App + "/Program.cs";

    /// <summary>The project settings shared by all environments.</summary>
    public const string AppSettingsFileName = "appsettings.json";

    /// <summary>The file pattern for the base settings and environment-specific variants.</summary>
    public const string AppSettingsFilePattern = "appsettings*.json";

    /// <summary>The Razor page that loads the frontend in older apps.</summary>
    public const string Index = App + "/views/Home/Index.cshtml";

    /// <summary>The directory of generated data models.</summary>
    public const string Models = App + "/models";

    /// <summary>
    /// The file pattern for the calculations of a data model, named for its data type. A file needs a name before
    /// the ending to be one: the app reads none for a data type without a name.
    /// </summary>
    public const string CalculationFilePattern = "?*.calculation.json";

    /// <summary>The file pattern for the JSON schema of a data model, named for its data type.</summary>
    public const string SchemaFilePattern = "*.schema.json";

    /// <summary>The directory of option lists.</summary>
    public const string Options = App + "/options";

    /// <summary>The directory of static content.</summary>
    public const string WebRoot = App + "/wwwroot";

    /// <summary>The app configuration directory.</summary>
    public const string Config = App + "/config";

    /// <summary>The scripts and stylesheets that the frontend loads.</summary>
    public const string Assets = Config + "/assets.json";

    /// <summary>The file name of the app's metadata.</summary>
    public const string MetadataFileName = "applicationmetadata.json";

    /// <summary>The app's metadata and data type declarations.</summary>
    public const string Metadata = Config + "/" + MetadataFileName;

    /// <summary>The BPMN process definition.</summary>
    public const string Process = Config + "/process/process.bpmn";

    /// <summary>The authorization policy.</summary>
    public const string Policy = Config + "/authorization/policy.xml";

    /// <summary>The directory of text resources.</summary>
    public const string Texts = Config + "/texts";

    /// <summary>The file pattern for the app's individual languages.</summary>
    public const string TextResourceFilePattern = "resource.*.json";

    /// <summary>The directory of layout sets or task folders.</summary>
    public const string Ui = App + "/ui";

    /// <summary>The footer below the app's pages.</summary>
    public const string Footer = Ui + "/footer.json";

    /// <summary>The name of the layout set declarations in older apps.</summary>
    public const string LayoutSetsFileName = "layout-sets.json";

    /// <summary>The layout set declarations in older apps.</summary>
    public const string LayoutSets = Ui + "/" + LayoutSetsFileName;

    /// <summary>The directory of pages within a UI folder.</summary>
    public const string LayoutsFolderName = "layouts";

    /// <summary>The name shared by global and per-folder UI settings.</summary>
    public const string TaskSettingsFileName = "Settings.json";

    /// <summary>The global settings shared by UI folders.</summary>
    public const string UiSettings = Ui + "/" + TaskSettingsFileName;

    /// <summary>The settings of a single UI folder, such as a task or subform.</summary>
    public static string TaskSettings(string folder)
    {
        if (folder is null || folder.AsSpan().IndexOf('/') >= 0 || !IsRelative(folder))
        {
            throw new ArgumentException("Expected a single UI folder name.", nameof(folder));
        }

        return Ui + "/" + folder + "/" + TaskSettingsFileName;
    }

    /// <summary>Expresses a convention under <see cref="App"/> relative to the project directory.</summary>
    public static string ProjectRelative(string path)
    {
        const string prefix = App + "/";
        if (path is null || !path.StartsWith(prefix, StringComparison.Ordinal) || !IsRelative(path))
        {
            throw new ArgumentException("Expected a repository path under " + prefix, nameof(path));
        }

        return path.Substring(prefix.Length);
    }

    // Both sources and build analyzers discover UI folders by their settings. A compiler supplies absolute
    // paths and matches the runtime's exact spelling. A repository reader also accepts Windows casing.
    internal static string? TaskFolder(string path, string uiPrefix, StringComparison comparison)
    {
        const string suffix = "/" + TaskSettingsFileName;
        int length = path.Length - uiPrefix.Length - suffix.Length;
        if (length <= 0 || !path.StartsWith(uiPrefix, comparison) || !path.EndsWith(suffix, comparison))
        {
            return null;
        }

        return path.IndexOf('/', uiPrefix.Length, length, StringComparison.Ordinal) < 0
            ? path.Substring(uiPrefix.Length, length)
            : null;
    }

    // A relative path whose segments are not empty, . or .., without \ or NUL. It has no : either, which on Windows
    // names a drive, as in C:/x, or a stream of a file.
    internal static bool IsRelative(string value)
    {
        int start = 0;
        for (int i = 0; i <= value.Length; i++)
        {
            if (i < value.Length && value[i] is '\\' or '\0' or ':')
            {
                return false;
            }

            if (i == value.Length || value[i] == '/')
            {
                int length = i - start;
                bool dots =
                    (length == 1 && value[start] == '.')
                    || (length == 2 && value[start] == '.' && value[start + 1] == '.');
                if (length == 0 || dots)
                {
                    return false;
                }

                start = i + 1;
            }
        }

        return true;
    }
}
