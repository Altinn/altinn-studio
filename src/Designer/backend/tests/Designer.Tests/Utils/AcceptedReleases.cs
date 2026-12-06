using System;
using Altinn.Studio.Common;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.Designer.Services.Implementation;

namespace Designer.Tests.Utils;

/// <summary>Releases the control plane accepted, which only accepting a release's files gives.</summary>
internal static class AcceptedReleases
{
    /// <summary>The contract Designer reads.</summary>
    public static AppContract Contract { get; } = AppContractResources.Read(typeof(ReleaseAcceptor).Assembly);

    /// <summary>The accepted release of a forms app on a version of the library.</summary>
    public static AcceptedRelease Of(string libraryVersion)
    {
        var files = new ReleaseFiles();
        files.Read(
            Files.Path("App/App.csproj"),
            $"<Project><ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"{libraryVersion}\" /></ItemGroup></Project>"
        );
        return ReleaseDecision.Accept(files, Contract) is ReleaseDecision.Accepted accepted
            ? accepted.Release
            : throw new InvalidOperationException($"A release on {libraryVersion} is refused.");
    }

    private sealed class Files : AppSource
    {
        public static AppFilePath Path(string relativePath) =>
            TryCreatePath(relativePath, out AppFilePath path) ? path : throw new ArgumentException(relativePath);
    }
}
