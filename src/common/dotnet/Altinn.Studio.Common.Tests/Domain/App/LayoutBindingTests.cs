using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.Common.Serialization;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class LayoutBindingTests
{
    [Fact]
    public void ReadsNestedBindingsInOrderEvenWhenAControlIsUnknown()
    {
        const string page = """
            {"data":{"layout":[
              {"type":"Input","dataModelBindings":{"simpleBinding":"rows[0].amount"}},
              {"children":[{"dataModelBindings":{"simpleBinding":{"dataType":"form","field":"rows[{0}].amount"}}}]},
              {"type":"Custom","dataModelBindings":{"simpleBinding":"rows[0].amount"}},
              {"dataModelBindings":{"simpleBinding":{"field":1}}},
              {"dataModelBindings":{"SimpleBinding":"ignored"}}
            ]}}
            """;
        var bindings = Read(page);
        Assert.Equal(3, bindings.Count);
        Assert.Equal("rows[0].amount", bindings[0].Field);
        Assert.Equal("Input", bindings[0].ComponentType);
        Assert.True(bindings[0].BindsToDefaultModel(null));
        Assert.True(bindings[0].BindsToDefaultModel("other"));
        Assert.Equal("rows[{0}].amount", bindings[1].Field);
        Assert.Null(bindings[1].ComponentType);
        Assert.True(bindings[1].BindsToDefaultModel("form"));
        Assert.False(bindings[1].BindsToDefaultModel("Form"));
        Assert.False(bindings[1].BindsToDefaultModel(null));
        Assert.Equal(
            """{"dataType":"form","field":"rows[{0}].amount"}""",
            page.Substring(bindings[1].Start, bindings[1].End - bindings[1].Start)
        );
        Assert.Equal("Custom", bindings[2].ComponentType);
        Assert.Equal(bindings[0].Field, bindings[2].Field);
        Assert.True(bindings[0].Start < bindings[2].Start);
    }

    [Fact]
    public void InlineAndExternalListsDescribeMalformedValuesAndRepetitionsTheSameWay()
    {
        const string list = """[{"value":"a"},false,{"value":1},{},{"value":"a"},{"value":""}]""";
        var binding = WithOptions("\"options\":" + list);
        var inline = Assert.IsType<LayoutOptionSource.Inline>(binding.Options);
        Assert.Equal(new LayoutOptionValues(6, ["a", null, null, "a", ""]), inline.Options);
        using var reader = new NanoJsonReader();
        Assert.True(reader.TryRead(list, out var array, out _));
        Assert.Equal(inline.Options, LayoutOptionValues.Read(array));
        Assert.True(reader.TryRead("{}", out var obj, out _));
        Assert.Null(LayoutOptionValues.Read(obj));
    }

    [Theory]
    [InlineData("""{"region":"1"}""", nameof(LayoutQueryParameters.Supplied))]
    [InlineData("[]", nameof(LayoutQueryParameters.Supplied))]
    [InlineData("{}", nameof(LayoutQueryParameters.Empty))]
    [InlineData("null", nameof(LayoutQueryParameters.Absent))]
    public void SeparatesTheIdFromQueryDeclarations(string query, string expected)
    {
        var binding = WithOptions("\"optionsId\":\"list\",\"queryParameters\":" + query);
        Assert.Equal(new LayoutOptionSource.ById("list"), binding.Options);
        Assert.Equal(expected, binding.QueryParameters.ToString());
    }

    [Theory]
    [InlineData(""" "source":{}, "options":[] """)]
    [InlineData(""" "mapping":{}, "optionsId":"list" """)]
    [InlineData(""" "options":[], "optionsId":"list" """)]
    [InlineData(""" "optionsId":["dataModel","list"] """)]
    [InlineData(""" "optionsId":null, "options":{} """)]
    public void AmbiguousOrDynamicSourcesHaveNoFixedList(string properties)
    {
        Assert.Null(WithOptions(properties).Options);
    }

    private static LayoutBinding WithOptions(string properties) =>
        Assert.Single(Read("{\"dataModelBindings\":{\"simpleBinding\":\"choice\"}," + properties + "}"));

    private static ValueList<LayoutBinding> Read(string page)
    {
        using var reader = new NanoJsonReader();
        Assert.True(reader.TryRead(page, out var root, out _));
        return LayoutBinding.ReadAll(root);
    }
}
