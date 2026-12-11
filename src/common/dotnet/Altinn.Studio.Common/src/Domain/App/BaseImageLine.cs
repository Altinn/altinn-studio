using System;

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
        return DotnetVersion(framework) is { } dotnet
            ? new Known(library.Major.ToString(System.Globalization.CultureInfo.InvariantCulture) + "-" + dotnet)
            : new NotDotnet(framework);
    }

    // The version in a target framework of .NET 5 or later, such as 11.0 in net11.0. One for a platform, such as
    // net11.0-windows, or of .NET Framework or .NET Standard has none.
    private static string? DotnetVersion(string framework)
    {
        const string prefix = "net";
        if (!framework.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string version = framework.Substring(prefix.Length);
        int dot = version.AsSpan().IndexOf('.');
        return dot >= 0 && IsNumber(version.Substring(0, dot)) && IsNumber(version.Substring(dot + 1)) ? version : null;
    }

    private static bool IsNumber(string value)
    {
        foreach (char c in value)
        {
            if (c is < '0' or > '9')
            {
                return false;
            }
        }

        return value.Length > 0;
    }

    /// <summary>The line.</summary>
    /// <param name="Name">The line, as its folder is named, such as <c>9-11.0</c>.</param>
    public sealed record Known(string Name) : BaseImageLine;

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
    /// The app's project targets a framework that is not .NET 5 or later without a platform, such as
    /// <c>net11.0-windows</c>.
    /// </summary>
    /// <param name="TargetFramework">The framework, as the project names it.</param>
    public sealed record NotDotnet(string TargetFramework) : BaseImageLine;
}
