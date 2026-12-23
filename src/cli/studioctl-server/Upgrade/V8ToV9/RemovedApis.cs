using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Tells a person where the code of the app uses an API of the app library that v9 removed or changed, and that no
/// migration changes: one finding for each <see cref="RemovedApi"/> that finds a use, with how to change it and every
/// place it is used. It changes nothing.
/// </summary>
/// <remarks>
/// A use that a migration before this one changes, or leaves to a person with its own finding, is not found again.
/// So most of the detectors read the code as those migrations left it. The ones that find a use by what a name meant
/// in v8 read the code before the upgrade when the project is loaded, since the compiler does not find in v8 what a
/// migration moved to v9. Without the project they read the code as it was left too.
/// </remarks>
internal sealed class RemovedApis : IMigration
{
    /// <summary>The detectors, in the order a person is told what they find.</summary>
    public static readonly IReadOnlyList<RemovedApi> All =
    [
        RemovedProcessApis.TaskEvents,
        RemovedProcessApis.ProcessEnd,
        RemovedProcessApis.AppEvents,
        RemovedProcessApis.PdfFormatter,
        RemovedProcessApis.EventReceiver,
        RemovedProcessApis.ServiceTaskResults,
        RemovedEFormidlingApis.ShipmentInterfaces,
        RemovedEFormidlingApis.Enablement,
        RemovedEFormidlingApis.Extensions,
        RemovedEFormidlingApis.Endpoints,
        RemovedEFormidlingApis.NestedStatusTypes,
        RemovedEFormidlingApis.ArkivmeldingLists,
        RemovedEFormidlingApis.DocumentTypes,
        RemovedEFormidlingApis.QualifiedNames,
        RemovedProcessApis.InternalHandlers,
        RemovedProcessApis.DataLockers,
        RemovedCorrespondenceApis.Authorisation,
        RemovedCorrespondenceApis.Fields,
        RemovedCorrespondenceApis.Recipients,
        RemovedServiceApis.ResponseReflection,
        RemovedServiceApis.ResponseSnapshot,
        RemovedMaskinportenApis.TokenProvider,
        RemovedMaskinportenApis.StatusHandlers,
        RemovedMaskinportenApis.UndeclaredPackage,
        RemovedMaskinportenApis.ConditionalPackage,
        RemovedMaskinportenApis.DeclaredPackage,
        RemovedMaskinportenApis.ClientOverride,
        RemovedServiceApis.MetadataAccess,
        RemovedServiceApis.BinaryData,
        RemovedServiceApis.CalculationConfig,
        RemovedServiceApis.ServiceTypes,
        RemovedServiceApis.ApiTypes,
        RemovedServiceApis.SecurityHeaders,
        RemovedServiceApis.FeatureManagement,
        RemovedServiceApis.AppPaths,
        RemovedServiceApis.AppTypes,
        RemovedTelemetryApis.ApplicationInsights,
        RemovedTelemetryApis.OtlpExporter,
        RemovedKeyVaultApis.SecretsClient,
        RemovedKeyVaultApis.KeyVaultConfiguration,
        RemovedPlatformCredentialApis.SubscriptionKey,
        RemovedPlatformCredentialApis.AccessToken,
        RemovedPlatformCredentialApis.AuthenticationPackage,
        RemovedPlatformCredentialApis.AuthenticationPackageDependencies,
        RemovedPlatformCredentialApis.ClaimTypes,
    ];

    private readonly IReadOnlyList<RemovedApi> _detectors;

    public RemovedApis()
        : this(All) { }

    /// <summary>Some of the detectors, for a test of one.</summary>
    internal RemovedApis(params IReadOnlyList<RemovedApi> detectors) => _detectors = detectors;

    public string Id => "csharp.removedApis";
    public string Name => "Removed v9 C# APIs";
    public string CleanMessage => "No removed or changed v9 C# APIs in use";

    public void Define(MigrationBuilder migration)
    {
        var project = migration.Reads(FormsAppFiles.Project);
        var left = migration.Reads(V8Code.Files);
        var source = migration.ReadsSource(V8Code.Files);
        migration.Runs(run =>
        {
            var projectRead = run.Read(project);
            var projectFile = projectRead is null ? null : ProjectFile.Read(projectRead.Document);
            var globalUsings = projectFile is null
                ? new HashSet<string>(StringComparer.Ordinal)
                : ProjectGlobalUsings.Of(projectFile);
            var asLeft = run.Read(left);
            var before = run.Read(source);
            var leftNames = CSharpNames.Of(asLeft.Select(file => file.Root));

            ApiFile Left(CSharpSource file) =>
                new(file.Path, file.Root, file.Semantics, leftNames, null, projectFile, globalUsings);
            var leftFiles = asLeft.Select(Left).ToList();

            // With the project, the code before the upgrade, and the code as it was left where the compiler does not
            // compile a file. A file a migration created has no code before the upgrade.
            var leftByPath = asLeft.ToDictionary(file => file.Path);
            var meaningFiles = before
                .Where(file => file.Semantics is not null)
                .Select(file => new ApiFile(
                    file.Path,
                    file.Root,
                    file.Semantics,
                    leftNames,
                    leftByPath.GetValueOrDefault(file.Path)?.Root,
                    projectFile,
                    globalUsings
                ))
                .ToList();
            var understood = meaningFiles.Select(file => file.Path).ToHashSet();
            meaningFiles.AddRange(leftFiles.Where(file => !understood.Contains(file.Path)).Select(WithoutMeaning));

            foreach (var detector in _detectors)
            {
                var evidence = (detector.ByMeaning ? meaningFiles : leftFiles)
                    .SelectMany(file => detector.Find(file).Select(use => At(file, use)))
                    .Concat(InProject(detector, projectRead?.Path, projectFile))
                    .Distinct()
                    .OrderBy(place => place.Path.Value, StringComparer.Ordinal)
                    .ThenBy(place => place.Line)
                    .ThenBy(place => place.Symbol, StringComparer.Ordinal)
                    .ToList();
                if (evidence.Count > 0)
                    run.Report(
                        detector.Manual
                            ? Finding.Manual(detector.Code, detector.Summary, [.. evidence])
                            : Finding.Warning(detector.Code, detector.Summary, [.. evidence])
                    );
            }
        });
    }

    // A detector that finds a use by what a name meant decides from the syntax when the compiler cannot say.
    private static ApiFile WithoutMeaning(ApiFile file) => file with { Semantics = null };

    private static Evidence At(ApiFile file, ApiUse use) => CSharpFile.At(file.Path, use.At, use.Symbol);

    private static IEnumerable<Evidence> InProject(RemovedApi detector, AppPath? path, ProjectFile? project) =>
        detector.InProject is { } find && path is { } at && project is not null
            ? find(project).Select(symbol => new Evidence(at, Symbol: symbol))
            : [];
}

/// <summary>
/// What a person is told about one API of the app library that v9 removed or changed, and where the code uses it.
/// </summary>
/// <param name="Code">The code of the finding.</param>
/// <param name="Summary">What v9 has in its place and how to change the code, followed by the places it is used.</param>
/// <param name="Find">The uses in a file.</param>
internal sealed record RemovedApi(string Code, string Summary, Func<ApiFile, IEnumerable<ApiUse>> Find)
{
    /// <summary>Whether the code must be changed. Otherwise it still works in v9, and a person is only told.</summary>
    public bool Manual { get; init; } = true;

    /// <summary>
    /// The uses in the project file, such as a package reference, as what each names. The project file is read as the
    /// migrations before left it.
    /// </summary>
    public Func<ProjectFile, IEnumerable<string>>? InProject { get; init; }

    /// <summary>
    /// Whether it finds a use by what a name meant in v8, and so reads the code before the upgrade when the project is
    /// loaded. A detector that does not reads the code as the migrations before it left it, by its syntax.
    /// </summary>
    public bool ByMeaning { get; init; }
}

/// <summary>A C# file of the app as a detector reads it.</summary>
/// <param name="Path">Where the app has the file.</param>
/// <param name="Root">The tree the detector reads.</param>
/// <param name="Semantics">What the names of that tree mean, or <c>null</c> when the project is not loaded.</param>
/// <param name="Names">The names in the files left by earlier migrations.</param>
/// <param name="Left">
/// The tree the migrations before left, when <paramref name="Root"/> is the code before the upgrade and the file is
/// still there.
/// </param>
/// <param name="Project">The project file, as the migrations before left it.</param>
/// <param name="GlobalUsings">The namespaces the project imports in every file.</param>
internal sealed record ApiFile(
    AppPath Path,
    CompilationUnitSyntax Root,
    SemanticModel? Semantics,
    CSharpNames Names,
    CompilationUnitSyntax? Left,
    ProjectFile? Project,
    IReadOnlySet<string> GlobalUsings
);
