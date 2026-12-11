using System.Diagnostics.CodeAnalysis;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>What the build builds a release on a runtime version with.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
abstract record AppPackaging
{
    private AppPackaging() { }

    // A release on a runtime version is built with the app's Dockerfile, or else with Studio's default for its line,
    // when the app's files give one. A forms app on a runtime version has an exact library version.
    internal static bool TryOf(
        AppDescription app,
        [NotNullWhen(true)] out AppPackaging? packaging,
        [NotNullWhen(false)] out DefaultPackagingRefusal? refusal
    )
    {
        packaging = null;
        refusal = null;
        if (app.Dockerfile is { } dockerfile)
        {
            packaging = new OwnDockerfile(dockerfile);
        }
        else if (app.LibraryOfApp?.SemanticVersion is not { } library)
        {
            refusal = new DefaultPackagingRefusal.NotFormsApp();
        }
        // The build's file system tells case apart.
        else if (!string.Equals(app.AppProject?.Path.Value, AppProjectPath, System.StringComparison.Ordinal))
        {
            refusal = new DefaultPackagingRefusal.NotAppProject();
        }
        else if (
            app.AppProject is ProjectDescription.WellFormed project
            && DotnetTargetFramework.TryParse(project.SingleTargetFramework, out DotnetTargetFramework? framework)
        )
        {
            packaging = new DefaultDockerfile(new BaseImageLine(library.Major, framework));
        }
        else
        {
            refusal = new DefaultPackagingRefusal.NoDotnetVersion();
        }

        return packaging is not null;
    }

    /// <summary>The project Studio's default Dockerfile publishes.</summary>
    public const string AppProjectPath = "App/App.csproj";

    /// <summary>The app's own Dockerfile.</summary>
    /// <param name="Dockerfile">The Dockerfile, as <see cref="AppDescription.Dockerfile"/> gives it.</param>
    public sealed record OwnDockerfile(AppFilePath Dockerfile) : AppPackaging;

    /// <summary>
    /// Studio's default Dockerfile of a line, for an app without a Dockerfile. It copies the repository, publishes
    /// <see cref="AppProjectPath"/> on the line's images and starts the app as the template does.
    /// </summary>
    /// <param name="Line">The line of the app libraries the app references and the .NET version it targets.</param>
    public sealed record DefaultDockerfile(BaseImageLine Line) : AppPackaging;
}

/// <summary>Why an app without a Dockerfile cannot be built with Studio's default one.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
abstract record DefaultPackagingRefusal
{
    private DefaultPackagingRefusal() { }

    /// <summary>The release has no runtime version, and only a release on one gets the default.</summary>
    public sealed record NotOnRuntimeVersion : DefaultPackagingRefusal;

    /// <summary>
    /// The app is not a forms app with an exact version of the app libraries, so no line of forms app base images is
    /// its.
    /// </summary>
    public sealed record NotFormsApp : DefaultPackagingRefusal;

    /// <summary>The app is not built from <see cref="AppPackaging.AppProjectPath"/>, which the default publishes.</summary>
    public sealed record NotAppProject : DefaultPackagingRefusal;

    /// <summary>
    /// The app's project does not set <c>TargetFramework</c> to a <see cref="DotnetTargetFramework"/>, so it has no one
    /// .NET version: it sets none the reader can read, sets only <c>TargetFrameworks</c>, which needs <c>-f</c> to
    /// publish, or sets one of .NET Framework, .NET Standard or a platform. Or the project cannot be read.
    /// </summary>
    public sealed record NoDotnetVersion : DefaultPackagingRefusal;
}
