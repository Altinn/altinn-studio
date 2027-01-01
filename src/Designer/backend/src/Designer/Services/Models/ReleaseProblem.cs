using System;
using System.Collections.Generic;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Designer.Services.Models;

/// <summary>
/// Why Studio refuses a release, as the frontend reads it: a kind, where in a file it is, and the values its text
/// needs. The frontend has a text for each kind, <c>api_errors.problems.{kind}</c>, and can have one for a kind's
/// <c>reason</c> value, <c>api_errors.problems.{kind}_{reason}</c>.
/// </summary>
/// <param name="Kind">The kind of problem.</param>
/// <param name="Path">Where in <c>deployment/app.yaml</c> it is, or <c>null</c> when it is not in the file.</param>
/// <param name="Range">
/// Where in the text of <c>deployment/app.yaml</c> it is, or <c>null</c> when it is not at one place in the file.
/// </param>
/// <param name="Values">What the text needs, by the names it uses.</param>
public sealed record ReleaseProblem(
    string Kind,
    string? Path,
    TextRange? Range,
    IReadOnlyDictionary<string, object> Values
)
{
    private static readonly IReadOnlyDictionary<string, object> _none = new Dictionary<string, object>();

    /// <summary>A file that accepting the release needs is larger than Studio reads.</summary>
    public static ReleaseProblem FileTooLarge(string file, long maxMebibytes) =>
        new(nameof(FileTooLarge), null, null, ValuesOf(("file", file), ("maxMebibytes", maxMebibytes)));

    /// <summary>
    /// A path that accepting the release needs is not a regular file in the commit, such as a symbolic link, which
    /// the build would follow.
    /// </summary>
    public static ReleaseProblem NotAFile(string file) => new(nameof(NotAFile), null, null, ValuesOf(("file", file)));

    /// <summary>The app has more files that accepting the release needs than Studio reads.</summary>
    public static ReleaseProblem TooManyFiles(int max) => new(nameof(TooManyFiles), null, null, ValuesOf(("max", max)));

    /// <summary>The app's metadata has no status, which a release needs.</summary>
    public static ReleaseProblem MissingAppStatus(string file, IEnumerable<string> allowed) =>
        new(nameof(MissingAppStatus), null, null, ValuesOf(("file", file), ("allowed", allowed)));

    /// <summary>The app's metadata has a status that a release cannot carry.</summary>
    public static ReleaseProblem InvalidAppStatus(string file, string value, IEnumerable<string> allowed) =>
        new(nameof(InvalidAppStatus), null, null, ValuesOf(("file", file), ("value", value), ("allowed", allowed)));

    /// <summary>The commit's archive has more entries than Studio reads.</summary>
    public static ReleaseProblem TooManyFilesInRepository(int max) =>
        new(nameof(TooManyFilesInRepository), null, null, ValuesOf(("max", max)));

    /// <summary>The commit's archive holds more bytes than Studio reads.</summary>
    public static ReleaseProblem RepositoryTooLarge(long maxMebibytes) =>
        new(nameof(RepositoryTooLarge), null, null, ValuesOf(("maxMebibytes", maxMebibytes)));

    /// <summary>
    /// A <c>.gitattributes</c> names an attribute that can make the commit's archive differ from what the build checks
    /// out.
    /// </summary>
    public static ReleaseProblem ExportAttribute(string file, string attribute) =>
        new(nameof(ExportAttribute), null, null, ValuesOf(("file", file), ("attribute", attribute)));

    /// <summary>The problem in <c>deployment/app.yaml</c>.</summary>
    public static ReleaseProblem Of(AppSpecProblem problem) =>
        problem switch
        {
            AppSpecProblem.NotUtf8 => At(problem),
            AppSpecProblem.NotYaml p => At(p, ("reason", p.Reason.ToString())),
            AppSpecProblem.TooDeep p => At(p, ("maxDepth", p.MaxDepth)),
            AppSpecProblem.RecordTooLarge p => At(p, ("maxKibibytes", p.MaxKibibytes)),
            AppSpecProblem.Empty => At(problem),
            AppSpecProblem.SeveralDocuments p => At(p, ("count", p.Count)),
            AppSpecProblem.AnchorOrAlias => At(problem),
            AppSpecProblem.Tag => At(problem),
            AppSpecProblem.KeyNotAString => At(problem),
            AppSpecProblem.NotAMapping => At(problem),
            AppSpecProblem.NotAList => At(problem),
            AppSpecProblem.NotASingleValue => At(problem),
            AppSpecProblem.NotAWholeNumber p => At(p, ("value", p.Value)),
            AppSpecProblem.NotAString p => At(p, ("value", p.Value)),
            AppSpecProblem.NotABoolean p => At(p, ("value", p.Value)),
            AppSpecProblem.NotAStringOrNumber p => At(p, ("value", p.Value)),
            AppSpecProblem.UnknownField p => At(p, ("name", p.Name), ("known", p.Known)),
            AppSpecProblem.DuplicateField p => At(p, ("name", p.Name)),
            AppSpecProblem.MissingField p => At(p, ("name", p.Name)),
            AppSpecProblem.MissingConstant p => At(p, ("name", p.Name), ("value", p.Value)),
            AppSpecProblem.NotTheConstant p => At(p, ("name", p.Name), ("expected", p.Expected), ("value", p.Value)),
            AppSpecProblem.NoneSet p => At(p, ("fields", p.Fields)),
            AppSpecProblem.NotOneOf p => At(p, ("choices", p.Choices)),
            AppSpecProblem.OutOfRange p => At(p, ("value", p.Value), ("min", p.Min), ("max", p.Max)),
            AppSpecProblem.NotARuntimeVersion p => At(p, ("value", p.Value), ("first", p.First)),
            AppSpecProblem.UnknownEnvironment p => At(p, ("name", p.Name)),
            AppSpecProblem.MinAboveMax p => At(p, ("min", p.Min), ("max", p.Max)),
            AppSpecProblem.NotACpuQuantity p => At(p, ("value", p.Value)),
            AppSpecProblem.NotAMemoryQuantity p => At(p, ("value", p.Value)),
            AppSpecProblem.AllIsFalse => At(problem),
            AppSpecProblem.NotASecretName p => At(p, ("value", p.Value)),
            AppSpecProblem.DuplicateSecretName p => At(p, ("name", p.Name)),
            AppSpecProblem.NotAClientId p => At(p, ("value", p.Value)),
            AppSpecProblem.NotARoutePath p => At(p, ("value", p.Value), ("maxLength", AppRoutes.MaxPathLength)),
            AppSpecProblem.RoutePathOfRuntime p => At(p, ("value", p.Value), ("runtimePath", p.RuntimePath)),
            AppSpecProblem.DuplicateValue p => At(p, ("value", p.Value)),
            _ => throw new ArgumentOutOfRangeException(nameof(problem), problem.GetType().Name, null),
        };

    /// <summary>
    /// A route path in <c>deployment/app.yaml</c> under the path of the apps of the release's owner, where each of its
    /// apps answers under its own path.
    /// </summary>
    public static ReleaseProblem RoutePathOfApps(RoutePathOfApps path, string appsPath) =>
        new(nameof(RoutePathOfApps), path.Path, null, ValuesOf(("value", path.Value), ("appsPath", appsPath)));

    /// <summary>Why the runtime version of the release is not clear.</summary>
    public static ReleaseProblem Of(RuntimeVersionRefusal refusal) =>
        refusal switch
        {
            RuntimeVersionRefusal.SetByFormsApp r => Refusal(
                r,
                ("package", r.Library.Name),
                ("version", r.Library.Version),
                ("runtimeVersion", r.Declared.Number)
            ),
            RuntimeVersionRefusal.SpecFileBeforeRuntimeVersions r => Refusal(
                r,
                ("package", r.Library.Name),
                ("version", r.Library.Version),
                ("firstVersion", r.FirstLibraryVersion.Value)
            ),
            RuntimeVersionRefusal.LibraryAndFrontendDisagree r => Refusal(
                r,
                ("package", r.Library.Name),
                ("version", r.Library.Version),
                ("frontendVersion", r.Frontend.Value)
            ),
            RuntimeVersionRefusal.LibraryVersionNotExact r => Refusal(
                r,
                ("package", r.Library.Name),
                ("version", r.Library.Version)
            ),
            RuntimeVersionRefusal.LibraryVersionUnknown r => r.Reference is { } reference
                ? Refusal(r, ("package", reference.Name))
                : Refusal(r),
            RuntimeVersionRefusal.UnknownForLibrary r => Refusal(
                r,
                ("package", r.Library.Name),
                ("version", r.Library.Version)
            ),
            RuntimeVersionRefusal.UnknownInSpecFile r => Refusal(r, ("runtimeVersion", r.Declared.Number)),
            RuntimeVersionRefusal.MissingInSpecFile r => Refusal(r),
            RuntimeVersionRefusal.SpecFileNotValid r => Refusal(r),
            _ => throw new ArgumentOutOfRangeException(nameof(refusal), refusal.GetType().Name, null),
        };

    /// <summary>Why the app, which has no Dockerfile, cannot be built with Studio's default one.</summary>
    public static ReleaseProblem Of(DockerfileRefusal refusal) =>
        refusal switch
        {
            DockerfileRefusal.NotOnRuntimeVersion or DockerfileRefusal.OtherKindOfApp => Refusal(refusal),
            DockerfileRefusal.NoBaseImageLine => Refusal(refusal, ("project", AppPaths.Project)),
            DockerfileRefusal.OtherAssemblyName r => Refusal(
                r,
                ("project", AppPaths.Project),
                ("name", r.Name),
                ("expected", ReleaseDockerfile.FormsAppDefault.AssemblyName)
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(refusal), refusal.GetType().Name, null),
        };

    private static ReleaseProblem At(AppSpecProblem problem, params (string Name, object Value)[] values) =>
        new(problem.GetType().Name, problem.Path, problem.Range, ValuesOf(values));

    private static ReleaseProblem Refusal(RuntimeVersionRefusal refusal, params (string Name, object Value)[] values) =>
        new(refusal.GetType().Name, null, null, ValuesOf(values));

    private static ReleaseProblem Refusal(DockerfileRefusal refusal, params (string Name, object Value)[] values) =>
        new(refusal.GetType().Name, null, null, ValuesOf(values));

    private static IReadOnlyDictionary<string, object> ValuesOf(params (string Name, object Value)[] values)
    {
        if (values.Length == 0)
        {
            return _none;
        }

        var all = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach ((string name, object value) in values)
        {
            all.Add(name, value);
        }

        return all;
    }
}
