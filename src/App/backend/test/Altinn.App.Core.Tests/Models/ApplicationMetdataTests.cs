using System.Reflection;
using Altinn.App.Core.Models;

namespace Altinn.App.Core.Tests.Models;

public class ApplicationMetdataTests
{
    [Fact]
    public void ConstructorSetIdAndAppIdentifier()
    {
        ApplicationMetadata metadata = new ApplicationMetadata("ttd/test");
        Assert.Equal("ttd/test", metadata.Id, ignoreCase: true);
        AppIdentifier expected = new AppIdentifier("ttd/test");
        Assert.Equivalent(expected, metadata.AppIdentifier, strict: true);
    }

    [Fact]
    public void UpdatingIdUpdatesAppIdentifier()
    {
        ApplicationMetadata metadata = new ApplicationMetadata("ttd/test");
        Assert.Equal("ttd/test", metadata.Id, ignoreCase: true);
        AppIdentifier expected = new AppIdentifier("ttd/test");
        Assert.Equivalent(expected, metadata.AppIdentifier, strict: true);
        metadata.Id = "ttd/updated";
        Assert.Equal("ttd/updated", metadata.Id, ignoreCase: true);
        AppIdentifier expectedUpdate = new AppIdentifier("ttd/updated");
        Assert.Equivalent(expectedUpdate, metadata.AppIdentifier, strict: true);
    }

    [Fact]
    public void UpdatingIdFailsIfInvalidApplicationIdFormat()
    {
        ApplicationMetadata metadata = new ApplicationMetadata("ttd/test");
        Assert.Equal("ttd/test", metadata.Id, ignoreCase: true);
        AppIdentifier expected = new AppIdentifier("ttd/test");
        Assert.Equivalent(expected, metadata.AppIdentifier, strict: true);
        Assert.Throws<ArgumentOutOfRangeException>(() => metadata.Id = "invalid");
        Assert.Equivalent(expected, metadata.AppIdentifier, strict: true);
    }

    [Fact]
    public void AltinnNugetVersionUsesAssemblyFileVersion()
    {
        string? fileVersion = typeof(ApplicationMetadata)
            .Assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()
            ?.Version;

        Assert.Equal(fileVersion, Altinn.App.Core.Internal.LibraryVersion.File);
        Assert.True(Version.TryParse(Altinn.App.Core.Internal.LibraryVersion.File, out _));
        Assert.Equal(fileVersion, new ApplicationMetadata("ttd/test").AltinnNugetVersion);
    }
}
