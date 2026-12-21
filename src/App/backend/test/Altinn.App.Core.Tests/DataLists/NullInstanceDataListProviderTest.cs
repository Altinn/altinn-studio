#nullable disable
using Altinn.App.Core.Features.DataLists;
using Altinn.App.Core.Internal.Language;
using Altinn.App.Core.Models;

namespace Altinn.App.PlatformServices.Tests.DataLists;

public class NullInstanceDataListProviderTest
{
    [Fact]
    public async Task Constructor_InitializedWithEmptyValues()
    {
        var provider = new NullInstanceDataListProvider();

        Assert.Equal(string.Empty, provider.Id);
        var options = await provider.GetInstanceDataList(
            new InstanceIdentifier(12345, Guid.NewGuid()),
            LanguageConst.Nb,
            new Dictionary<string, string>()
        );
        Assert.Null(options.ListItems);
    }
}
