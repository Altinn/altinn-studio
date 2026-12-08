using System.Collections.Generic;
using Altinn.Studio.Common.Serialization;
using Xunit;

namespace Altinn.Studio.Common.Tests.Serialization;

using Assert = Xunit.Assert;

public sealed class NanoYamlTests
{
    [Fact]
    public void EmptyAndCommentOnlyInput_ReturnsNoDocuments()
    {
        Assert.Empty(NanoYamlParser.ParseDocuments(string.Empty));
        Assert.Empty(NanoYamlParser.ParseDocuments("   \n# just a comment\n\r\n  # another\n"));
        Assert.Null(NanoYamlParser.ParseSingleDocument("# empty\n"));
    }

    [Fact]
    public void ByteOrderMarkAndCrlf_AreHandledCleanly()
    {
        string yaml = "\uFEFFapiVersion: altinn.studio/v1\r\nkind: App\r\n";

        var mapping = Assert.IsType<YamlMapping>(NanoYamlParser.ParseSingleDocument(yaml));

        Assert.Equal(2, mapping.Entries.Count);
        Assert.Equal("apiVersion", Assert.IsType<YamlScalar>(mapping.Entries[0].Key).Value);
        Assert.Equal("altinn.studio/v1", Assert.IsType<YamlScalar>(mapping.Entries[0].Value).Value);
        Assert.Equal(1, mapping.Entries[0].Key.Start.Line);
        Assert.Equal(1, mapping.Entries[0].Key.Start.Column);
        Assert.Equal(2, mapping.Entries[1].Key.Start.Line);
        Assert.Equal(1, mapping.Entries[1].Key.Start.Column);
    }

    [Fact]
    public void BlockMappingsAndSequences_ParseNestedStructure()
    {
        string yaml = """
            apiVersion: altinn.studio/v1 # inline comment
            kind: App
            spec:
              empty:
              url: https://example.com:8443/path#fragment
              names:
                - first
                - second
              sameIndent:
              - a
              - b
              nested:
                - key: value
                  other: 2
            """;

        var root = Assert.IsType<YamlMapping>(NanoYamlParser.ParseSingleDocument(yaml));
        Assert.Equal(3, root.Entries.Count);

        var spec = Assert.IsType<YamlMapping>(root.Entries[2].Value);
        Assert.Equal(5, spec.Entries.Count);

        var empty = Assert.IsType<YamlScalar>(spec.Entries[0].Value);
        Assert.Equal(string.Empty, empty.Value);
        Assert.True(empty.IsPlain);

        var url = Assert.IsType<YamlScalar>(spec.Entries[1].Value);
        Assert.Equal("https://example.com:8443/path#fragment", url.Value);

        var names = Assert.IsType<YamlSequence>(spec.Entries[2].Value);
        Assert.Equal(["first", "second"], [.. System.Linq.Enumerable.Select(names.Items, i => ((YamlScalar)i).Value)]);

        var sameIndent = Assert.IsType<YamlSequence>(spec.Entries[3].Value);
        Assert.Equal(["a", "b"], [.. System.Linq.Enumerable.Select(sameIndent.Items, i => ((YamlScalar)i).Value)]);

        var nestedSeq = Assert.IsType<YamlSequence>(spec.Entries[4].Value);
        var nestedMap = Assert.IsType<YamlMapping>(Assert.Single(nestedSeq.Items));
        Assert.Equal("value", Assert.IsType<YamlScalar>(nestedMap.Entries[0].Value).Value);
        Assert.Equal("2", Assert.IsType<YamlScalar>(nestedMap.Entries[1].Value).Value);
    }

    [Fact]
    public void FlowCollections_ParseNestedAndTrailingCommas()
    {
        string yaml = """
            emptyMap: {}
            emptySeq: []
            flowMap: { a: 1, b: [2, 3,], c: { d: "x" }, }
            multiline: [
              one, # comment
              two,
            ]
            """;

        var root = Assert.IsType<YamlMapping>(NanoYamlParser.ParseSingleDocument(yaml));
        Assert.Empty(Assert.IsType<YamlMapping>(root.Entries[0].Value).Entries);
        Assert.Empty(Assert.IsType<YamlSequence>(root.Entries[1].Value).Items);

        var flowMap = Assert.IsType<YamlMapping>(root.Entries[2].Value);
        Assert.Equal(3, flowMap.Entries.Count);
        Assert.Equal("1", Assert.IsType<YamlScalar>(flowMap.Entries[0].Value).Value);
        var innerSeq = Assert.IsType<YamlSequence>(flowMap.Entries[1].Value);
        Assert.Equal(2, innerSeq.Items.Count);
        var innerMap = Assert.IsType<YamlMapping>(flowMap.Entries[2].Value);
        var dVal = Assert.IsType<YamlScalar>(innerMap.Entries[0].Value);
        Assert.Equal("x", dVal.Value);
        Assert.Equal(YamlScalarStyle.DoubleQuoted, dVal.Style);

        var multiline = Assert.IsType<YamlSequence>(root.Entries[3].Value);
        Assert.Equal(2, multiline.Items.Count);
        Assert.Equal("one", Assert.IsType<YamlScalar>(multiline.Items[0]).Value);
        Assert.Equal("two", Assert.IsType<YamlScalar>(multiline.Items[1]).Value);
    }

    [Fact]
    public void QuotedScalars_PreserveStyleAndUnescape()
    {
        string yaml = """
            single: 'it''s # not a comment: yes'
            double: "line1\nline2\t\"q\"\\/\0\x41\u0042\U0001F600"
            plainNumber: 9
            quotedNumber: "9"
            plainYes: yes
            """;

        var root = Assert.IsType<YamlMapping>(NanoYamlParser.ParseSingleDocument(yaml));

        var single = Assert.IsType<YamlScalar>(root.Entries[0].Value);
        Assert.Equal("it's # not a comment: yes", single.Value);
        Assert.Equal(YamlScalarStyle.SingleQuoted, single.Style);

        var dbl = Assert.IsType<YamlScalar>(root.Entries[1].Value);
        Assert.Equal("line1\nline2\t\"q\"\\/\0AB\U0001F600", dbl.Value);
        Assert.Equal(YamlScalarStyle.DoubleQuoted, dbl.Style);

        var plainNum = Assert.IsType<YamlScalar>(root.Entries[2].Value);
        Assert.Equal("9", plainNum.Value);
        Assert.Equal(YamlScalarStyle.Plain, plainNum.Style);

        var quotedNum = Assert.IsType<YamlScalar>(root.Entries[3].Value);
        Assert.Equal("9", quotedNum.Value);
        Assert.Equal(YamlScalarStyle.DoubleQuoted, quotedNum.Style);

        var plainYes = Assert.IsType<YamlScalar>(root.Entries[4].Value);
        Assert.Equal("yes", plainYes.Value);
        Assert.True(plainYes.IsPlain);
    }

    [Fact]
    public void BlockScalars_SupportLiteralFoldedAndChomping()
    {
        string yaml = """
            literal: |
              line 1
              line 2
            strip: |-
              no newline
            keep: |+
              two newlines

            folded: >
              hello
              world

              next para
            nextKey: ok
            """;

        var root = Assert.IsType<YamlMapping>(NanoYamlParser.ParseSingleDocument(yaml));
        Assert.Equal("line 1\nline 2\n", Assert.IsType<YamlScalar>(root.Entries[0].Value).Value);
        Assert.Equal(YamlScalarStyle.Literal, Assert.IsType<YamlScalar>(root.Entries[0].Value).Style);
        Assert.Equal("no newline", Assert.IsType<YamlScalar>(root.Entries[1].Value).Value);
        Assert.Equal("two newlines\n\n", Assert.IsType<YamlScalar>(root.Entries[2].Value).Value);
        Assert.Equal("hello world\n\nnext para\n", Assert.IsType<YamlScalar>(root.Entries[3].Value).Value);
        Assert.Equal(YamlScalarStyle.Folded, Assert.IsType<YamlScalar>(root.Entries[3].Value).Style);
        Assert.Equal("ok", Assert.IsType<YamlScalar>(root.Entries[4].Value).Value);
    }

    [Fact]
    public void MultiDocumentStream_ReturnsEachDocument()
    {
        string yaml = """
            a: 1
            ---
            b: 2
            ...
            """;

        IReadOnlyList<YamlNode> docs = NanoYamlParser.ParseDocuments(yaml);
        Assert.Equal(2, docs.Count);
        Assert.Equal("a", Assert.IsType<YamlScalar>(Assert.IsType<YamlMapping>(docs[0]).Entries[0].Key).Value);
        Assert.Equal("b", Assert.IsType<YamlScalar>(Assert.IsType<YamlMapping>(docs[1]).Entries[0].Key).Value);

        Assert.Throws<NanoYamlException>(() => NanoYamlParser.ParseSingleDocument(yaml));
    }

    [Fact]
    public void AnchorsAliasesAndTags_AreRecordedWithoutExpansion()
    {
        string yaml = """
            anchoredMap: &m
              a: !!int 9
              b: ! true
            anchoredSeq: &s
              - x
            aliasRef: *m
            """;

        var root = Assert.IsType<YamlMapping>(NanoYamlParser.ParseSingleDocument(yaml));

        var anchoredMap = Assert.IsType<YamlMapping>(root.Entries[0].Value);
        Assert.Equal("m", anchoredMap.Anchor);
        Assert.Null(anchoredMap.Tag);

        var taggedInt = Assert.IsType<YamlScalar>(anchoredMap.Entries[0].Value);
        Assert.Equal("!!int", taggedInt.Tag);
        Assert.Equal("9", taggedInt.Value);

        var nonSpecificTag = Assert.IsType<YamlScalar>(anchoredMap.Entries[1].Value);
        Assert.Equal("!", nonSpecificTag.Tag);
        Assert.Equal("true", nonSpecificTag.Value);

        var anchoredSeq = Assert.IsType<YamlSequence>(root.Entries[1].Value);
        Assert.Equal("s", anchoredSeq.Anchor);

        var alias = Assert.IsType<YamlAlias>(root.Entries[2].Value);
        Assert.Equal("m", alias.Name);
    }

    [Fact]
    public void DuplicateKeys_ThrowWithLineAndColumn()
    {
        string yaml = "a: 1\nb: 2\na: 3\n";

        var ex = Assert.Throws<NanoYamlException>(() => NanoYamlParser.ParseDocuments(yaml));
        Assert.Equal(3, ex.Line);
        Assert.Equal(1, ex.Column);
    }

    [Fact]
    public void DuplicateKeys_InFlowMapping_Throw()
    {
        var ex = Assert.Throws<NanoYamlException>(() => NanoYamlParser.ParseDocuments("{ a: 1, a: 2 }"));
        Assert.Equal(1, ex.Line);
        Assert.Equal(9, ex.Column);
    }

    [Fact]
    public void MaxDepth_IsEnforcedWithoutStackOverflow()
    {
        string content = "spec: " + new string('[', 200_000);
        var options = new YamlReadOptions(maxDepth: 32);

        var ex = Assert.Throws<NanoYamlException>(() => NanoYamlParser.ParseDocuments(content, options));
        Assert.True(ex.IsMaxDepthExceeded);
        Assert.Equal(32, ex.MaxDepth);
        Assert.Equal(1, ex.Line);
        Assert.Equal(38, ex.Column);
    }

    [Theory]
    [InlineData("a:\n\tb: 1\n")]
    [InlineData("a: [1, 2\n")]
    [InlineData("a: { b: 1\n")]
    [InlineData("a: \"unterminated\n")]
    [InlineData("a: 'unterminated\n")]
    [InlineData("a: \"\\q\"\n")]
    [InlineData("a: {} extra\n")]
    [InlineData("a: \"ok\" extra\n")]
    [InlineData("%YAML 1.2\n---\na: 1\n")]
    [InlineData("? complex\n: key\n")]
    [InlineData("a: &\n")]
    [InlineData("a: *\n")]
    public void InvalidYaml_ThrowsNanoYamlException(string yaml)
    {
        Assert.Throws<NanoYamlException>(() => NanoYamlParser.ParseDocuments(yaml));
    }
}
