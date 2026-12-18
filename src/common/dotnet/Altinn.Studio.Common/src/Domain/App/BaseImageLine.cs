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
    private const string Images = "ghcr.io/altinn/altinn-studio/";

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

    /// <summary>The image the line builds an app on, with the .NET SDK, such as <c>forms-app-dotnet-build:9-11.0</c>.</summary>
    public string BuildImage => Images + "forms-app-dotnet-build:" + Name;

    /// <summary>The image the line runs an app on, with ASP.NET Core, such as <c>forms-app-dotnet:9-11.0</c>.</summary>
    public string RuntimeImage => Images + "forms-app-dotnet:" + Name;
}
