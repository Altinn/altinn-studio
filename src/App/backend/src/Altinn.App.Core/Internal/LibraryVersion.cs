using System.Reflection;

namespace Altinn.App.Core.Internal;

/// <summary>
/// The version of the app libraries, read once from their assembly. It belongs to the libraries the app runs, not to
/// the app, so the things that report it read it here.
/// </summary>
internal static class LibraryVersion
{
    private static readonly Assembly _assembly = typeof(LibraryVersion).Assembly;

    /// <summary>
    /// The version as in the app's package reference, such as <c>9.0.0-rc.1</c>, which telemetry reports. The build
    /// adds the commit after <c>+</c>, which is left out, since it would give every build its own value.
    /// </summary>
    internal static string Package { get; } = ReadPackage();

    /// <summary>
    /// The four-part file version, such as <c>9.0.0.0</c>, which the app frontend reads as
    /// <c>altinnNugetVersion</c> in the application metadata.
    /// </summary>
    internal static string? File { get; } =
        _assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version is { Length: > 0 } fileVersion
            ? fileVersion
            : _assembly.GetName().Version?.ToString();

    private static string ReadPackage()
    {
        string? version = _assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrWhiteSpace(version))
        {
            version = _assembly.GetName().Version?.ToString(3);
        }

        if (string.IsNullOrWhiteSpace(version))
        {
            return "unknown";
        }

        int metadata = version.IndexOf('+', StringComparison.Ordinal);
        return metadata < 0 ? version : version[..metadata];
    }
}
