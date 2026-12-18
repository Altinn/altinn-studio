using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Common;
using Altinn.Studio.Common.Domain.App;
using LibGit2Sharp;

namespace Altinn.Studio.StudioctlServer.Studioctl;

/// <summary>
/// Decides the setup a local run of an app gets, and what would refuse a release of it, with the model Designer uses on
/// the files of the working copy. A local run gets the setup a deploy of the same app would get, from
/// <see cref="AppDescription.DecideRuntimeVersion"/>, and is refused only when the model gives it none. What else would
/// refuse a release, from <see cref="AppDescription.AcceptRelease"/>, is a warning, so a developer meets it before
/// releasing. A runtime version the developer names with <c>--runtime-version</c> goes to the model, which decides with
/// it, and a release is still decided from the files alone. The model also reads the files the app's project imports
/// and references elsewhere in the Git repository that holds the app, such as the Altinn.App libraries' source, whose
/// runtime version an app that builds it gets.
/// </summary>
internal sealed class LocalRunAcceptance
{
    private readonly AppContract _contract = AppContractResources.Read(typeof(LocalRunAcceptance).Assembly);

    /// <summary>Decides for the app in <paramref name="appRoot"/>, the folder with <c>App/</c> in it.</summary>
    /// <param name="appRoot">The folder with <c>App/</c> in it.</param>
    /// <param name="declared">
    /// The runtime version of the app's library that the developer names, or <c>null</c> when they name none.
    /// </param>
    public LocalRunDecision Decide(string appRoot, int? declared = null)
    {
        RuntimeVersion? version = null;
        if (declared is { } number)
        {
            if (!RuntimeVersion.TryCreate(number, out RuntimeVersion created))
            {
                return new LocalRunDecision.Refused(new ReleaseRefusal(UnknownDeclared(number), []));
            }

            version = created;
        }

        AppDescription app = WorkingCopy.Read(appRoot);
        ReleaseRefusal? release = Describe(app.AcceptRelease(_contract));
        return app.DecideRuntimeVersion(_contract, version) switch
        {
            RuntimeVersionDecision.OnRuntimeVersion on => new LocalRunDecision.OnRuntimeVersion(
                on.Version.Number,
                release
            ),
            RuntimeVersionDecision.WithoutRuntimeVersion => new LocalRunDecision.WithoutRuntimeVersion(release),
            RuntimeVersionDecision.Refused refused => new LocalRunDecision.Refused(
                new ReleaseRefusal(Describe(refused.Refusal), release?.Details ?? [])
            ),
            _ => throw new InvalidOperationException("The runtime version is decided or refused."),
        };
    }

    private static ReleaseRefusal? Describe(ReleaseDecision decision) =>
        decision switch
        {
            ReleaseDecision.Accepted => null,
            ReleaseDecision.RefusedExportAttributes refused => new ReleaseRefusal(
                "A .gitattributes in the app sets an export attribute, which changes the archive Studio releases the "
                    + "app from. Remove it.",
                [.. refused.Uses.Select(use => $"{use.File.Value} sets {use.Name}.")]
            ),
            ReleaseDecision.RefusedSpec refused => new ReleaseRefusal(
                $"{AppSpec.FilePath} is not valid.",
                [.. refused.Problems.Select(Describe)]
            ),
            ReleaseDecision.RefusedLibrarySource refused => new ReleaseRefusal(
                "The app builds the Altinn.App libraries from their source, and Studio builds an app only with the "
                    + $"Altinn.App packages. Reference {FormsAppLibrary.ApiPackageName} as a package to release it.",
                [.. refused.Projects.Select(project => $"The app references {project}.")]
            ),
            ReleaseDecision.RefusedRuntimeVersion refused => new ReleaseRefusal(Describe(refused.Refusal), []),
            ReleaseDecision.RefusedDockerfile refused => new ReleaseRefusal(Describe(refused.Refusal), []),
            _ => throw new InvalidOperationException("A release is accepted or refused."),
        };

    // Why Studio's default Dockerfile doesn't fit an app without one, as Designer says it.
    private static string Describe(DockerfileRefusal refusal) =>
        refusal switch
        {
            DockerfileRefusal.NotOnRuntimeVersion =>
                "The app has no Dockerfile, and only an app on a runtime version can be built without one. Add a "
                    + "Dockerfile, or upgrade the app with studioctl app upgrade v9.",
            DockerfileRefusal.OtherKindOfApp =>
                "The app has no Dockerfile, and Studio builds only apps on v9 or later of Altinn.App without one. Add a "
                    + "Dockerfile.",
            DockerfileRefusal.NoBaseImageLine =>
                $"The app has no Dockerfile, so Studio builds it from {AppPaths.Project}, which has to set "
                    + "TargetFramework to one version, such as net11.0. Or add a Dockerfile.",
            DockerfileRefusal.OtherAssemblyName r =>
                $"The app has no Dockerfile, so Studio starts it from {ReleaseDockerfile.FormsAppDefault.AssemblyName}.dll, "
                    + $"but {AppPaths.Project} builds {r.Name}.dll. Set AssemblyName to "
                    + $"{ReleaseDockerfile.FormsAppDefault.AssemblyName}, or add a Dockerfile.",
            _ => throw new ArgumentOutOfRangeException(nameof(refusal), refusal.GetType().Name, null),
        };

    private static string Describe(RuntimeVersionRefusal refusal) =>
        refusal switch
        {
            RuntimeVersionRefusal.SetByFormsApp r =>
                $"{AppSpec.FilePath} sets spec.runtimeVersion {r.Declared.Number}, but a forms app runs on the runtime "
                    + $"version its library implies, here {r.Library.Name} {r.Library.Version}. Remove "
                    + "spec.runtimeVersion.",
            RuntimeVersionRefusal.SpecFileBeforeRuntimeVersions r =>
                $"The app has {AppSpec.FilePath}, but {r.Library.Name} {r.Library.Version} is from before "
                    + $"{r.FirstLibraryVersion.Value}, the first version on a runtime version. Upgrade the library, or "
                    + "remove the file.",
            RuntimeVersionRefusal.LibraryAndFrontendDisagree r =>
                $"{r.Library.Name} {r.Library.Version} runs on a runtime version, but the index page loads app "
                    + $"frontend {r.Frontend.Value}, which goes with v8. Load the app frontend that goes with the "
                    + "library.",
            RuntimeVersionRefusal.LibraryVersionNotExact r =>
                $"The app references {r.Library.Name} {r.Library.Version}, which is not one exact version. Reference "
                    + "an exact version.",
            RuntimeVersionRefusal.LibraryVersionUnknown r => r.Reference is { } reference
                ? $"The app has {AppSpec.FilePath}, but the version of {reference.Name} it references can't be read."
                : $"The app has {AppSpec.FilePath}, but its project references no Altinn.App library.",
            RuntimeVersionRefusal.UnknownForLibrary r =>
                $"{r.Library.Name} {r.Library.Version} runs on a runtime version this studioctl doesn't know. Update "
                    + "studioctl.",
            RuntimeVersionRefusal.UnknownInSpecFile r =>
                $"{AppSpec.FilePath} sets spec.runtimeVersion {r.Declared.Number}, which this studioctl doesn't know. "
                    + "Update studioctl, or set a runtime version that exists.",
            RuntimeVersionRefusal.MissingInSpecFile =>
                $"{AppSpec.FilePath} sets no spec.runtimeVersion, which an app that is not a forms app has to.",
            RuntimeVersionRefusal.SpecFileNotValid =>
                $"{AppSpec.FilePath} is not valid, so the runtime version the app sets there is not known.",
            RuntimeVersionRefusal.OfDeclaredVersion.Unknown r => UnknownDeclared(r.Declared.Number),
            RuntimeVersionRefusal.OfDeclaredVersion.NotOfLibrary r => r.Implied is { } implied
                ? $"--runtime-version {r.Declared.Number} doesn't match {r.Library.Name} {r.Library.Version}, which "
                    + $"runs on runtime version {implied.Number}. Leave out --runtime-version."
                : $"--runtime-version {r.Declared.Number} doesn't match {r.Library.Name} {r.Library.Version}, which "
                    + $"doesn't run on runtime version {r.Declared.Number}. Reference a version that does, or leave out "
                    + "--runtime-version.",
            RuntimeVersionRefusal.OfDeclaredVersion.NotOfLibraryProject r =>
                $"--runtime-version {r.Declared.Number} doesn't match the Altinn.App libraries' source the app builds, "
                    + $"which declares runtime version {r.InProject.Number}. Leave out --runtime-version.",
            RuntimeVersionRefusal.OfLibraryProject.Unknown r =>
                $"The Altinn.App libraries' source the app builds declares runtime version {r.InProject.Number}, which "
                    + "this studioctl doesn't know. Update studioctl.",
            RuntimeVersionRefusal.OfLibraryProject.SetInSpecFile r =>
                $"{AppSpec.FilePath} sets spec.runtimeVersion {r.InSpecFile.Number}, but a forms app runs on the runtime "
                    + $"version its library implies, here {r.InProject.Number}, which the Altinn.App libraries' source "
                    + "declares. Remove spec.runtimeVersion.",
            RuntimeVersionRefusal.OfLibraryProject.FrontendOfV8 r =>
                $"The Altinn.App libraries' source the app builds declares runtime version {r.InProject.Number}, but "
                    + $"the index page loads app frontend {r.Frontend.Value}, which goes with v8. Load the app frontend "
                    + "that goes with the library.",
            RuntimeVersionRefusal.OfDeclaredVersion.SetInSpecFile r =>
                $"{AppSpec.FilePath} sets spec.runtimeVersion {r.InSpecFile.Number}, which only an app that isn't a "
                    + $"forms app sets, and --runtime-version {r.Declared.Number} names the runtime version of a forms "
                    + "app's library. Remove one of them.",
            RuntimeVersionRefusal.OfDeclaredVersion.FrontendOfV8 r =>
                $"--runtime-version {r.Declared.Number} names a runtime version, but the index page loads app frontend "
                    + $"{r.Frontend.Value}, which goes with v8. Load the app frontend that goes with the library.",
            _ => throw new ArgumentOutOfRangeException(nameof(refusal), refusal.GetType().Name, null),
        };

    // Where in the file the problem is, and what it is.
    private static string Describe(AppSpecProblem problem) =>
        string.IsNullOrEmpty(problem.Path) ? problem.Message : $"{problem.Path}: {problem.Message}";

    private static string UnknownDeclared(int declared) =>
        $"--runtime-version {declared} names a runtime version this studioctl doesn't know. Update studioctl, or name "
        + "one that exists.";

    /// <summary>
    /// The files of an app's working copy, as a commit of it would have them: every file that git does not ignore,
    /// apart from the repository's own <c>.git</c>.
    /// </summary>
    private static class WorkingCopy
    {
        // Git names paths with / on every system.
        private const char GitSeparator = '/';

        public static AppDescription Read(string appRoot)
        {
            using Repository? repository = Open(appRoot);
            string root = Path.GetFullPath(appRoot);
            // The app's project can import and reference files elsewhere in the checkout, such as the libraries' source.
            EnclosingCheckout? checkout = repository is null
                ? null
                : EnclosingCheckout.Find(root, repository.Info.WorkingDirectory);
            var reader = new AppDescriptionReader(checkout?.FoldersAbove ?? 0);
            // An app in a folder git ignores, such as one generated by a test, has every file read.
            Func<string, bool> ignored =
                repository is null || IsIgnored(repository, root, isDirectory: true)
                    ? _ => false
                    : path => IsIgnored(repository, path, Directory.Exists(path));
            Walk(root, root, reader, ignored);
            if (checkout is not null)
            {
                reader.ReadOutside(checkout.Read);
            }

            return reader.Build();
        }

        private static void Walk(string root, string directory, AppDescriptionReader reader, Func<string, bool> ignored)
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory).Order(StringComparer.Ordinal))
            {
                string name = Path.GetFileName(entry);
                if (name == ".git" || ignored(entry) || new FileInfo(entry).LinkTarget is not null)
                {
                    continue;
                }

                if (Directory.Exists(entry))
                {
                    Walk(root, entry, reader, ignored);
                    continue;
                }

                string relative = Path.GetRelativePath(root, entry).Replace(Path.DirectorySeparatorChar, GitSeparator);
                if (AppPath.TryParse(relative, out AppPath? path) && reader.Needs(path))
                {
                    reader.Read(path, File.ReadAllBytes(entry));
                }
            }
        }

        private static Repository? Open(string path)
        {
            string? repository = Repository.Discover(path);
            return string.IsNullOrEmpty(repository) ? null : new Repository(repository);
        }

        private static bool IsIgnored(Repository repository, string path, bool isDirectory)
        {
            string relative = Path.GetRelativePath(repository.Info.WorkingDirectory, path)
                .Replace(Path.DirectorySeparatorChar, GitSeparator);
            if (relative == ".")
            {
                return false;
            }

            return repository.Ignore.IsPathIgnored(isDirectory ? relative + GitSeparator : relative);
        }
    }
}

/// <summary>What would refuse a release of an app, in studioctl's words.</summary>
/// <param name="Reason">Why, and what to do about it.</param>
/// <param name="Details">Each thing that is wrong, such as each problem in a file.</param>
internal sealed record ReleaseRefusal(string Reason, IReadOnlyList<string> Details);

/// <summary>The setup a local run of an app gets, or why it gets none.</summary>
internal abstract record LocalRunDecision
{
    private LocalRunDecision() { }

    /// <summary>The app runs on a runtime version, and gets its setup.</summary>
    /// <param name="RuntimeVersion">The runtime version.</param>
    /// <param name="Release">What would refuse a release of the app, or <c>null</c> when nothing would.</param>
    public sealed record OnRuntimeVersion(int RuntimeVersion, ReleaseRefusal? Release) : LocalRunDecision;

    /// <summary>The app has no runtime version, and gets the setup v8 apps have.</summary>
    /// <param name="Release">What would refuse a release of the app, or <c>null</c> when nothing would.</param>
    public sealed record WithoutRuntimeVersion(ReleaseRefusal? Release) : LocalRunDecision;

    /// <summary>The runtime version is not clear, so the app gets no setup and does not run.</summary>
    /// <param name="Release">Why, which also refuses a release.</param>
    public sealed record Refused(ReleaseRefusal Release) : LocalRunDecision;
}
