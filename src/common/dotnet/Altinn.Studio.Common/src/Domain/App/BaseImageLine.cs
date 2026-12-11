using System.Globalization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// The line of forms app base images that Studio's default Dockerfile builds an app on when the app has no Dockerfile
/// of its own: the major of the app libraries and the app's .NET version, such as <c>9-11.0</c>. Each line has its
/// default Dockerfile in a folder of <c>src/App/base-images</c> by that name. A case other than <see cref="Known"/>
/// says what the app's files lack, and the host says what that means to the developer.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
abstract record BaseImageLine
{
    private BaseImageLine() { }

    internal static BaseImageLine Of(AppDescription app)
    {
        if (app.LibraryOfApp?.SemanticVersion is not { } library)
        {
            return new NoLibraryVersion();
        }

        if (app.AppProject is not ProjectDescription.WellFormed { TargetFrameworks.Count: > 0 } project)
        {
            return new NoTargetFramework();
        }

        if (project.TargetFrameworks.Count > 1)
        {
            return new SeveralTargetFrameworks(project.TargetFrameworks);
        }

        string framework = project.TargetFrameworks[0];
        return DotnetTargetFramework.TryParse(framework, out DotnetTargetFramework? dotnet)
            ? new Known(library.Major, dotnet)
            : new NotDotnet(framework);
    }

    /// <summary>The line: the base images of a major of the app libraries, on a version of .NET.</summary>
    /// <param name="LibraryMajor">The major of the app libraries the app references, such as 9.</param>
    /// <param name="Framework">The app's target framework, whose .NET version the images have, such as net11.0.</param>
    public sealed record Known(int LibraryMajor, DotnetTargetFramework Framework) : BaseImageLine
    {
        /// <summary>
        /// The line's name, as its folder and the tag apps name have it: the library major, then the .NET version,
        /// such as <c>9-11.0</c>.
        /// </summary>
        public string Name => string.Format(CultureInfo.InvariantCulture, "{0}-{1}", LibraryMajor, Framework.Version);
    }

    /// <summary>
    /// The app references no forms app library, or a version that can be more than one, such as <c>9.*</c>.
    /// </summary>
    public sealed record NoLibraryVersion : BaseImageLine;

    /// <summary>
    /// The app's project sets no target framework that the reader can read, or the repository does not show which
    /// project the app is built from.
    /// </summary>
    public sealed record NoTargetFramework : BaseImageLine;

    /// <summary>The app's project targets more than one framework, so the app's .NET version is not one.</summary>
    /// <param name="TargetFrameworks">The frameworks, in the order the project lists them.</param>
    public sealed record SeveralTargetFrameworks(ValueList<string> TargetFrameworks) : BaseImageLine;

    /// <summary>
    /// The app's project targets a framework that is not a <see cref="DotnetTargetFramework"/>, such as
    /// <c>net11.0-windows</c>.
    /// </summary>
    /// <param name="TargetFramework">The framework, as the project names it.</param>
    public sealed record NotDotnet(string TargetFramework) : BaseImageLine;
}
