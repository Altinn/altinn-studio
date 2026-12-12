using Altinn.App.Analyzers.Authorization;
using Altinn.App.Analyzers.Process;
using Altinn.App.Analyzers.Tests.Fixtures;
using Altinn.App.Analyzers.Utils;

namespace Altinn.App.Analyzers.Tests;

public sealed class AdditionalFilesTests
{
    [Fact]
    public void DiscoveryUsesProjectRelativePathsAndPreservesEachReadersCasingRules()
    {
        var process = new InMemoryAdditionalText(@"C:\repo\Renamed\CONFIG\process\Process.bpmn", "");
        var policy = new InMemoryAdditionalText(@"C:\repo\Renamed\Config\authorization\Policy.xml", "");
        var metadata = new InMemoryAdditionalText(@"C:\repo\Renamed\config\applicationmetadata.json", "");
        var otherCase = new InMemoryAdditionalText(@"C:\repo\Renamed\config\ApplicationMetadata.json", "");

        Assert.Same(process, ProcessFile.FindSingle([process, policy, metadata]));
        Assert.True(ServiceOwnerPolicyUtils.IsPolicyFile(policy));
        Assert.True(FormDataWrapperUtils.IsApplicationMetadataFile(metadata));
        Assert.False(FormDataWrapperUtils.IsApplicationMetadataFile(otherCase));

        var settings = new InMemoryAdditionalText(@"C:\repo\Renamed\ui\Task_A\Settings.json", "");
        var folders = AdditionalFiles.FindUiFolders(
            [
                settings,
                new InMemoryAdditionalText(@"C:\repo\Renamed\ui\Task_B\settings.json", ""),
                new InMemoryAdditionalText(@"C:\repo\Renamed\ui\Task_A\layouts\Settings.json", ""),
                new InMemoryAdditionalText(@"C:\repo\Other\ui\Task_A\Settings.json", ""),
            ],
            ProcessFile.AppRoot(process)
        );

        var folder = Assert.Single(folders);
        Assert.Equal("Task_A", folder.Key);
        Assert.Same(settings, folder.Value);
    }
}
