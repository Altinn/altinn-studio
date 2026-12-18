using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.Forms;

/// <summary>The kinds of file a forms app has. A migration declares the ones it reads and edits.</summary>
internal static class FormsAppFiles
{
    /// <summary>The app's project: what MSBuild builds it with, and the packages it references.</summary>
    public static readonly AppFile<ProjectFileDocument> Project = new(AppPaths.Project, ProjectFileDocument.TryParse);

    /// <summary>
    /// Every MSBuild project file in the repository, used to find projects that depend on the app's own project.
    /// </summary>
    public static readonly AppFileSet<ProjectFileDocument> Projects = new("**/*.csproj", ProjectFileDocument.TryParse);

    /// <summary>MSBuild properties imported before the app's project from its own folder.</summary>
    public static readonly AppFile<ProjectFileDocument> AppBuildProps = new(
        AppPaths.App + "/" + AppPaths.BuildPropsName,
        ProjectFileDocument.TryParse
    );

    /// <summary>MSBuild properties imported before the app's project from the repository root.</summary>
    public static readonly AppFile<ProjectFileDocument> RootBuildProps = new(
        AppPaths.BuildPropsName,
        ProjectFileDocument.TryParse
    );

    /// <summary>MSBuild targets imported after the app's project from its own folder.</summary>
    public static readonly AppFile<ProjectFileDocument> AppBuildTargets = new(
        AppPaths.App + "/" + AppPaths.BuildTargetsName,
        ProjectFileDocument.TryParse
    );

    /// <summary>MSBuild targets imported after the app's project from the repository root.</summary>
    public static readonly AppFile<ProjectFileDocument> RootBuildTargets = new(
        AppPaths.BuildTargetsName,
        ProjectFileDocument.TryParse
    );

    public static readonly AppFile<FormsApplicationMetadataDocument> Metadata = new(
        AppPaths.Metadata,
        FormsApplicationMetadataDocument.TryParse
    );

    /// <summary>The texts of the app, one file for each language.</summary>
    public static readonly AppFileSet<FormsTextResourcesDocument> TextResources = new(
        AppPaths.Texts + "/" + AppPaths.TextResourceFilePattern,
        FormsTextResourcesDocument.TryParse
    );

    /// <summary>The calculations of the data models, one file for each data type that has any.</summary>
    public static readonly AppFileSet<FormsCalculationsDocument> Calculations = new(
        AppPaths.Models + "/" + AppPaths.CalculationFilePattern,
        FormsCalculationsDocument.TryParse
    );

    /// <summary>The JSON schemas of the data models, one file for each data type.</summary>
    public static readonly AppFileSet<FormsDataModelSchemaDocument> Schemas = new(
        AppPaths.Models + "/" + AppPaths.SchemaFilePattern,
        FormsDataModelSchemaDocument.TryParse
    );

    /// <summary>The process: the tasks an instance goes through, and the order it goes through them in.</summary>
    public static readonly AppFile<FormsProcessDocument> Process = new(AppPaths.Process, FormsProcessDocument.TryParse);

    /// <summary>The settings files of the app: <c>appsettings.json</c> and the one for each environment.</summary>
    public static readonly AppFileSet<AppSettingsDocument> AppSettings = new(
        AppPaths.App + "/" + AppPaths.AppSettingsFilePattern,
        AppSettingsDocument.TryParse
    );

    /// <summary>
    /// Every <c>appsettings*.json</c> file in the repository, including sibling projects beside <c>App/</c>.
    /// </summary>
    public static readonly AppFileSet<AppSettingsDocument> AllAppSettings = new(
        "**/" + AppPaths.AppSettingsFilePattern,
        AppSettingsDocument.TryParse
    );

    /// <summary>The pages of the app's forms: the files of every <c>layouts</c> folder among the UI folders.</summary>
    public static readonly AppFileSet<FormsLayoutDocument> Layouts = new(
        AppPaths.Ui + "/**/" + AppPaths.LayoutsFolderName + "/*.json",
        FormsLayoutDocument.TryParse
    );

    /// <summary>
    /// Which folder of <c>App/ui</c> has the pages of which tasks in a v8 app, and which data type they fill in.
    /// </summary>
    public static readonly AppFile<FormsLayoutSetsDocument> LayoutSets = new(
        AppPaths.LayoutSets,
        FormsLayoutSetsDocument.TryParse
    );

    /// <summary>Files directly in <c>App/ui</c>, checked so task folders and global settings do not collide with them.</summary>
    public static readonly RawFiles UiRootFiles = new(AppPaths.Ui + "/*");

    /// <summary>The files of the folders of <c>App/ui</c>, which are moved as they are when a folder moves.</summary>
    public static readonly RawFiles UiFolderFiles = new(AppPaths.Ui + "/*/**/*");

    /// <summary>
    /// The settings of each folder of <c>App/ui</c>: in a v9 app, the data type the pages of the task the folder is named
    /// for fill in.
    /// </summary>
    public static readonly AppFileSet<FormsUiSettingsDocument> UiFolderSettings = new(
        AppPaths.Ui + "/*/" + AppPaths.TaskSettingsFileName,
        FormsUiSettingsDocument.TryParse
    );

    /// <summary>The settings of every page of a v9 app.</summary>
    public static readonly AppFile<FormsUiSettingsDocument> UiSettings = new(
        AppPaths.UiSettings,
        FormsUiSettingsDocument.TryParse
    );

    /// <summary>
    /// The rules of each layout set of a v8 app: when components are hidden, and what is written into the data model
    /// when a field changes.
    /// </summary>
    public static readonly AppFileSet<FormsRuleConfigurationDocument> RuleConfigurations = new(
        AppPaths.Ui + "/*/RuleConfiguration.json",
        FormsRuleConfigurationDocument.TryParse
    );

    /// <summary>
    /// The functions the rules of each layout set call. They are JavaScript, which only a migration that converts
    /// them reads.
    /// </summary>
    public static readonly RawFiles RuleHandlers = new(AppPaths.Ui + "/*/RuleHandler.js");

    /// <summary>
    /// The lists of options the app serves by id. Read as raw files and parsed only when a rule needs their values, so
    /// an unreadable file never blocks a migration.
    /// </summary>
    public static readonly RawFiles Options = new(AppPaths.Options + "/*.json");

    /// <summary>Every C# source file in the repository, including test projects, read as syntax only.</summary>
    public static readonly CSharpFiles AllCode = new("**/*.cs");

    /// <summary>The launch profiles that <c>dotnet run</c> and the IDEs start the app with on a developer's machine.</summary>
    public static readonly AppFile<LaunchSettingsDocument> LaunchSettings = new(
        AppPaths.App + "/" + AppPaths.LaunchSettingsInProject,
        LaunchSettingsDocument.TryParse
    );

    /// <summary>The container build file at the repository root.</summary>
    public static readonly AppFile<DockerfileDocument> Dockerfile = new(
        AppPaths.Dockerfile,
        DockerfileDocument.TryParse
    );

    /// <summary>What the container build leaves out of what it copies, beside the Dockerfile at the root.</summary>
    public static readonly AppFile<DockerignoreDocument> Dockerignore = new(
        AppPaths.Dockerignore,
        DockerignoreDocument.TryParse
    );

    /// <summary>
    /// The files at the repository's root that MSBuild and NuGet read for the app's project when the build copies
    /// them: MSBuild's, by their exact names, and NuGet's configuration, which it finds in any case.
    /// </summary>
    public static readonly ValueList<RawFiles> RootBuildFiles =
    [
        new(AppPaths.BuildPropsName),
        new(AppPaths.BuildTargetsName),
        new(AppPaths.PackagesPropsName),
        new("*.config"),
        new("*.Config"),
    ];

    /// <summary>The Docker Compose files at the repository root, which may build a service with its Dockerfile.</summary>
    public static readonly ValueList<RawFiles> ComposeFiles =
    [
        .. ComposeFile.RootPatterns.Select(pattern => new RawFiles(pattern)),
    ];

    /// <summary>The central package versions for the app's project from its own folder.</summary>
    public static readonly AppFile<ProjectFileDocument> AppPackagesProps = new(
        AppPaths.App + "/" + AppPaths.PackagesPropsName,
        ProjectFileDocument.TryParse
    );

    /// <summary>The central package versions for the app's project from the repository root.</summary>
    public static readonly AppFile<ProjectFileDocument> RootPackagesProps = new(
        AppPaths.PackagesPropsName,
        ProjectFileDocument.TryParse
    );

    /// <summary>An app-folder container build file, when a repository keeps one beside <c>App.csproj</c>.</summary>
    public static readonly AppFile<DockerfileDocument> AppDockerfile = new(
        AppPaths.App + "/" + AppPaths.Dockerfile,
        DockerfileDocument.TryParse
    );

    /// <summary>The VS Code launch configuration at the repository root.</summary>
    public static readonly AppFile<VsCodeLaunchDocument> VsCodeLaunch = new(
        AppPaths.VsCodeLaunch,
        VsCodeLaunchDocument.TryParse
    );

    /// <summary>The VS Code launch configuration inside <c>App/</c>.</summary>
    public static readonly AppFile<VsCodeLaunchDocument> AppVsCodeLaunch = new(
        AppPaths.App + "/" + AppPaths.VsCodeLaunch,
        VsCodeLaunchDocument.TryParse
    );

    /// <summary>The authorization policy: who may do what with the instances of the app, and when.</summary>
    public static readonly AppFile<FormsPolicyDocument> Policy = new(AppPaths.Policy, FormsPolicyDocument.TryParse);

    public static readonly AppFile<FormsIndexDocument> IndexPage = new(AppPaths.Index, FormsIndexDocument.TryParse);
    public static readonly AppFile<FormsFooterDocument> Footer = new(AppPaths.Footer, FormsFooterDocument.TryParse);
    public static readonly RawFiles UiFiles = new(AppPaths.Ui + "/**/*");
    public static readonly RawFiles TextFiles = new(AppPaths.Texts + "/**/*");

    // Frontend upgrades include every JSON file in the texts folder, whatever its name.
    public static readonly AppFileSet<FormsTextResourcesDocument> FrontendTexts = new(
        AppPaths.Texts + "/*.json",
        FormsTextResourcesDocument.TryParse
    );

    public static readonly AppFile<JsonSchemaDocument> MetadataSchema = new(
        AppPaths.Metadata,
        JsonSchemaDocument.TryParse
    );
    public static readonly AppFile<JsonSchemaDocument> FooterSchema = new(AppPaths.Footer, JsonSchemaDocument.TryParse);
    public static readonly AppFile<JsonSchemaDocument> LayoutSetsSchema = new(
        AppPaths.LayoutSets,
        JsonSchemaDocument.TryParse
    );
    public static readonly AppFileSet<JsonSchemaDocument> SettingsSchemas = new(
        AppPaths.Ui + "/*/" + AppPaths.TaskSettingsFileName,
        JsonSchemaDocument.TryParse
    );
    public static readonly AppFileSet<FormsLayoutDocument> LayoutSetPages = new(
        AppPaths.Ui + "/*/layouts/*.json",
        FormsLayoutDocument.TryParse
    );
    public static readonly AppFileSet<JsonSchemaDocument> PageSchemas = new(
        AppPaths.Ui + "/*/layouts/*.json",
        JsonSchemaDocument.TryParse
    );
    public static readonly AppFileSet<JsonSchemaDocument> TextSchemas = new(
        AppPaths.Texts + "/*.json",
        JsonSchemaDocument.TryParse
    );

    /// <summary>The legacy Razor index page that loads the frontend in v8 apps.</summary>
    public static readonly RawFiles Index = new(AppPaths.Index);

    /// <summary>The external stylesheets and scripts v9 loads into the generated index page.</summary>
    public static readonly AppFile<FormsBrowserAssetsDocument> Assets = new(
        AppPaths.Assets,
        FormsBrowserAssetsDocument.TryParse
    );

    /// <summary>Custom CSS files v9 automatically includes in the generated index page.</summary>
    public static readonly RawFiles CustomCss = new(AppPaths.WebRoot + "/custom-css/*.css");

    /// <summary>Custom JS files v9 automatically includes in the generated index page.</summary>
    public static readonly RawFiles CustomJs = new(AppPaths.WebRoot + "/custom-js/*.js");

    /// <summary>Every file inside the app's folder, by its path as the file system spells it.</summary>
    public static readonly RawFiles AppFiles = new(AppPaths.App + "/**");

    /// <summary>
    /// Every JSON file under <c>App/</c>, read as raw files so option lists and unrelated broken JSON files do not
    /// block the upgrade when rewriting <c>$schema</c> references.
    /// </summary>
    public static readonly RawFiles AppJsonFiles = new(AppPaths.App + "/**/*.json");
}
