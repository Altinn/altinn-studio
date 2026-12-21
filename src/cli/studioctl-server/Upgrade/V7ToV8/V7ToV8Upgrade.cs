using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V7ToV8;

internal sealed class V7ToV8Upgrade : IUpgrade
{
    internal const string TargetVersion = "8.7.0";
    internal const string TargetFramework = "net8.0";
    private static readonly SemanticVersion _target = SemanticVersion.Parse(TargetVersion);

    public Task<Finding?> Preflight(string appFolder, CancellationToken token) => Task.FromResult<Finding?>(null);

    public Finding? Unsupported(AppDescription source)
    {
        if (
            source.AppProject is not ProjectDescription.WellFormed project
            || !project.Path.Equals(AppPaths.Project, StringComparison.OrdinalIgnoreCase)
        )
            return null;

        var packages = References(project.Declarations).ToArray();
        var names = packages.Select(p => p.Name).Distinct().ToArray();
        var targets = names.Select(FormsAppLibrary.FindBaseName).ToHashSet();
        if (
            targets.Contains(FormsAppLibrary.ApiPackageName)
            && targets.Count == names.Length
            && packages.All(p => Version(p) is { Major: >= 7 } version && version <= _target)
        )
            return null;

        return Finding.Failed(
            "project.unsupportedSource",
            $"The backend upgrade requires an Altinn.App.Api reference in {project.Path}. Altinn.App.Api and Altinn.App.Core versions must be pinned between 7.0.0 and {TargetVersion}.",
            [new Evidence(project.Path)]
        );
    }

    public IReadOnlyList<IMigration> Migrations() =>
        [
            new V7Interfaces(),
            new V7Configure(),
            new V7Gateway(),
            new V7DataProcessor(),
            new V7RowIds(),
            new V8ProjectFramework(),
            new V8PackageFloors(),
            Dockerfile(),
            new ProcessExtensions(),
            new HiddenDataPreview(),
        ];

    internal static DockerfileImages Dockerfile() =>
        new(
            TargetFramework,
            path =>
                path is null
                    ? Finding.Failed("checkout.missingDockerfile", $"The app has no {AppPaths.Dockerfile}.")
                    : null
        );

    public Task<Verification> Verify(AppDescription before, AppSnapshot after, VerificationRun run) =>
        Task.FromResult(new Verification(VerifyProject(before, after.Description)));

    internal static Finding? VerifyProject(AppDescription before, AppDescription after)
    {
        if (before.AppProject is not ProjectDescription.WellFormed original)
            return null;
        if (after.AppProject is not ProjectDescription.WellFormed project || project.Path != original.Path)
            return Finding.Failed(
                "project.unreadable",
                $"The planned {original.Path} is missing or unreadable.",
                [new Evidence(original.Path)]
            );

        var packages = References(project.Declarations).ToArray();
        if (
            packages
                .Select(p => p.Name)
                .Order()
                .SequenceEqual(
                    References(original.Declarations).Select(p => FormsAppLibrary.FindBaseName(p.Name)).Order()
                ) && packages.All(p => Version(p) is { Major: 8 } version && version >= _target)
        )
            return null;
        return Finding.Failed(
            "project.packageTargetMismatch",
            $"The planned {project.Path} must keep the Altinn.App.Api and Altinn.App.Core references pinned at {TargetVersion} or later within v8.",
            [new Evidence(project.Path)]
        );
    }

    // Only version attributes on direct references can be upgraded. Resolving a property or a central
    // package version here would accept a project whose version is set elsewhere.
    internal static IEnumerable<PackageReference> References(ProjectReferenceItems declarations)
    {
        foreach (var item in declarations.Packages)
        {
            var name = FormsAppLibrary.FindName(item.Name);
            if (item.Operation == ProjectReferenceItems.Operation.Include && name is not null)
                yield return new PackageReference(name, item.VersionAttribute ? item.Version : null);
        }
    }

    private static SemanticVersion? Version(PackageReference package) =>
        FormsAppLibrary.TryParse(package, out var library) ? library.SemanticVersion : null;
}
