#nullable disable
using Altinn.App.Core.Features.DataLists;
using Altinn.App.Core.Internal.Language;

namespace Altinn.App.PlatformServices.Tests.DataLists;

public class NullDataListProviderTest
{
    [Fact]
    public async Task Constructor_InitializedWithEmptyValues()
    {
        var provider = new NullDataListProvider();

        Assert.Equal(string.Empty, provider.Id);
        var list = await provider.GetDataList(LanguageConst.Nb, new Dictionary<string, string>());
        Assert.Null(list.ListItems);
    }
}
