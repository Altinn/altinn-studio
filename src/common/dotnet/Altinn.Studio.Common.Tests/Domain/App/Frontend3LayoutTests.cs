using System;
using System.Linq;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class Frontend3LayoutTests
{
    private static FormsLayoutDocument Page(string components)
    {
        Assert.True(
            FormsLayoutDocument.TryParse(
                TextContent.From("{\"data\":{\"layout\":[" + components + "]}}"),
                out var document,
                out _
            )
        );
        return document;
    }

    [Fact]
    public void ReadsTheFirstIdAndOnlyExactPropertyNames()
    {
        var parser = new Frontend3LayoutParser(
            Page(
                """
                {"id":"x","type":"TextArea","saveWhileTyping":false,"triggers":["a",0,"b"]},
                {"id":"x","type":"Address"},
                {"id":"y","Type":"Group"},
                {"id":"z","type":"Input","SaveWhileTyping":true}
                """
            )
        );
        Assert.Equal(["x", "z"], parser.Components.Select(c => c.Id));
        var field = Assert.IsType<Frontend3TypingComponent>(parser.Components[0]);
        Assert.False(field.SaveWhileTyping);
        Assert.Equal(["a", "b"], field.Triggers);
        Assert.Null(Assert.IsType<Frontend3TypingComponent>(parser.Components[1]).SaveWhileTyping);
        Assert.Equal(["/data/layout/1/id", "/data/layout/2/type"], parser.Problems.Select(p => p.Path));
    }

    [Fact]
    public void AFilterGivesTheReadablePairsAndCountsTheOthers()
    {
        var parser = new Frontend3LayoutParser(
            Page(
                """{"id":"g","type":"Group","maxCount":1.2,"edit":{"filter":[{"key":"a","value":"\"b\""},{"key":"x","value":1},null]}}"""
            )
        );
        var group = Assert.IsType<Frontend3Group>(Assert.Single(parser.Components));
        Assert.True(group.Repeats);
        Assert.Equal(("a", "\"b\""), Assert.Single(group.Conditions));
        Assert.Equal(2, group.InvalidConditions);
    }

    [Fact]
    public void WritersShareAnEditAndPreserveUnrelatedProperties()
    {
        var page = Page("""{"id":"x","type":"Group","panel":{},"other": [ 1 ]}""");
        var entry = Assert.Single(page.Components);
        var edit = page.Edit();
        var before = new Frontend3LayoutWriter(edit);
        var after = new V8LayoutWriter(edit);
        Assert.True(before.RemovePanel(entry));
        Assert.False(before.RemoveMaxCount(entry));
        after.SetGroupingIndicator(entry, "panel");
        Assert.Equal(
            """{"data":{"layout":[{"id":"x","type":"Group","groupingIndicator":"panel","other": [ 1 ]}]}}""",
            edit.ToContent().Value
        );
        var other = Assert.Single(Page("""{"id":"x","type":"Group"}""").Components);
        Assert.Throws<ArgumentException>(() => before.RemoveComponent(other));
        Assert.Throws<ArgumentException>(() => after.SetType(other, "Address"));
    }

    [Fact]
    public void AScaleKeepsExpressionsAndExistingTextBindings()
    {
        var page = Page(
            """
            {"id":"g","type":"Group","maxCount":2,"edit":{"mode":"likert"},"children":["a"],"dataModelBindings":{"group":"q"},"textResourceBindings":{"title":"group"}},
            {"id":"a","type":"Likert","dataModelBindings":{"simpleBinding":"v"},"textResourceBindings":{"title":"question"},"readOnly":["equals",1,2],"options":[{"value":"1"}],"secure":false,"sortOrder":"asc","source":{"group":"q"}}
            """
        );
        var parser = new Frontend3LayoutParser(page);
        var group = Assert.IsType<Frontend3Group>(parser.Components[0]);
        Assert.True(parser.TryParseLikert(group, out var scale, out _));
        var edit = page.Edit();
        var before = new Frontend3LayoutWriter(edit);
        before.RemoveGroup(group.Entry);
        before.RemoveComponent(parser.Components[1].Entry);
        new V8LayoutWriter(edit).SetLikert(group.Entry, scale);
        Assert.True(FormsLayoutDocument.TryParse(edit.ToContent(), out var result, out _));
        Assert.True(
            result.LayoutEquals(
                Page(
                    """{"id":"g","type":"Likert","dataModelBindings":{"questions":"q","answer":"v"},"textResourceBindings":{"title":"group","questions":"question"},"readOnly":["equals",1,2],"options":[{"value":"1"}],"secure":false,"sortOrder":"asc","source":{"group":"q"}}"""
                )
            )
        );
    }
}
