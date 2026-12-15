using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.Common.Serialization;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class V8LayoutSetsTests
{
    [Fact]
    public void ReadsGlobalSettingsAndKeepsRepeatedAssignments()
    {
        var text = TaskBindingApps.FormLayout.ReadText(AppPaths.LayoutSets);
        var mapping = Assert.IsType<V8LayoutSets>(V8LayoutSets.Parse(text, out var error));

        Assert.Equal(NanoReadErrorKind.None, error.Kind);
        Assert.Equal("""{/* keep */"compact":true}""", mapping.UiSettingsJson);
        var form = Assert.Single(mapping.Sets);
        Assert.Equal(new V8LayoutSet("form", "model", null, ["Task_1", "Task_1"]), form);
        Assert.Same(form, mapping.FirstWithId("form"));
        Assert.Same(form, mapping.FirstForTask("Task_1"));
        Assert.Null(mapping.FirstWithId("Form"));
        Assert.Null(mapping.FirstForTask("task_1"));
    }

    [Fact]
    public void TheFirstMatchDoesNotHideOtherDeclarationsOrAssumeIdsArePortablePaths()
    {
        const string text = """
            {"sets":[
                {"id":"first","dataType":"Model","tasks":["Task"]},
                {"id":"first","type":"subform","tasks":null},
                {"id":"a/b","dataType":"model","tasks":["Task","task"]},
                {"id":"receipt","dataType":null,"type":"receipt"}
            ]}
            """;
        var mapping = Assert.IsType<V8LayoutSets>(V8LayoutSets.Parse(text, out _));

        Assert.Null(mapping.UiSettingsJson);
        Assert.Equal(4, mapping.Sets.Count);
        Assert.Same(mapping.Sets[0], mapping.FirstWithId("first"));
        Assert.Equal("Model", mapping.FirstForTask("Task")?.DataType);
        Assert.Equal("a/b", mapping.FirstForTask("task")?.Id);
        Assert.Equal(new V8LayoutSet("first", null, "subform", []), mapping.Sets[1]);
        Assert.Equal(new V8LayoutSet("receipt", null, "receipt", []), mapping.Sets[3]);
    }

    [Theory]
    [InlineData("{", nameof(NanoReadErrorKind.Syntax))]
    [InlineData("""{"sets":[],"sets":[]}""", nameof(NanoReadErrorKind.DuplicateKey))]
    [InlineData("""{"sets":[{"id":"form","i\u0064":"other"}]}""", nameof(NanoReadErrorKind.DuplicateKey))]
    [InlineData("""{"Sets":[]}""", nameof(NanoReadErrorKind.None))]
    [InlineData("""{"sets":[],"uiSettings":42}""", nameof(NanoReadErrorKind.None))]
    [InlineData("""{"sets":[{}]}""", nameof(NanoReadErrorKind.None))]
    [InlineData("""{"sets":[{"id":"form","tasks":"Task"}]}""", nameof(NanoReadErrorKind.None))]
    [InlineData("""{"sets":[{"id":"form","tasks":["Task",null]}]}""", nameof(NanoReadErrorKind.None))]
    [InlineData("""{"sets":[{"id":"form","dataType":true}]}""", nameof(NanoReadErrorKind.None))]
    [InlineData("""{"sets":[{"id":"form","type":1}]}""", nameof(NanoReadErrorKind.None))]
    public void AnInvalidMappingIsDifferentFromAnEmptyOne(string text, string kind)
    {
        Assert.Null(V8LayoutSets.Parse(text, out var error));
        Assert.Equal(kind, error.Kind.ToString());
    }
}
