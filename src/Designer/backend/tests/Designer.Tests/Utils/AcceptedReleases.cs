using System;
using System.Text;
using Altinn.Studio.Common;
using Altinn.Studio.Common.Domain;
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
            "<Project><PropertyGroup><TargetFramework>net11.0</TargetFramework>"
                + "<AssemblyName>Altinn.Application</AssemblyName></PropertyGroup>"
                + $"<ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"{libraryVersion}\" /></ItemGroup></Project>"
        );
        if (includeUtf8Bom)
        {
            project = [.. Encoding.UTF8.GetPreamble(), .. project];
        }

        var reader = new AppDescriptionReader();
        reader.Read(AppPath.Parse("App/App.csproj"), project);
        if (dockerfile)
        {
            reader.Read(AppPath.Parse("Dockerfile"), Encoding.UTF8.GetBytes("FROM scratch"));
        }

        return
            reader.Build().AcceptRelease(Contract, ServiceOwnerCode.Parse("ttd")) is ReleaseDecision.Accepted accepted
            ? accepted.Release
            : throw new InvalidOperationException($"A release on {libraryVersion} is refused.");
    }
}
