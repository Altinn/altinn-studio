using System;
using System.Text;
using Altinn.Studio.Common;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.Designer.Services.Implementation;

namespace Designer.Tests.Utils;

/// <summary>Releases Designer accepted, which only accepting a release's files gives.</summary>
internal static class AcceptedReleases
{
    /// <summary>The contract Designer reads.</summary>
    public static AppContract Contract { get; } = AppContractResources.Read(typeof(ReleaseAcceptor).Assembly);

    /// <summary>
    /// The accepted release of a forms app on a version of the library and .NET 11, with a Dockerfile or without.
    /// </summary>
    public static AcceptedRelease Of(string libraryVersion, bool includeUtf8Bom = false, bool dockerfile = true)
    {
        byte[] project = Encoding.UTF8.GetBytes(
            "<Project><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup>"
                + $"<ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"{libraryVersion}\" /></ItemGroup></Project>"
        );
        if (includeUtf8Bom)
        {
            project = [.. Encoding.UTF8.GetPreamble(), .. project];
        }

        var reader = new AppDescriptionReader();
        reader.Read(Files.Path("App/App.csproj"), project);
        if (dockerfile)
        {
            reader.Read(Files.Path("Dockerfile"), "FROM scratch");
        }

        return reader.Build().AcceptRelease(Contract) is ReleaseDecision.Accepted accepted
            ? accepted.Release
            : throw new InvalidOperationException($"A release on {libraryVersion} is refused.");
    }

    private sealed class Files : AppSource
    {
        public static AppFilePath Path(string relativePath) =>
            TryCreatePath(relativePath, out AppFilePath path) ? path : throw new ArgumentException(relativePath);
    }
}
