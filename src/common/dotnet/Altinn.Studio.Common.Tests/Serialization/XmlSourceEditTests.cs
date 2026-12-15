using System;
using Altinn.Studio.Common.Serialization;
using Xunit;

namespace Altinn.Studio.Common.Tests.Serialization;

using Assert = Xunit.Assert;

public sealed class XmlSourceEditTests
{
    private const string P = "urn:p";
    private const string Q = "urn:q";

    private static string Change(string text, Action<XmlSourceEdit, XmlSourceElement> change)
    {
        Assert.True(XmlSource.TryRead(text, out XmlSource? source, out XmlReadError error), error.Message);
        var edit = new XmlSourceEdit(source);
        change(edit, source.Root);
        string updated = edit.Apply();
        Assert.True(XmlSource.TryRead(updated, out _, out error), updated + ": " + error.Message);
        return updated;
    }

    [Theory]
    [InlineData("<a><b id=\"1\">x</b></a>", "<a><c id=\"1\">x</c></a>")]
    [InlineData("<a><b/></a>", "<a><c/></a>")]
    [InlineData(
        "<p:a xmlns:p=\"urn:p\"><p:b\n id=\"1\"><p:b/></p:b ></p:a>",
        "<p:a xmlns:p=\"urn:p\"><p:c\n id=\"1\"><p:b/></p:c ></p:a>"
    )]
    public void AnElementIsRenamedInBothItsTags(string text, string expected) =>
        Assert.Equal(expected, Change(text, (edit, root) => edit.Rename(root.Children[0], "c")));

    [Theory]
    [InlineData("<a id=\"1\" x = 'old' />", "<a id=\"1\" x = 'a &lt; b &amp; \"c\" &apos;d&apos;' />")]
    [InlineData("<a x=\"old\">t</a>", "<a x=\"a &lt; b &amp; &quot;c&quot; 'd'\">t</a>")]
    public void AnAttributeGetsAnotherValueInTheQuotesItHas(string text, string expected) =>
        Assert.Equal(
            expected,
            Change(text, (edit, root) => edit.SetValue(root.Attribute("", "x")!, "a < b & \"c\" 'd'"))
        );

    [Theory]
    [InlineData("<a/>", "<a x=\"1 &amp; 2\"/>")]
    [InlineData("<a />", "<a x=\"1 &amp; 2\" />")]
    [InlineData("<a id='1'\n   b=\"2\">t</a>", "<a id='1'\n   b=\"2\" x=\"1 &amp; 2\">t</a>")]
    public void AnAttributeIsAddedAfterTheOnesThere(string text, string expected) =>
        Assert.Equal(expected, Change(text, (edit, root) => edit.AddAttribute(root, "x", "1 & 2")));

    [Theory]
    [InlineData("<a x=\"1\"/>", "<a/>")]
    [InlineData("<a id=\"1\"  x='1' y=\"2\">t</a>", "<a id=\"1\" y=\"2\">t</a>")]
    [InlineData("<a id=\"1\"\n   x=\"1\">t</a>", "<a id=\"1\">t</a>")]
    public void AnAttributeIsRemovedWithTheSpaceBeforeIt(string text, string expected) =>
        Assert.Equal(expected, Change(text, (edit, root) => edit.Remove(root.Attribute("", "x")!)));

    [Theory]
    [InlineData("<a><b>net8.0</b></a>", "<a><b>net11.0 &lt;&amp;&gt;</b></a>")]
    [InlineData("<a><b><!-- c -->old<c/></b></a>", "<a><b>net11.0 &lt;&amp;&gt;</b></a>")]
    [InlineData("<a><b /></a>", "<a><b>net11.0 &lt;&amp;&gt;</b></a>")]
    [InlineData(
        "<a><p:b xmlns:p=\"urn:p\" x=\"1\"/></a>",
        "<a><p:b xmlns:p=\"urn:p\" x=\"1\">net11.0 &lt;&amp;&gt;</p:b></a>"
    )]
    public void ATextBecomesAllThatAnElementHolds(string text, string expected) =>
        Assert.Equal(expected, Change(text, (edit, root) => edit.SetText(root.Children[0], "net11.0 <&>")));

    [Theory]
    [InlineData("<a>\n  <b/>\n  <c/>\n</a>", "<a>\n  <c/>\n</a>")]
    [InlineData("<a>\r\n\t<b>\r\n\t\t<d/>\r\n\t</b>\r\n\t<c/>\r\n</a>", "<a>\r\n\t<c/>\r\n</a>")]
    [InlineData("<a><b/><c/></a>", "<a><c/></a>")]
    [InlineData("<a>\n  <b/> <!-- kept -->\n  <c/>\n</a>", "<a>\n   <!-- kept -->\n  <c/>\n</a>")]
    public void AnElementIsRemovedWithItsLineWhenItHasTheLineToItself(string text, string expected) =>
        Assert.Equal(expected, Change(text, (edit, root) => edit.Remove(root.Children[0])));

    private static XmlNewElement Nested() =>
        new XmlNewElement(P, "outer", "p")
            .With("id", "a\"b")
            .With(new XmlNewElement(Q, "inner", "q", "1 < 2"))
            .With(new XmlNewElement(Q, "empty", "q"));

    [Fact]
    public void AnElementIsAddedLastOnLinesOfItsOwnIndentedLikeItsNeighbors()
    {
        string updated = Change(
            "<root xmlns:p=\"urn:p\">\r\n    <p:first/>\r\n    <!-- last -->\r\n</root>\r\n",
            (edit, root) => edit.Append(root, Nested())
        );

        Assert.Equal(
            "<root xmlns:p=\"urn:p\">\r\n    <p:first/>\r\n    <!-- last -->\r\n"
                + "    <p:outer id=\"a&quot;b\">\r\n"
                + "        <q:inner xmlns:q=\"urn:q\">1 &lt; 2</q:inner>\r\n"
                + "        <q:empty xmlns:q=\"urn:q\" />\r\n"
                + "    </p:outer>\r\n"
                + "</root>\r\n",
            updated
        );
    }

    [Theory]
    [InlineData(
        "<r xmlns=\"urn:p\">\n\t<a>\n\t</a>\n</r>",
        "<r xmlns=\"urn:p\">\n\t<a>\n\t  <leaf>t</leaf>\n\t</a>\n</r>"
    )]
    [InlineData(
        "<r xmlns=\"urn:p\">\n\t<a>\n\t\t<b/>\n\t</a>\n</r>",
        "<r xmlns=\"urn:p\">\n\t<a>\n\t\t<b/>\n\t\t<leaf>t</leaf>\n\t</a>\n</r>"
    )]
    [InlineData("<r xmlns=\"urn:p\"><a></a></r>", "<r xmlns=\"urn:p\"><a><leaf>t</leaf></a></r>")]
    [InlineData("<r xmlns=\"urn:p\"><a>\n  <b/></a></r>", "<r xmlns=\"urn:p\"><a>\n  <b/><leaf>t</leaf></a></r>")]
    [InlineData(
        "<r xmlns=\"urn:p\">\n  <a id=\"1\" />\n</r>",
        "<r xmlns=\"urn:p\">\n  <a id=\"1\">\n    <leaf>t</leaf>\n  </a>\n</r>"
    )]
    [InlineData("<r xmlns=\"urn:p\"><a/></r>", "<r xmlns=\"urn:p\"><a><leaf>t</leaf></a></r>")]
    public void AnElementIsAddedAsItsNeighborsAreWritten(string text, string expected) =>
        Assert.Equal(
            expected,
            Change(text, (edit, root) => edit.Append(root.Children[0], new XmlNewElement(P, "leaf", "p", "t")))
        );

    [Fact]
    public void ANamespaceWithoutAPrefixIsDeclaredOnceOnTheElementAdded()
    {
        string updated = Change(
            "<root>\n</root>",
            (edit, root) =>
                edit.Append(
                    root,
                    new XmlNewElement(P, "outer", "p").With(
                        new XmlNewElement(P, "middle", "p").With(new XmlNewElement(Q, "inner", "q", "x"))
                    )
                )
        );

        Assert.Equal(
            "<root>\n  <p:outer xmlns:p=\"urn:p\">\n    <p:middle>\n      <q:inner xmlns:q=\"urn:q\">x</q:inner>\n    </p:middle>\n  </p:outer>\n</root>",
            updated
        );
    }

    [Theory]
    [InlineData(
        "<r xmlns=\"urn:p\">\n  <a/>\n  <b/>\n</r>",
        "<r xmlns=\"urn:p\">\n  <a/>\n  <leaf>t</leaf>\n  <b/>\n</r>"
    )]
    [InlineData(
        "<r xmlns=\"urn:p\">\r\n  <a>\r\n    <c/>\r\n  </a>\r\n</r>",
        "<r xmlns=\"urn:p\">\r\n  <a>\r\n    <c/>\r\n  </a>\r\n  <leaf>t</leaf>\r\n</r>"
    )]
    [InlineData("<r xmlns=\"urn:p\"><a/><b/></r>", "<r xmlns=\"urn:p\"><a/><leaf>t</leaf><b/></r>")]
    public void AnElementIsAddedJustAfterAnother(string text, string expected) =>
        Assert.Equal(
            expected,
            Change(text, (edit, root) => edit.InsertAfter(root.Children[0], new XmlNewElement(P, "leaf", "p", "t")))
        );

    [Theory]
    [InlineData(
        "<r xmlns=\"urn:p\">\n  <a/>\n  <b/>\n</r>",
        "<r xmlns=\"urn:p\">\n  <a/>\n  <leaf>t</leaf>\n  <b/>\n</r>"
    )]
    [InlineData(
        "<r xmlns=\"urn:p\">\r\n  <a/>\r\n  <!-- b -->\r\n\t<b>\r\n    <c/>\r\n\t</b>\r\n</r>",
        "<r xmlns=\"urn:p\">\r\n  <a/>\r\n  <!-- b -->\r\n\t<leaf>t</leaf>\r\n\t<b>\r\n    <c/>\r\n\t</b>\r\n</r>"
    )]
    [InlineData("<r xmlns=\"urn:p\"><a/><b/></r>", "<r xmlns=\"urn:p\"><a/><leaf>t</leaf><b/></r>")]
    public void AnElementIsAddedJustBeforeAnother(string text, string expected) =>
        Assert.Equal(
            expected,
            Change(text, (edit, root) => edit.InsertBefore(root.Children[1], new XmlNewElement(P, "leaf", "p", "t")))
        );

    [Fact]
    public void ElementsAddedBeforeTheSameOneAreAddedInTheOrderAskedFor()
    {
        string updated = Change(
            "<r xmlns=\"urn:p\">\n  <a>\n    <b/>\n  </a>\n  <z/>\n</r>",
            (edit, root) =>
            {
                edit.InsertBefore(root.Children[1], new XmlNewElement(P, "first", "p").With(new XmlNewElement(P, "x")));
                edit.InsertBefore(root.Children[1], new XmlNewElement(P, "second", "p"));
            }
        );

        Assert.Equal(
            "<r xmlns=\"urn:p\">\n  <a>\n    <b/>\n  </a>\n  <first>\n    <x />\n  </first>\n  <second />\n  <z/>\n</r>",
            updated
        );
    }

    [Fact]
    public void ChangesToDifferentPlacesAreMadeTogetherInTheOrderAskedFor()
    {
        string updated = Change(
            "<r xmlns=\"urn:p\">\n  <a x=\"1\"/>\n  <b>old</b>\n</r>",
            (edit, root) =>
            {
                edit.SetText(root.Children[1], "new");
                edit.Rename(root.Children[0], "c");
                edit.SetValue(root.Children[0].Attribute("", "x")!, "2");
                edit.Append(root, new XmlNewElement(P, "first", "p"));
                edit.Append(root, new XmlNewElement(P, "second", "p"));
            }
        );

        Assert.Equal("<r xmlns=\"urn:p\">\n  <c x=\"2\"/>\n  <b>new</b>\n  <first />\n  <second />\n</r>", updated);
    }

    [Fact]
    public void NoChangeGivesTheSameTextAndTwoChangesToOnePlaceAreRefused()
    {
        const string text = "<a><b>x</b></a>";
        Assert.True(XmlSource.TryRead(text, out XmlSource? source, out _));
        Assert.Same(text, new XmlSourceEdit(source).Apply());

        var edit = new XmlSourceEdit(source);
        edit.Remove(source.Root.Children[0]);
        edit.SetText(source.Root.Children[0], "y");
        Assert.Throws<InvalidOperationException>(() => edit.Apply());
    }

    [Fact]
    public void AnElementInANamespaceNothingStandsForNeedsAPrefixToDeclare()
    {
        Assert.True(XmlSource.TryRead("<a/>", out XmlSource? source, out _));
        var edit = new XmlSourceEdit(source);

        Assert.Throws<InvalidOperationException>(() => edit.Append(source.Root, new XmlNewElement(P, "b")));
    }

    [Fact]
    public void RemovingAnElementTakesWhatWasRemovedInsideIt()
    {
        const string text = "<a>\n  <b>\n    <c/>\n    <d/>\n  </b>\n  <e/>\n</a>";
        Assert.True(XmlSource.TryRead(text, out XmlSource? source, out _));
        XmlSourceElement b = source.Root.Children[0];

        var edit = new XmlSourceEdit(source);
        edit.Remove(b.Children[0]);
        edit.Remove(b);

        Assert.Equal("<a>\n  <e/>\n</a>", edit.Apply());
    }
}
