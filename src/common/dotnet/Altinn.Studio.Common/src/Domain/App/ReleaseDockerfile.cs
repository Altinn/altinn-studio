namespace Altinn.Studio.Common.Domain.App;

/// <summary>The Dockerfile the build builds a release on a runtime version with.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
abstract record ReleaseDockerfile
{
    private ReleaseDockerfile() { }

    /// <summary>The app's own Dockerfile, which any kind of app may have.</summary>
    /// <param name="Path">The Dockerfile, as <see cref="AppDescription.Dockerfile"/> gives it.</param>
    public sealed record Own(AppPath Path) : ReleaseDockerfile;

    /// <summary>
    /// Studio's default Dockerfile for a forms app without one, of the line its files give. It copies the repository,
    /// publishes <see cref="AppPaths.Project"/> on the line's images and starts the app as the
    /// template does.
    /// </summary>
    /// <param name="Line">The line, as <see cref="AppDescription.FormsApp.LibraryV9OrLater.BaseImageLine"/> gives it.</param>
    public sealed record FormsAppDefault(BaseImageLine Line) : ReleaseDockerfile
    {
        /// <summary>The assembly the default starts, which the template's project builds.</summary>
        public const string AssemblyName = "Altinn.Application";
    }
}

/// <summary>Why a release of an app without a Dockerfile cannot be built with Studio's default.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
abstract record DockerfileRefusal
{
    private DockerfileRefusal() { }

    /// <summary>The release has no runtime version, and only a release on one gets the default.</summary>
    public sealed record NotOnRuntimeVersion : DockerfileRefusal;

    /// <summary>
    /// The app is not a forms app on v9 or later of the app libraries, the only kind Studio has a default for.
    /// </summary>
    public sealed record OtherKindOfApp : DockerfileRefusal;

    /// <summary>
    /// The app is a forms app on v9 or later whose files give no
    /// <see cref="AppDescription.FormsApp.LibraryV9OrLater.BaseImageLine"/>.
    /// </summary>
    public sealed record NoBaseImageLine : DockerfileRefusal;

    /// <summary>
    /// The app is a forms app on v9 or later whose project builds another assembly than the one Studio's default
    /// starts, <see cref="ReleaseDockerfile.FormsAppDefault.AssemblyName"/>.
    /// </summary>
    /// <param name="Name">The assembly the project builds.</param>
    public sealed record OtherAssemblyName(string Name) : DockerfileRefusal;
}
