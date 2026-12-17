using System;
using System.Linq;
using Altinn.Studio.Common.Serialization;
using Xunit;

namespace Altinn.Studio.Common.Tests.Serialization;

using Assert = Xunit.Assert;

public sealed class XmlSourceTests
{
    private const string Bpmn = "http://www.omg.org/spec/BPMN/20100524/MODEL";
    private const string Altinn = "http://altinn.no/process";

    private static XmlSource Read(string text)
    {
        Assert.True(XmlSource.TryRead(text, out XmlSource? source, out XmlReadError error), error.Message);
        return source;
    }

    private static string Written(XmlSource source, int start, int end) => source.Text.Substring(start, end - start);

    [Theory]
    [InlineData("<a><b id=\"1\">text</b><c/></a>")]
    [InlineData(
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<!-- first -->\n<a>\n  <b id=\"1\">text</b>\n  <c />\n</a>\n"
    )]
    [InlineData("<a>\r\n\t<b id='1'\r\n\t   >text</b >\r\n\t<c\r\n/>\r\n</a>")]
    [InlineData("<a>\r<b id=\"1\">text</b>\r<c/>\r</a>")]
    [InlineData("<a><!-- <b> --><![CDATA[<b>]]><b id=\"1\">text</b><?pi <c/> ?><c/></a>")]
    [InlineData("<a>\U0001F600 æøå\n  <b id=\"1\">text</b> \U0001F600 <c/></a>")]
    public void EachElementIsWhereItIsWritten(string text)
    {
        XmlSource source = Read(text);
        XmlSourceElement b = source.Root.Children[0];
        XmlSourceElement c = source.Root.Children[1];

        Assert.Equal(("a", "b", "c"), (source.Root.LocalName, b.LocalName, c.LocalName));
        Assert.StartsWith("<b", Written(source, b.Start, b.NameEnd), StringComparison.Ordinal);
        Assert.Equal("text", Written(source, b.StartTagEnd, b.EndTagStart));
        Assert.StartsWith("</b", Written(source, b.EndTagStart, b.End), StringComparison.Ordinal);
        Assert.EndsWith(">", Written(source, b.EndTagStart, b.End), StringComparison.Ordinal);
        Assert.False(b.IsEmpty);
        Assert.Equal("text", b.Text);

        Assert.True(c.IsEmpty);
        Assert.StartsWith("<c", Written(source, c.Start, c.End), StringComparison.Ordinal);
        Assert.EndsWith("/>", Written(source, c.Start, c.End), StringComparison.Ordinal);
        Assert.Equal((c.End, c.End), (c.StartTagEnd, c.EndTagStart));

        XmlSourceAttribute id = Assert.Single(b.Attributes);
        Assert.Equal("id", Written(source, id.NameStart, id.NameEnd));
        Assert.Equal("1", Written(source, id.ValueStart, id.ValueEnd));
        Assert.Same(source.Root, b.Parent);
        Assert.Equal(
            source.Text.Length,
            source.Text.IndexOf('>', source.Root.EndTagStart) + 1 + (source.Text.Length - source.Root.End)
        );
    }

    [Fact]
    public void AnElementKnowsItsLineItsNamespaceAndWhatItIsWrittenWith()
    {
        XmlSource source = Read(
            $"""
            <bpmn:definitions xmlns:bpmn="{Bpmn}" xmlns:altinn="{Altinn}">
              <bpmn:process id="p">
                <bpmn:task id="Task_1" name="A &amp; B" altinn:x='"q"'>
                  <altinn:taskType>da<!-- c -->ta</altinn:taskType>
                </bpmn:task>
              </bpmn:process>
            </bpmn:definitions>
            """
        );

        XmlSourceElement task = source.Root.Children[0].Children[0];
        Assert.Equal(("bpmn", "task", Bpmn, 3), (task.Prefix, task.LocalName, task.NamespaceUri, task.Line));
        Assert.True(task.Is(Bpmn, "task"));
        Assert.Equal("A & B", task.Attribute("", "name")?.Value);
        Assert.Equal("\"q\"", task.Attribute(Altinn, "x")?.Value);
        Assert.Null(task.Attribute("", "x"));
        Assert.Equal("data", task.Child(Altinn, "taskType")?.Text);
        Assert.Null(task.Child(Bpmn, "taskType"));
        Assert.Equal(["id", "name", "x"], task.Attributes.Select(attribute => attribute.LocalName));
    }

    [Fact]
    public void APrefixStandsForANamespaceWhereItIsDeclaredAndInside()
    {
        XmlSource source = Read(
            """<a xmlns="urn:default" xmlns:p="urn:p"><b xmlns:q="urn:q" xmlns:p="urn:other"><c/></b><d xmlns=""/></a>"""
        );
        XmlSourceElement b = source.Root.Children[0];
        XmlSourceElement c = b.Children[0];
        XmlSourceElement d = source.Root.Children[1];

        Assert.Equal("", source.Root.PrefixOf("urn:default"));
        Assert.Equal("p", source.Root.PrefixOf("urn:p"));
        Assert.Null(source.Root.PrefixOf("urn:q"));
        Assert.Equal("q", c.PrefixOf("urn:q"));
        Assert.Equal("p", c.PrefixOf("urn:other"));
        Assert.Null(c.PrefixOf("urn:p"));
        Assert.Equal("urn:default", c.NamespaceUri);
        Assert.Null(d.PrefixOf("urn:default"));
        Assert.Equal("", d.NamespaceUri);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not xml")]
    [InlineData("<a><b></a>")]
    [InlineData("<a/><b/>")]
    [InlineData("<!DOCTYPE a [<!ENTITY e \"x\">]><a>&e;</a>")]
    public void ATextThatIsNotXmlIsRefused(string text)
    {
        Assert.False(XmlSource.TryRead(text, out _, out XmlReadError error));
        Assert.NotEmpty(error.Message);
    }

    [Theory]
    [InlineData("<a> x </a>", " x ")]
    [InlineData("<a>\n  <b/>\n</a>", "")]
    [InlineData("<a>\n  <b/>\n  x<!--c-->  <!--d-->y\n  <b/>\n</a>", "\n  x  y\n  ")]
    [InlineData("<a>  <![CDATA[x]]>  </a>", "x")]
    public void TheTextOfAnElementRunsFromItsFirstTextToItsLast(string text, string expected) =>
        Assert.Equal(expected, Read(text).Root.Text);

    [Fact]
    public void ADocumentTypeDeclarationIsReadPastWhenAskedAndNothingItDeclaresIsKnown()
    {
        const string text = "<!DOCTYPE a [<!ENTITY e \"x\">]>\n<a><b/></a>";

        Assert.False(XmlSource.TryRead(text, out _, out _));
        Assert.True(XmlSource.TryRead(text, ignoreDocumentType: true, out XmlSource? source, out _));
        Assert.True(source.IgnoresDocumentType);
        Assert.Equal("<b/>", Written(source, source.Root.Children[0].Start, source.Root.Children[0].End));
        Assert.False(XmlSource.TryRead("<!DOCTYPE a [<!ENTITY e \"x\">]><a>&e;</a>", true, out _, out _));
    }

    [Fact]
    public void ANameWithoutAPrefixIsInNoNamespaceWhereNoDefaultNamespaceIsDeclared()
    {
        XmlSource source = Read("<a><b xmlns=\"urn:d\"><c/></b></a>");

        Assert.Equal("", source.Root.PrefixOf(""));
        Assert.Null(source.Root.Children[0].Children[0].PrefixOf(""));
    }
}
