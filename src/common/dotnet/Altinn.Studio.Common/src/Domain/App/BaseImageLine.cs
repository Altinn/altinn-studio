using System.Globalization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// A line of forms app base images: the images of a major of the app libraries, on a version of .NET. Each line has a
/// folder in <c>src/App/base-images</c> with Studio's default Dockerfile on its images.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record BaseImageLine
{
    internal BaseImageLine(int libraryMajor, DotnetTargetFramework framework)
    {
        LibraryMajor = libraryMajor;
        Framework = framework;
    }

    /// <summary>The major of the app libraries, such as 9.</summary>
    public int LibraryMajor { get; }

    /// <summary>The target framework whose .NET version the images have, such as <c>net11.0</c>.</summary>
    public DotnetTargetFramework Framework { get; }

    /// <summary>
    /// The line's name, as its folder and the tag apps name have it: the library major, then the .NET version, such as
    /// <c>9-11.0</c>.
    /// </summary>
    public string Name => string.Format(CultureInfo.InvariantCulture, "{0}-{1}", LibraryMajor, Framework.Version);
}
