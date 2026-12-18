namespace Altinn.App.Core.Internal.Runtime;

/// <summary>
/// The runtime version these libraries implement, whose setup the app needs to start. The app contract in Studio maps
/// each version of the libraries to the runtime version it implements; this is the libraries' own side of it, which they
/// name to studioctl for a local run whose files don't show the libraries' version, such as one that builds them from
/// source.
/// </summary>
internal static class LibraryRuntimeVersion
{
    /// <summary>
    /// The runtime version, as studioctl's <c>--runtime-version</c> takes it.
    /// </summary>
    internal const int Number = 9;
}
