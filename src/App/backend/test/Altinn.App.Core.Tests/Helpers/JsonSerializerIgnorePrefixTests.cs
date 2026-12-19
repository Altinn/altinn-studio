using System.Text.Json;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Tests.Implementation.TestData.AppDataModel;

namespace Altinn.App.Core.Tests.Helpers;

public class JsonSerializerIgnorePrefixTests
{
    private static (string Prefix, ModelWithShadowFields Data) GetData()
    {
        var data = new ModelWithShadowFields()
        {
            AltinnSF_hello = "hello",
            AltinnSF_test = "test",
            Property1 = 1,
            Property2 = 2,
            AltinnSF_gruppeish = new AltinnSF_gruppeish() { F1 = "f1", F2 = "f2" },
            Gruppe = new List<Gruppe>()
            {
                new() { AltinnSF_gfhjelpefelt = "gfhjelpefelt", Gf1 = "gf1" },
                new() { AltinnSF_gfhjelpefelt = "gfhjelpefelt2", Gf1 = "gf1-v2" },
            },
        };
        return ("AltinnSF_", data);
    }

    [Fact]
    public void OptionsWithIgnorePrefix()
    {
        var options1 = JsonSerializerIgnorePrefix.GetOptions("A_");
        var options2 = JsonSerializerIgnorePrefix.GetOptions("A_");
        Assert.Same(options2, options1);
        var options3 = JsonSerializerIgnorePrefix.GetOptions("B_");
        Assert.NotSame(options2, options3);

        Assert.Throws<ArgumentNullException>(() => JsonSerializerIgnorePrefix.GetOptions(null!));
    }

    [Fact]
    public void ShouldRemoveShadowFields_WithPrefix()
    {
        var (prefix, data) = GetData();

        // Check that regular serialization (without modifier) includes shadow fields in result
        string serializedDataWithoutModifier = JsonSerializer.Serialize(data);
        Assert.Contains(prefix, serializedDataWithoutModifier);

        // Check that serialization with modifier removes shadow fields from result
        string serializedData = JsonSerializerIgnorePrefix.Serialize(data, prefix);
        Assert.DoesNotContain(prefix, serializedData);
    }
}
