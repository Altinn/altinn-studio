using Altinn.App.Core.Features;
using Altinn.App.Core.Features.DataLists;
using Altinn.App.Core.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Altinn.App.PlatformServices.Tests.DataLists;

public class DataListsFactoryTest
{
    [Fact]
    public void GetDataListProvider_CustomDataListProvider_ShouldReturnCustomType()
    {
        var services = new ServiceCollection();
        services.AddAppImplementationFactory();
        services.AddSingleton<DataListsFactory>();
        services.AddSingleton<IDataListProvider, CountryDataListProvider>();
        using var serviceProvider = services.BuildStrictServiceProvider();

        var factory = serviceProvider.GetRequiredService<DataListsFactory>();

        IDataListProvider dataListProvider = factory.GetDataListProvider("country");

        Assert.IsType<CountryDataListProvider>(dataListProvider);
        Assert.Equal("country", dataListProvider.Id);
    }

    [Fact]
    public void GetDataListProvider_NoDataListProvider_ShouldReturnNullDataListProvider()
    {
        var services = new ServiceCollection();
        services.AddAppImplementationFactory();
        services.AddSingleton<DataListsFactory>();
        using var serviceProvider = services.BuildStrictServiceProvider();

        var factory = serviceProvider.GetRequiredService<DataListsFactory>();

        IDataListProvider dataListProvider = factory.GetDataListProvider("country");

        Assert.IsType<NullDataListProvider>(dataListProvider);
        Assert.Equal(string.Empty, dataListProvider.Id);
    }

    internal class CountryDataListProvider : IDataListProvider
    {
        public string Id { get; set; } = "country";

        public Task<DataList> GetDataList(string? language, Dictionary<string, string> keyValuePairs)
        {
            var dataList = new DataList
            {
                ListItems = new List<object>
                {
                    new
                    {
                        Name = "Norway",
                        Code = "NO",
                        Phone = 47,
                    },
                    new
                    {
                        Name = "Sweden",
                        Code = "SE",
                        Phone = 46,
                    },
                },
            };

            return Task.FromResult(dataList);
        }
    }
}
