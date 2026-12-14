using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Altinn.Studio.Common.Serialization;
using Xunit;

namespace Altinn.Studio.Common.Tests.Serialization;

using Assert = Xunit.Assert;

public sealed class NanoYamlReaderTests
{
    [Fact]
    public void AStreamWithoutDocuments_ReadsAsNone()
    {
        using var reader = new NanoYamlReader();

        Assert.True(reader.TryRead(string.Empty, out NanoYamlValue root, out NanoReadError error));
        Assert.Equal(0, reader.DocumentCount);
        Assert.Equal(NanoYamlType.Undefined, root.Type);
        Assert.Equal(NanoReadErrorKind.None, error.Kind);

        Assert.True(reader.TryRead("   \n# just a comment\n\r\n  # another\n", out root, out _));
        Assert.Equal(0, reader.DocumentCount);
        Assert.Equal(default, root);
        Assert.Throws<ArgumentOutOfRangeException>(() => reader.GetDocument(0));
    }

    [Fact]
    public void ByteOrderMarkAndCrlf_AreNotContent()
    {
        using var reader = new NanoYamlReader();
        NanoYamlValue mapping = Read(reader, "\uFEFFapiVersion: altinn.studio/v1\r\nkind: App\r\n");

        Assert.Equal(NanoYamlType.Mapping, mapping.Type);
        Assert.Equal(2, mapping.Count);
        NanoYamlProperty[] entries = [.. mapping.EnumerateObject()];
        Assert.True(entries[0].IsPropertyName("apiVersion".AsSpan()));
        Assert.True(entries[0].Value.StringEquals("altinn.studio/v1"));
        Assert.Equal(1, entries[0].Key.Start);
        Assert.Equal("kind", entries[1].Name);

        Assert.False(reader.TryRead("\uFEFFa: 1\r\nb: [\r\n", out _, out NanoReadError error));
        Assert.Equal(2, error.Line);
        Assert.Equal(4, error.Column);
        Assert.Equal("Unterminated flow sequence. (line 2, column 4)", error.ToString());
    }

    [Fact]
    public void BlockMappingsAndSequences_ReadAsNestedValues()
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

        using var reader = new NanoYamlReader();
        NanoYamlValue root = Read(reader, yaml);
        Assert.Equal(NanoYamlType.Mapping, root.Type);
        Assert.Equal(3, root.Count);

        NanoYamlValue spec = root.GetProperty("spec");
        Assert.Equal(NanoYamlType.Mapping, spec.Type);
        Assert.Equal(5, spec.Count);

        NanoYamlValue empty = spec.GetProperty("empty");
        Assert.Equal(NanoYamlType.Null, empty.Type);
        Assert.Equal(string.Empty, empty.ToString());
        Assert.Equal(empty.Start, empty.End);
        Assert.Equal(NanoYamlScalarStyle.Plain, empty.ScalarStyle);

        Assert.Equal("https://example.com:8443/path#fragment", spec.GetPropertyIgnoreCase("URL").GetString());
        Assert.Equal(["first", "second"], spec.GetProperty("names").EnumerateArray().Select(i => i.GetString()));
        Assert.Equal(["a", "b"], spec.GetProperty("sameIndent").EnumerateArray().Select(i => i.GetString()));

        NanoYamlValue nested = Assert.Single(spec.GetProperty("nested").EnumerateArray());
        Assert.Equal("value", nested.GetProperty("key").GetString());
        Assert.True(nested.GetProperty("other").TryGetInt32(out int other) && other == 2);
        Assert.Equal("key: value\n      other: 2", nested.ToString());
    }

    [Fact]
    public void FlowCollections_ReadWithTrailingCommasAndOverLines()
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

        using var reader = new NanoYamlReader();
        NanoYamlValue root = Read(reader, yaml);
        Assert.Equal(NanoYamlType.Mapping, root.GetProperty("emptyMap").Type);
        Assert.Equal(0, root.GetProperty("emptyMap").Count);
        Assert.Equal(NanoYamlType.Sequence, root.GetProperty("emptySeq").Type);
        Assert.Empty(root.GetProperty("emptySeq").EnumerateArray());

        NanoYamlValue flowMap = root.GetProperty("flowMap");
        Assert.Equal(3, flowMap.Count);
        Assert.True(flowMap.GetProperty("a").TryGetInt32(out int a) && a == 1);
        Assert.Equal(2, flowMap.GetProperty("b").Count);

        NanoYamlValue d = flowMap.GetProperty("c").GetProperty("d");
        Assert.Equal("x", d.GetString());
        Assert.Equal(NanoYamlScalarStyle.DoubleQuoted, d.ScalarStyle);
        Assert.Equal(["one", "two"], root.GetProperty("multiline").EnumerateArray().Select(i => i.GetString()));
    }

    [Fact]
    public void QuotedScalars_KeepTheirStyleAndHaveTheirEscapesRead()
    {
        string yaml = """
            single: 'it''s # not a comment: yes'
            double: "line1\nline2\t\"q\"\\/\0\x41\u0042\U0001F600"
            plainNumber: 9
            quotedNumber: "9"
            plainYes: yes
            """;

        using var reader = new NanoYamlReader();
        NanoYamlValue root = Read(reader, yaml);

        NanoYamlValue single = root.GetProperty("single");
        Assert.Equal("it's # not a comment: yes", single.GetString());
        Assert.Equal(NanoYamlScalarStyle.SingleQuoted, single.ScalarStyle);
        Assert.Equal(NanoYamlType.String, single.Type);

        NanoYamlValue quoted = root.GetProperty("double");
        Assert.Equal("line1\nline2\t\"q\"\\/\0AB" + char.ConvertFromUtf32(0x1F600), quoted.GetString());
        Assert.Equal(NanoYamlScalarStyle.DoubleQuoted, quoted.ScalarStyle);

        Assert.Equal(NanoYamlType.Integer, root.GetProperty("plainNumber").Type);
        Assert.Equal(NanoYamlType.String, root.GetProperty("quotedNumber").Type);
        Assert.Equal("9", root.GetProperty("quotedNumber").GetString());
        Assert.Equal("\"9\"", root.GetProperty("quotedNumber").ToString());
        Assert.Equal(NanoYamlType.String, root.GetProperty("plainYes").Type);
    }

    [Theory]
    [InlineData("0", 0x00)]
    [InlineData("a", 0x07)]
    [InlineData("b", 0x08)]
    [InlineData("t", 0x09)]
    [InlineData("n", 0x0A)]
    [InlineData("v", 0x0B)]
    [InlineData("f", 0x0C)]
    [InlineData("r", 0x0D)]
    [InlineData("e", 0x1B)]
    [InlineData(" ", 0x20)]
    [InlineData("\"", 0x22)]
    [InlineData("/", 0x2F)]
    [InlineData("\\", 0x5C)]
    [InlineData("N", 0x85)]
    [InlineData("_", 0xA0)]
    [InlineData("L", 0x2028)]
    [InlineData("P", 0x2029)]
    [InlineData("x41", 0x41)]
    [InlineData("u00E9", 0xE9)]
    [InlineData("U0001F600", 0x1F600)]
    [InlineData("uD83D\\uDE00", 0x1F600)]
    public void DoubleQuotedEscapes_AreTheCharactersYamlNames(string escape, int codePoint)
    {
        using var reader = new NanoYamlReader();
        NanoYamlValue value = Read(reader, "k: \"<\\" + escape + ">\"\n").GetProperty("k");

        Assert.Equal("<" + char.ConvertFromUtf32(codePoint) + ">", value.GetString());
    }

    [Theory]
    [InlineData("k: \"a\n  b\"\n", "a b")]
    [InlineData("k: \"a  \n\n  b\"\n", "a\nb")]
    [InlineData("k: \"a\\\n  b\"\n", "ab")]
    [InlineData("k: \"a \\\n  b\"\n", "a b")]
    [InlineData("k: \"a \\\n\n  b\"\n", "a \nb")]
    [InlineData("k: \"a\\\n \n\n  b\"\n", "a\n\nb")]
    [InlineData("k: \"a\\t\n  b\"\n", "a\t b")]
    [InlineData("k: \"a\\t  \n  b\"\n", "a\t b")]
    [InlineData("k: \"a\\ \n  b\"\n", "a  b")]
    [InlineData("k: 'a\n  b'\n", "a b")]
    [InlineData("k: 'a  \n\n\n  b''c'\n", "a\n\nb'c")]
    [InlineData("k: a\n  b\n\n  c # comment\n", "a b\nc")]
    [InlineData("k:\n    a\n  b\n", "a b")]
    [InlineData("k: [a\n  b, c]\n", "a b")]
    public void ScalarsOverSeveralLines_FoldTheirLineBreaks(string yaml, string expected)
    {
        using var reader = new NanoYamlReader();
        NanoYamlValue value = Read(reader, yaml).GetProperty("k");
        Assert.Equal(
            expected,
            value.Type == NanoYamlType.Sequence ? value.EnumerateArray().First().GetString() : value.GetString()
        );
    }

    [Fact]
    public void BlockScalars_AreLiteralOrFoldedAndChomped()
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

        using var reader = new NanoYamlReader();
        NanoYamlValue root = Read(reader, yaml);
        Assert.Equal("line 1\nline 2\n", root.GetProperty("literal").GetString());
        Assert.Equal(NanoYamlScalarStyle.Literal, root.GetProperty("literal").ScalarStyle);
        Assert.Equal(NanoYamlType.String, root.GetProperty("literal").Type);
        Assert.Equal("no newline", root.GetProperty("strip").GetString());
        Assert.Equal("two newlines\n\n", root.GetProperty("keep").GetString());
        Assert.Equal("hello world\nnext para\n", root.GetProperty("folded").GetString());
        Assert.Equal(NanoYamlScalarStyle.Folded, root.GetProperty("folded").ScalarStyle);
        Assert.Equal("ok", root.GetProperty("nextKey").GetString());
    }

    [Theory]
    [InlineData("k: >\n  a\n  b\n", "a b\n")]
    [InlineData("k: >\n  a\n\n  b\n", "a\nb\n")]
    [InlineData("k: >\n  a\n\n\n  b\n", "a\n\nb\n")]
    [InlineData("k: >\n\n  a\n", "\na\n")]
    [InlineData("k: >\n  a\n    more\n  b\n", "a\n  more\nb\n")]
    [InlineData("k: >\n  a\n\n    more\n\n  b\n", "a\n\n  more\n\nb\n")]
    [InlineData("k: >\n  a\n\n  \tmore\n\n  b\n", "a\n\n\tmore\n\nb\n")]
    [InlineData("k: |2\n   indented\n  base\n", " indented\nbase\n")]
    [InlineData("k: |\n  a\n   \n  b\n", "a\n \nb\n")]
    [InlineData("k: |\n", "")]
    [InlineData("k: |+\n\n\n", "\n\n")]
    [InlineData("k: |\n  no line break at the end", "no line break at the end")]
    [InlineData("k: |+\n  x\n  ", "x\n")]
    [InlineData("k: >\n  a\n  b", "a b")]
    [InlineData("k:\n    |\n  indented less than its indicator\n", "indented less than its indicator\n")]
    [InlineData("k:\n    |\n  # not a comment\n", "# not a comment\n")]
    public void BlockScalars_FoldAndIndentAsTheSpecSays(string yaml, string expected)
    {
        using var reader = new NanoYamlReader();
        Assert.Equal(expected, Read(reader, yaml).GetProperty("k").GetString());
    }

    [Fact]
    public void CompactCollections_MayFollowASequenceEntry()
    {
        using var reader = new NanoYamlReader();
        NanoYamlValue root = Read(reader, "- a: 1\n  b: 2\n- - x\n  - y\n");

        Assert.Equal(NanoYamlType.Sequence, root.Type);
        NanoYamlValue[] items = [.. root.EnumerateArray()];
        Assert.Equal(2, items.Length);
        Assert.Equal(NanoYamlType.Mapping, items[0].Type);
        Assert.Equal(2, items[0].Count);
        Assert.Equal(NanoYamlType.Sequence, items[1].Type);
        Assert.Equal(2, items[1].Count);
    }

    [Theory]
    [InlineData("~", NanoYamlType.Null)]
    [InlineData("NULL", NanoYamlType.Null)]
    [InlineData("", NanoYamlType.Null)]
    [InlineData("True", NanoYamlType.Boolean)]
    [InlineData("false", NanoYamlType.Boolean)]
    [InlineData("-12", NanoYamlType.Integer)]
    [InlineData("0x1F", NanoYamlType.Integer)]
    [InlineData("0o17", NanoYamlType.Integer)]
    [InlineData("1.5e3", NanoYamlType.Float)]
    [InlineData(".inf", NanoYamlType.Float)]
    [InlineData("-.INF", NanoYamlType.Float)]
    [InlineData(".NaN", NanoYamlType.Float)]
    [InlineData("yes", NanoYamlType.String)]
    [InlineData("on", NanoYamlType.String)]
    [InlineData("1_000", NanoYamlType.String)]
    [InlineData("0b101", NanoYamlType.String)]
    [InlineData("'true'", NanoYamlType.String)]
    [InlineData("\"12\"", NanoYamlType.String)]
    [InlineData("|\n  12", NanoYamlType.String)]
    // The type is internal as built for netstandard2.0, where a public method cannot name it.
    public void Scalars_AreTypedByTheCoreSchema(string text, object expected)
    {
        using var reader = new NanoYamlReader();
        Assert.Equal(expected, Read(reader, $"k: {text}\n").GetProperty("k").Type);
    }

    [Fact]
    public void TypedGetters_ReadOnlyTheirOwnType()
    {
        using var reader = new NanoYamlReader();
        NanoYamlValue root = Read(
            reader,
            "t: TRUE\nf: false\nhex: 0x10\noct: 0o10\nbig: 9223372036854775808\nquoted: '1'\nfloat: 1.5\ninf: .inf\nnan: .nan\nseq: []\n"
        );

        Assert.True(root.GetProperty("t").GetBool());
        Assert.True(root.GetProperty("f").TryGetBool(out bool f) && !f);
        Assert.False(root.GetProperty("hex").TryGetBool(out _));
        Assert.Throws<InvalidOperationException>(() => root.GetProperty("hex").GetBool());

        Assert.True(root.GetProperty("hex").TryGetInt64(out long hex) && hex == 16);
        Assert.True(root.GetProperty("oct").TryGetInt32(out int oct) && oct == 8);
        Assert.Equal(NanoYamlType.Integer, root.GetProperty("big").Type);
        Assert.False(root.GetProperty("big").TryGetInt64(out _));
        Assert.False(root.GetProperty("quoted").TryGetInt64(out _));
        Assert.False(root.GetProperty("float").TryGetInt64(out _));

        Assert.Equal(1.5, root.GetProperty("float").GetNumber());
        Assert.Equal(16, root.GetProperty("hex").GetNumber());
        Assert.True(root.GetProperty("inf").TryGetDouble(out double inf) && double.IsPositiveInfinity(inf));
        Assert.True(root.GetProperty("nan").TryGetDouble(out double nan) && double.IsNaN(nan));
        Assert.Throws<InvalidOperationException>(() => root.GetProperty("quoted").GetNumber());

        // GetString is for a string. Any other scalar is plain, so its text is its source.
        Assert.True(root.GetProperty("quoted").TryGetString(out string quoted));
        Assert.Equal("1", quoted);
        Assert.Equal("'1'", root.GetProperty("quoted").ToString());
        Assert.True(root.GetProperty("quoted").StringEquals("1"));
        Assert.Equal("0x10", root.GetProperty("hex").ToString());
        Assert.Equal("TRUE", root.GetProperty("t").RawSpan.ToString());
        Assert.False(root.GetProperty("hex").TryGetString(out _));
        Assert.False(root.GetProperty("hex").StringEquals("0x10"));
        Assert.Throws<InvalidOperationException>(() => root.GetProperty("hex").GetString());
        Assert.Throws<InvalidOperationException>(() => root.GetProperty("t").GetStringSpan().Length);
        Assert.Throws<InvalidOperationException>(() => root.GetProperty("seq").GetString());
        Assert.Throws<InvalidOperationException>(() => root.GetString());
        Assert.False(root.StringEquals(""));
    }

    [Fact]
    public void AStreamOfSeveralDocuments_GivesEach()
    {
        string yaml = """
            a: 1
            ---
            b: 2
            ...
            --- third
            """;

        using var reader = new NanoYamlReader();
        NanoYamlValue root = Read(reader, yaml);

        Assert.Equal(3, reader.DocumentCount);
        Assert.Equal(root, reader.GetDocument(0));
        Assert.Equal(NanoYamlType.Integer, reader.GetDocument(0).GetProperty("a").Type);
        Assert.Equal(NanoYamlType.Integer, reader.GetDocument(1).GetProperty("b").Type);
        Assert.Equal("third", reader.GetDocument(2).GetString());
        Assert.Throws<ArgumentOutOfRangeException>(() => reader.GetDocument(3));
        Assert.Throws<ArgumentOutOfRangeException>(() => reader.GetDocument(-1));
    }

    [Theory]
    [InlineData("&x {a: 1}\n")]
    [InlineData("--- !!map\n&x {a: 1}\n")]
    [InlineData("key:\n  !!map {a: 1}\n")]
    [InlineData("key:\n  &x\n  {a: 1}\n")]
    public void AnAnchoredOrTaggedFlowMapping_IsNotABlockMapping(string yaml)
    {
        using var reader = new NanoYamlReader();
        NanoYamlValue root = Read(reader, yaml);
        NanoYamlValue mapping = root.GetProperty("key").Type == NanoYamlType.Undefined ? root : root.GetProperty("key");

        Assert.True(mapping.HasAnchor || mapping.HasTag);
        Assert.Equal("{a: 1}", mapping.ToString());
        Assert.True(mapping.GetProperty("a").TryGetInt32(out int a) && a == 1);
    }

    [Fact]
    public void ABlockScalarThatIsNotIndented_EndsAtADocumentMarker()
    {
        using var reader = new NanoYamlReader();
        Read(reader, "--- |\na\n---\nb\n...\n--- >\nc\n");

        Assert.Equal(3, reader.DocumentCount);
        Assert.Equal("a\n", reader.GetDocument(0).GetString());
        Assert.Equal("b", reader.GetDocument(1).GetString());
        Assert.Equal("c\n", reader.GetDocument(2).GetString());
    }

    [Theory]
    [InlineData("key:\n", 4)]
    [InlineData("key: !!str\n", 10)]
    [InlineData("key: &anchor # comment\nnext: 1\n", 13)]
    [InlineData("{key: }", 6)]
    [InlineData("{key: !!str , next: 1}", 12)]
    [InlineData("{key}", 4)]
    public void AValueThatIsLeftOut_IsANullWithNoSource(string yaml, int position)
    {
        using var reader = new NanoYamlReader();
        NanoYamlValue value = Read(reader, yaml).GetProperty("key");

        Assert.Equal(NanoYamlType.Null, value.Type);
        Assert.Equal(position, value.Start);
        Assert.Equal(position, value.End);
        Assert.Equal(string.Empty, value.ToString());
    }

    [Fact]
    public void ADocumentThatIsLeftOut_IsANullWithNoSource()
    {
        using var reader = new NanoYamlReader();
        NanoYamlValue first = Read(reader, "---\n--- # empty\n...\n");

        Assert.Equal(2, reader.DocumentCount);
        Assert.Equal(NanoYamlType.Null, first.Type);
        Assert.Equal(3, first.Start);
        Assert.Equal(3, first.End);
        Assert.Equal(string.Empty, reader.GetDocument(1).ToString());
    }

    [Fact]
    public void AKeyThatIsNotAString_HasItsSourceAsItsName()
    {
        using var reader = new NanoYamlReader();
        NanoYamlValue root = Read(reader, "1: one\ntrue: yes\n'quoted': q\n");
        NanoYamlProperty[] entries = [.. root.EnumerateObject()];

        Assert.Equal(["1", "true", "quoted"], entries.Select(entry => entry.Name));
        Assert.True(entries[0].IsPropertyName("1".AsSpan()));
        Assert.True(entries[1].IsPropertyNameIgnoreCase("TRUE".AsSpan()));
        Assert.Equal("one", root.GetProperty("1").GetString());
        Assert.Equal("q", root.GetProperty("quoted").GetString());
    }

    [Fact]
    public void AKeyThatIsNotAScalar_HasItsSourceAsItsName()
    {
        using var reader = new NanoYamlReader();
        NanoYamlProperty entry = Read(reader, "{[a, b]: 1, *alias : 2}").EnumerateObject().First();

        Assert.Equal(NanoYamlType.Sequence, entry.Key.Type);
        Assert.Equal("[a, b]", entry.Name);
        Assert.False(entry.IsPropertyName("[a, b]".AsSpan()));
    }

    [Fact]
    public void AnchorsAliasesAndTags_AreRecordedAndNotApplied()
    {
        string yaml = """
            --- &root !top
            anchoredMap: &m
              a: !!int 9
              b: ! true
            anchoredSeq: &s
              - x
            aliasRef: *m
            flow: [&f 1, !!str 2, *f]
            plain: 1
            """;

        using var reader = new NanoYamlReader();
        NanoYamlValue root = Read(reader, yaml);
        Assert.Equal("root", root.Anchor);
        Assert.Equal("!top", root.Tag);

        NanoYamlValue anchoredMap = root.GetProperty("anchoredMap");
        Assert.True(anchoredMap.HasAnchor);
        Assert.Equal("m", anchoredMap.Anchor);
        Assert.False(anchoredMap.HasTag);
        Assert.Null(anchoredMap.Tag);

        NanoYamlValue tagged = anchoredMap.GetProperty("a");
        Assert.Equal("!!int", tagged.Tag);
        Assert.Equal("9", tagged.ToString());

        NanoYamlValue nonSpecific = anchoredMap.GetProperty("b");
        Assert.True(nonSpecific.HasTag);
        Assert.Equal("!", nonSpecific.Tag);
        Assert.Equal(NanoYamlType.Boolean, nonSpecific.Type);

        Assert.Equal("s", root.GetProperty("anchoredSeq").Anchor);

        NanoYamlValue alias = root.GetProperty("aliasRef");
        Assert.Equal(NanoYamlType.Alias, alias.Type);
        Assert.Equal("*m", alias.ToString());
        Assert.False(alias.IsScalar);
        Assert.False(alias.TryGetString(out _));

        NanoYamlValue[] flow = [.. root.GetProperty("flow").EnumerateArray()];
        Assert.Equal("f", flow[0].Anchor);
        Assert.Equal("!!str", flow[1].Tag);
        Assert.Equal(NanoYamlType.Alias, flow[2].Type);

        NanoYamlValue plain = root.GetProperty("plain");
        Assert.False(plain.HasAnchor || plain.HasTag);
        Assert.Null(plain.Anchor);
    }

    [Fact]
    public void AnchorStartAndTagStart_AreWhereTheDocumentWritesThem()
    {
        const string yaml = "a: &one !!str x\nb: !t &two\n  - y\nc: z\n";

        using var reader = new NanoYamlReader();
        NanoYamlValue root = Read(reader, yaml);

        NanoYamlValue a = root.GetProperty("a");
        Assert.Equal(yaml.IndexOf("&one", StringComparison.Ordinal), a.AnchorStart);
        Assert.Equal(yaml.IndexOf("!!str", StringComparison.Ordinal), a.TagStart);
        NanoYamlValue b = root.GetProperty("b");
        Assert.Equal(yaml.IndexOf("&two", StringComparison.Ordinal), b.AnchorStart);
        Assert.Equal(yaml.IndexOf("!t", StringComparison.Ordinal), b.TagStart);
        NanoYamlValue c = root.GetProperty("c");
        Assert.Equal(-1, c.AnchorStart);
        Assert.Equal(-1, c.TagStart);
        Assert.Equal(-1, default(NanoYamlValue).AnchorStart);
        Assert.Equal(-1, default(NanoYamlValue).TagStart);
    }

    // On the line of a mapping's first key they are the key's, and on a line of their own the mapping's.
    [Theory]
    [InlineData("&a key: v\n", """{&a "key": "v"}""")]
    [InlineData("&a 'it''s': v\n", """{&a "it's": "v"}""")]
    [InlineData("&a\nkey: v\n", """&a {"key": "v"}""")]
    [InlineData("k: &a\n  key: v\n", """{"k": &a {"key": "v"}}""")]
    [InlineData("- &a key: v\n  k2: &b w\n", """[{&a "key": "v", "k2": &b "w"}]""")]
    [InlineData("- !t \"q\": 1\n  r: 2\n", """[{!t "q": "1", "r": "2"}]""")]
    [InlineData("- - &a key: v\n", """[[{&a "key": "v"}]]""")]
    [InlineData("- &a\n  key: v\n", """[&a {"key": "v"}]""")]
    [InlineData("&a : v\n", """{&a "": "v"}""")]
    [InlineData("!!null : a\n", """{!!null "": "a"}""")]
    [InlineData("top:\n  &a : v\n  k: w\n", """{"top": {&a "": "v", "k": "w"}}""")]
    [InlineData(
        "- &b text\n- &c\n- &d [1]\n- &e \"s\"\n- &f |\n  lit\n",
        """[&b "text", &c "", &d ["1"], &e "s", &f "lit\n"]"""
    )]
    [InlineData("k: !<tag:x,2002:y> v\n", """{"k": !<tag:x,2002:y> "v"}""")]
    [InlineData("[&a\n  !t v, !t\n  &b w]\n", """[&a !t "v", &b !t "w"]""")]
    [InlineData("*a : v\n", """{*a: "v"}""")]
    [InlineData("- \"a b\": 1\n  'c': 2\n", """[{"a b": "1", "c": "2"}]""")]
    public void AnchorsAndTags_BelongToTheNodeTheyStandBefore(string yaml, string expected)
    {
        using var reader = new NanoYamlReader();
        var actual = new StringBuilder();
        Describe(Read(reader, yaml), actual);

        Assert.Equal(expected, actual.ToString());
    }

    [Theory]
    [InlineData("a: 1\nb: 2\na: 3\n", 3, 1, "Duplicate key 'a'.")]
    [InlineData("k0: 0\nk1: 1\nk2: 2\nk3: 3\nk4: 4\nk5: 5\nk6: 6\nk7: 7\nk8: 8\nk2: 9\n", 10, 1, "Duplicate key 'k2'.")]
    [InlineData("{ a: 1, a: 2 }", 1, 9, "Duplicate key 'a'.")]
    [InlineData("a: 1\n'a': 2\n", 2, 1, "Duplicate key 'a'.")]
    [InlineData("outer:\n  1: x\n  \"1\": y\n", 3, 3, "Duplicate key '1'.")]
    public void DuplicateKeys_AreAProblemUnlessAllowed(string yaml, int line, int column, string message)
    {
        using var strict = new NanoYamlReader();
        Assert.False(strict.TryRead(yaml, out _, out NanoReadError error));
        Assert.Equal(NanoReadErrorKind.DuplicateKey, error.Kind);
        Assert.Equal(message, error.Message);
        Assert.Equal(line, error.Line);
        Assert.Equal(column, error.Column);

        using var lenient = new NanoYamlReader(allowDuplicateKeys: true);
        Assert.True(lenient.TryRead(yaml, out _, out _));
    }

    [Fact]
    public void DuplicateKeys_AreFoundAmongManyKeysAndTheLastOneIsLookedUp()
    {
        string many = string.Concat(Enumerable.Range(0, 5000).Select(i => $"key{i}: {i}\n"));
        using var strict = new NanoYamlReader();
        Assert.Equal(5000, Read(strict, many).Count);

        Assert.False(strict.TryRead(many + "key4321: again\n", out _, out NanoReadError error));
        Assert.Equal(NanoReadErrorKind.DuplicateKey, error.Kind);
        Assert.Equal(5001, error.Line);

        using var lenient = new NanoYamlReader(allowDuplicateKeys: true);
        Assert.Equal("again", Read(lenient, many + "key4321: again\n").GetProperty("key4321").GetString());

        // Many keys that start alike are no slower to check.
        string alike = string.Concat(Enumerable.Range(0, 20000).Select(i => $"{new string('k', 40)}{i}: {i}\n"));
        Assert.Equal(20000, Read(strict, alike).Count);

        // Keys in different mappings, and keys that are not scalars, are not compared.
        Assert.Equal(3, Read(strict, "a: {a: 1}\nb: {a: 2}\nc: [{a: 3}, {a: 4}]\n").Count);
        Assert.Equal(2, Read(strict, "{[a]: 1, [a]: 2}").Count);
    }

    [Fact]
    public void Depth_IsLimited()
    {
        using var reader = new NanoYamlReader(maxDepth: 32);
        Assert.False(reader.TryRead("spec: " + new string('[', 200_000), out _, out NanoReadError error));
        Assert.Equal(NanoReadErrorKind.DepthExceeded, error.Kind);
        Assert.Equal("Nesting depth exceeds maximum of 32.", error.Message);
        Assert.Equal(1, error.Line);
        Assert.Equal(38, error.Column);

        Assert.False(reader.TryRead(string.Concat(Enumerable.Repeat("- ", 200_000)) + "x", out _, out error));
        Assert.Equal(NanoReadErrorKind.DepthExceeded, error.Kind);

        string block = string.Concat(Enumerable.Range(0, 32).Select(i => new string(' ', i) + "k:\n"));
        Assert.True(reader.TryRead(block, out _, out _));
        Assert.False(reader.TryRead(block + new string(' ', 32) + "k:\n", out _, out error));
        Assert.Equal(NanoReadErrorKind.DepthExceeded, error.Kind);
        Assert.Equal(33, error.Line);

        Assert.Throws<ArgumentOutOfRangeException>(() => new NanoYamlReader(maxDepth: 0));
    }

    [Theory]
    [InlineData("a:\n\tb: 1\n", 2, 1, "Tabs cannot be used for indentation.", NanoReadErrorKind.TabIndentation)]
    [InlineData("a: [1, 2\n", 1, 4, "Unterminated flow sequence.", NanoReadErrorKind.UnterminatedCollection)]
    [InlineData("a: { b: 1\n", 1, 4, "Unterminated flow mapping.", NanoReadErrorKind.UnterminatedCollection)]
    [InlineData(
        "a: \"unterminated\n",
        1,
        4,
        "Unterminated double-quoted scalar.",
        NanoReadErrorKind.UnterminatedString
    )]
    [InlineData("a: 'unterminated\n", 1, 4, "Unterminated single-quoted scalar.", NanoReadErrorKind.UnterminatedString)]
    [InlineData("a: \"\\q\"\n", 1, 6, "Unknown escape sequence '\\q'.", NanoReadErrorKind.InvalidEscape)]
    [InlineData("a: \"\\x4\"\n", 1, 8, "Invalid hex digit in escape sequence.", NanoReadErrorKind.InvalidEscape)]
    [InlineData("a: {} extra\n", 1, 7, "Unexpected trailing content 'e'.")]
    [InlineData("a: \"ok\" extra\n", 1, 9, "Unexpected trailing content 'e'.")]
    [InlineData("%YAML 1.2\n---\na: 1\n", 1, 1, "YAML directives are not supported.", NanoReadErrorKind.Unsupported)]
    [InlineData("? complex\n: key\n", 1, 1, "Explicit mapping keys are not supported.", NanoReadErrorKind.Unsupported)]
    [InlineData("a: &\n", 1, 4, "Anchor name cannot be empty.")]
    [InlineData("a: *\n", 1, 4, "Alias name cannot be empty.")]
    [InlineData("a: &x &y 1\n", 1, 7, "A node cannot have more than one anchor.")]
    [InlineData("a: &x *y\n", 1, 7, "Aliases cannot have anchors or tags.")]
    [InlineData(
        "a: b: c\n",
        1,
        4,
        "A mapping cannot start on the same line as its key.",
        NanoReadErrorKind.NeedsQuotes
    )]
    [InlineData(
        "a: \"b\": c\n",
        1,
        4,
        "A mapping cannot start on the same line as its key.",
        NanoReadErrorKind.NeedsQuotes
    )]
    [InlineData(
        "a: - b\n",
        1,
        4,
        "A block sequence cannot start on the same line as its key.",
        NanoReadErrorKind.NeedsQuotes
    )]
    [InlineData(
        "a:\n  b: - c\n",
        2,
        6,
        "A block sequence cannot start on the same line as its key.",
        NanoReadErrorKind.NeedsQuotes
    )]
    [InlineData("a: @b\n", 1, 4, "'@' is reserved and cannot start a plain scalar.", NanoReadErrorKind.NeedsQuotes)]
    [InlineData("@a: b\n", 1, 1, "'@' is reserved and cannot start a plain scalar.", NanoReadErrorKind.NeedsQuotes)]
    [InlineData("a: [`b]\n", 1, 5, "'`' is reserved and cannot start a plain scalar.", NanoReadErrorKind.NeedsQuotes)]
    [InlineData("a: 1\n  b: 2\n", 2, 3, "Unexpected indentation in mapping.", NanoReadErrorKind.Indentation)]
    [InlineData("a:\n  b: 1\n    c: 2\n", 3, 5, "Unexpected indentation in mapping.", NanoReadErrorKind.Indentation)]
    [InlineData("a: one\n  two: 3\n", 2, 3, "Unexpected indentation in mapping.", NanoReadErrorKind.Indentation)]
    [InlineData("- a\n  b: c\n", 2, 3, "Unexpected indentation in sequence.", NanoReadErrorKind.Indentation)]
    [InlineData("a:\n  - 1\n   - 2\n", 3, 4, "Unexpected indentation in sequence.", NanoReadErrorKind.Indentation)]
    [InlineData("a: 1\nb\n", 2, 2, "Expected ':' after mapping key.", NanoReadErrorKind.MissingColon)]
    [InlineData("a: |x\n  t\n", 1, 5, "Unexpected character 'x' in block scalar header.")]
    [InlineData(
        "a: 1\n...\nb\n---\n...\nc: [\n",
        6,
        4,
        "Unterminated flow sequence.",
        NanoReadErrorKind.UnterminatedCollection
    )]
    [InlineData("- a\nb: 1\n", 2, 1, "Unexpected content after document.")]
    [InlineData("a: b # comment\n  c\n", 2, 3, "Unexpected indentation in mapping.", NanoReadErrorKind.Indentation)]
    [InlineData(
        "a: 1\n[x]: 2\n",
        2,
        1,
        "A mapping or sequence as a mapping key is not supported.",
        NanoReadErrorKind.Unsupported
    )]
    [InlineData(
        "a: 1\n{x: y}: 2\n",
        2,
        1,
        "A mapping or sequence as a mapping key is not supported.",
        NanoReadErrorKind.Unsupported
    )]
    [InlineData("- ? a\n", 1, 3, "Explicit mapping keys are not supported.", NanoReadErrorKind.Unsupported)]
    [InlineData("{? a: b}", 1, 2, "Explicit mapping keys are not supported.", NanoReadErrorKind.Unsupported)]
    [InlineData("[? a, b]", 1, 2, "Explicit mapping keys are not supported.", NanoReadErrorKind.Unsupported)]
    [InlineData("a: ]\n", 1, 4, "']' cannot start a plain scalar.", NanoReadErrorKind.NeedsQuotes)]
    [InlineData("a: 1\n%b: 2\n", 2, 1, "'%' cannot start a plain scalar.", NanoReadErrorKind.NeedsQuotes)]
    [InlineData(
        "a: \"\\U00110000\"\n",
        1,
        6,
        "Invalid Unicode code point in escape sequence.",
        NanoReadErrorKind.InvalidEscape
    )]
    [InlineData(
        "a: \"b\\",
        1,
        7,
        "Unterminated escape sequence in double-quoted scalar.",
        NanoReadErrorKind.UnterminatedString
    )]
    [InlineData("a: !<x v\n", 1, 9, "Unterminated verbatim tag.")]
    [InlineData("a: !x !y 1\n", 1, 7, "A node cannot have more than one tag.")]
    [InlineData("a: |12\n  t\n", 1, 6, "Duplicate indentation indicator in block scalar header.")]
    [InlineData("&a *b\n", 1, 4, "Aliases cannot have anchors or tags.")]
    [InlineData("\"a\n  b\": 1\n", 1, 1, "A mapping key cannot span lines.")]
    [InlineData("k: 1\n'a\n  b': 2\n", 2, 1, "A mapping key cannot span lines.")]
    [InlineData("- \"a\n  b\": 1\n", 1, 3, "A mapping key cannot span lines.")]
    [InlineData("--- a: b\n", 1, 5, "A mapping cannot start on the line of the document marker.")]
    [InlineData("--- \"a\": b\n", 1, 5, "A mapping cannot start on the line of the document marker.")]
    [InlineData("--- &x a: b\n", 1, 8, "A mapping cannot start on the line of the document marker.")]
    [InlineData("--- - a\n", 1, 5, "A block sequence cannot start on the line of the document marker.")]
    [InlineData(
        "a: &x b: c\n",
        1,
        4,
        "A mapping cannot start on the same line as its key.",
        NanoReadErrorKind.NeedsQuotes
    )]
    [InlineData("- &a b: 1\n   c: 2\n", 2, 4, "Unexpected indentation in mapping.", NanoReadErrorKind.Indentation)]
    [InlineData(
        "k: >\n \n   \n text\n",
        4,
        1,
        "An empty line before a block scalar's text is indented more than the text."
    )]
    [InlineData("a: {x: 1 y: 2}\n", 1, 11, "Expected ',' or '}' in flow mapping.", NanoReadErrorKind.MissingSeparator)]
    [InlineData("a: [1, 2\nb: 1\n", 2, 2, "Expected ',' or ']' in flow sequence.", NanoReadErrorKind.MissingSeparator)]
    [InlineData("a: {\"x\" 1}\n", 1, 9, "Expected ':' in flow mapping.", NanoReadErrorKind.MissingColon)]
    [InlineData(
        "a: [&x",
        1,
        5,
        "Unexpected end of input in flow collection.",
        NanoReadErrorKind.UnterminatedCollection
    )]
    [InlineData("a: \"\\x4", 1, 6, "Incomplete hex escape sequence.", NanoReadErrorKind.InvalidEscape)]
    [InlineData("a: text\n\tmore\n", 2, 1, "Tabs cannot be used for indentation.", NanoReadErrorKind.TabIndentation)]
    [InlineData("a: 1\n? b\n", 2, 1, "Explicit mapping keys are not supported.", NanoReadErrorKind.Unsupported)]
    [InlineData("a: {", 1, 4, "Unterminated flow mapping.", NanoReadErrorKind.UnterminatedCollection)]
    [InlineData("a: 'x", 1, 4, "Unterminated single-quoted scalar.", NanoReadErrorKind.UnterminatedString)]
    [InlineData("a: \"x", 1, 4, "Unterminated double-quoted scalar.", NanoReadErrorKind.UnterminatedString)]
    public void InvalidYaml_GivesTheFirstProblem(string yaml, int line, int column, string message, object? kind = null)
    {
        using var reader = new NanoYamlReader();
        Assert.False(reader.TryRead(yaml, out NanoYamlValue root, out NanoReadError error));

        Assert.Equal(NanoYamlType.Undefined, root.Type);
        Assert.Equal(0, reader.DocumentCount);
        Assert.Equal(kind ?? NanoReadErrorKind.Syntax, error.Kind);
        Assert.Equal(message, error.Message);
        Assert.Equal(line, error.Line);
        Assert.Equal(column, error.Column);
    }

    [Theory]
    [InlineData("a: 1\nb: true\nc: null\nd: ~", """{"a":1,"b":true,"c":null,"d":null}""")]
    [InlineData("a: 0x10\nb: 0o10\nc: -5\nd: 0.5", """{"a":16,"b":8,"c":-5,"d":0.5}""")]
    [InlineData("a: yes\nb: no\nc: \"true\"\nd: '9'", """{"a":"yes","b":"no","c":"true","d":"9"}""")]
    [InlineData("a:\n  - 1\n  - b: [2, 3]\n    c: {}", """{"a":[1,{"b":[2,3],"c":{}}]}""")]
    [InlineData("a:\n- x\n- y", """{"a":["x","y"]}""")]
    [InlineData("text: first\n  second\n\n  third", """{"text":"first second\nthird"}""")]
    [InlineData("folded: >-\n  a\n  b\n\n  c", """{"folded":"a b\nc"}""")]
    [InlineData("lit: |2\n   indented\n  base", """{"lit":" indented\nbase"}""")]
    [InlineData("flow: { a: [1, { b: 'c''d' }], e: }", """{"flow":{"a":[1,{"b":"c'd"}],"e":null}}""")]
    [InlineData("url: http://a:80/b#c # comment", """{"url":"http://a:80/b#c"}""")]
    [InlineData("--- {a: 1}\n", """{"a":1}""")]
    [InlineData("--- &x\na: 1\n", """{"a":1}""")]
    [InlineData("---\na: 1\n", """{"a":1}""")]
    [InlineData("{\"json\": [1, 2.5, true, null, \"s\"], \"o\": {}}", """{"json":[1,2.5,true,null,"s"],"o":{}}""")]
    public void ValidYaml_ReadsAsTheSameDataInJson(string yaml, string expectedJson)
    {
        using var reader = new NanoYamlReader();
        JsonNode? actual = ToJsonNode(Read(reader, yaml));
        JsonNode? expected = JsonNode.Parse(expectedJson);

        Assert.True(JsonNode.DeepEquals(expected, actual), $"Expected {expectedJson}, got {actual?.ToJsonString()}");
    }

    [Fact]
    public void MissingProperties_AreUndefinedAndCanBeChained()
    {
        using var reader = new NanoYamlReader();
        NanoYamlValue root = Read(reader, "a: [1]\nb:\nc: {d: 1}\n");

        NanoYamlValue missing = root.GetProperty("missing");
        Assert.Equal(NanoYamlType.Undefined, missing.Type);
        Assert.Equal(default, missing);
        Assert.Equal(NanoYamlType.Undefined, missing.GetProperty("deeper").GetPropertyIgnoreCase("still").Type);
        Assert.Equal(NanoYamlType.Undefined, root.GetProperty("a").GetProperty("x").Type);
        Assert.Equal(NanoYamlType.Null, root.GetProperty("b").Type);
        Assert.True(
            root.GetPropertyIgnoreCase("C").GetPropertyIgnoreCase("D".AsSpan()).TryGetInt32(out int d) && d == 1
        );
        Assert.Equal(0, missing.Count);
        Assert.Empty(missing.EnumerateArray());
        Assert.Empty(missing.EnumerateObject());
        Assert.Empty(root.EnumerateArray());
        Assert.Empty(root.GetProperty("a").EnumerateObject());
        Assert.False(missing.IsScalar || missing.HasAnchor || missing.HasTag);
        Assert.False(missing.TryGetString(out _));
        Assert.Equal(string.Empty, missing.ToString());
        Assert.Throws<InvalidOperationException>(() => missing.Start);
    }

    [Fact]
    public void Values_StopWorkingWhenTheReaderReadsAgainOrIsDisposed()
    {
        var reader = new NanoYamlReader();
        NanoYamlValue first = Read(reader, "a: [1]\n");
        NanoYamlArrayEnumerator items = first.GetProperty("a").EnumerateArray();

        NanoYamlValue second = Read(reader, "a: [2]\n");
        Assert.Throws<InvalidOperationException>(() => first.Type);
        Assert.Throws<InvalidOperationException>(() => first.GetProperty("a"));
        Assert.Throws<InvalidOperationException>(() => items.MoveNext());
        Assert.NotEqual(first, second);
        Assert.True(second.GetProperty("a").EnumerateArray().First().TryGetInt32(out int two) && two == 2);

        // A failed read ends the earlier one as well.
        Assert.False(reader.TryRead("[", out _, out _));
        Assert.Throws<InvalidOperationException>(() => second.Type);

        NanoYamlValue third = Read(reader, "[]");
        reader.Dispose();
        reader.Dispose();
        Assert.Throws<ObjectDisposedException>(() => third.Type);
        Assert.Throws<ObjectDisposedException>(() => reader.TryRead("[]", out _, out _));
        Assert.Throws<ArgumentNullException>(() => new NanoYamlReader().TryRead(null!, out _, out _));
    }

    [Fact]
    public void EveryPrefixOfTheAppYamlFixtures_IsReadOrRefusedWithoutThrowing()
    {
        using var reader = new NanoYamlReader();
        foreach (string text in Fixtures())
        {
            for (int length = 0; length <= text.Length; length++)
            {
                AssertReadsOrRefuses(reader, text.Substring(0, length));
            }
        }
    }

    [Fact]
    public void MutatedDocuments_AreReadOrRefusedWithoutThrowing()
    {
        string[] seeds =
        [
            .. Fixtures(),
            Rich,
            "---\nplain multi\n  line scalar\n...\n--- # second\n- - nested\n  - seq\n- key: value\n  other: \"multi\n    line\\\n    quoted \\x41\"\n- 'single\n  quoted'\n",
        ];
        const string alphabet = " \t\n\r:-#[]{},'\"\\&*!|>?%@`.~abN01exu";
        var random = new Random(4242);
        using var reader = new NanoYamlReader();

        foreach (string seed in seeds)
        {
            for (int i = 0; i < 300; i++)
            {
                var chars = new List<char>(seed);
                int edits = random.Next(1, 4);
                for (int e = 0; e < edits; e++)
                {
                    int operation = random.Next(4);
                    if (operation == 0 && chars.Count > 0)
                    {
                        chars.RemoveAt(random.Next(chars.Count));
                    }
                    else if (operation == 1)
                    {
                        chars.Insert(random.Next(chars.Count + 1), alphabet[random.Next(alphabet.Length)]);
                    }
                    else if (operation == 2 && chars.Count > 0)
                    {
                        chars[random.Next(chars.Count)] = alphabet[random.Next(alphabet.Length)];
                    }
                    else if (chars.Count > 0)
                    {
                        int start = random.Next(chars.Count);
                        List<char> slice = chars.GetRange(start, Math.Min(random.Next(1, 12), chars.Count - start));
                        chars.InsertRange(random.Next(chars.Count + 1), slice);
                    }
                }

                AssertReadsOrRefuses(reader, new string([.. chars]));
            }
        }
    }

    [Fact]
    public void AnEnumeratorThatHasMoved_StillGivesAForeachEveryEntry()
    {
        using var reader = new NanoYamlReader();
        NanoYamlValue root = Read(reader, "a: [1, 2]\nb: 3\n");

        NanoYamlArrayEnumerator items = root.GetProperty("a").EnumerateArray();
        Assert.True(items.MoveNext());
        Assert.Equal(["1", "2"], items.Select(item => item.ToString()));
        Assert.Equal("1", items.Current.ToString());

        NanoYamlObjectEnumerator entries = root.EnumerateObject();
        Assert.True(entries.MoveNext());
        Assert.Equal(["a", "b"], entries.Select(entry => entry.Name));
        Assert.Equal("a", entries.Current.Name);
    }

    [Fact]
    public void ReadingAgainWithOneReader_AllocatesNothing()
    {
        using var reader = new NanoYamlReader();
        for (int i = 0; i < 10; i++)
        {
            ReadAndWalk(reader, Rich);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        int values = ReadAndWalk(reader, Rich);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(48, values);
        Assert.Equal(0, allocated);
    }

    // Every way a scalar has its text written to the reader's buffers, an anchor, a tag, and a mapping with enough
    // keys for the duplicate check to use its table.
    private const string Rich =
        "a: 1\nb:\n  - x\n  - y: [1, {k: v}, 'q''q', \"e\\n\\t\\x41\"]\n    z: |\n      lit\n       more\n\n      end\n"
        + "  - >-\n    folded\n    text\n\n    para\nc: &anchor {a: 1, b: *anchor}\nd: !!str 5\ne: plain\n  over lines\n"
        + "k1: v\nk2: v\nk3: v\nk4: v\nk5: v\nk6: v\nk7: v\nk8: v\nk9: v\nk10: v\n";

    private static NanoYamlValue Read(NanoYamlReader reader, string yaml)
    {
        Assert.True(reader.TryRead(yaml, out NanoYamlValue root, out NanoReadError error), error.ToString());
        Assert.Equal(NanoReadErrorKind.None, error.Kind);
        return root;
    }

    // Writes a value in flow style with every scalar quoted, and each anchor and tag before the node that has it.
    private static void Describe(NanoYamlValue value, StringBuilder text)
    {
        if (value.HasAnchor)
        {
            text.Append('&').Append(value.Anchor).Append(' ');
        }

        if (value.HasTag)
        {
            text.Append(value.Tag).Append(' ');
        }

        switch (value.Type)
        {
            case NanoYamlType.Mapping:
                text.Append('{');
                foreach (NanoYamlProperty entry in value.EnumerateObject())
                {
                    text.Append(text[^1] == '{' ? "" : ", ");
                    Describe(entry.Key, text);
                    text.Append(": ");
                    Describe(entry.Value, text);
                }

                text.Append('}');
                break;
            case NanoYamlType.Sequence:
                text.Append('[');
                foreach (NanoYamlValue item in value.EnumerateArray())
                {
                    text.Append(text[^1] == '[' ? "" : ", ");
                    Describe(item, text);
                }

                text.Append(']');
                break;
            case NanoYamlType.Alias:
                text.Append(value.RawSpan);
                break;
            default:
                string scalar = value.TryGetString(out string s) ? s : value.ToString();
                text.Append('"').Append(scalar.Replace("\n", "\\n", StringComparison.Ordinal)).Append('"');
                break;
        }
    }

    // No assertions in here, since they allocate.
    private static int ReadAndWalk(NanoYamlReader reader, string yaml)
    {
        if (!reader.TryRead(yaml, out NanoYamlValue root, out _))
        {
            return -1;
        }

        bool found = root.GetPropertyIgnoreCase("K10").StringEquals("v".AsSpan()) && root.GetProperty("c").HasAnchor;
        return found ? Walk(root) : -1;
    }

    private static int Walk(NanoYamlValue value)
    {
        int count = 1;
        switch (value.Type)
        {
            case NanoYamlType.Mapping:
                foreach (NanoYamlProperty entry in value.EnumerateObject())
                {
                    count += Walk(entry.Key) + Walk(entry.Value);
                }

                break;
            case NanoYamlType.Sequence:
                foreach (NanoYamlValue item in value.EnumerateArray())
                {
                    count += Walk(item);
                }

                break;
            default:
                // Reads the text and the typed values, which must not fail for any scalar or alias.
                ReadOnlySpan<char> text = value.Type == NanoYamlType.String ? value.GetStringSpan() : value.RawSpan;
                count += text.Length >= 0 ? 0 : 1;
                _ = value.TryGetInt64(out _) || value.TryGetDouble(out _) || value.TryGetBool(out _);
                break;
        }

        return count;
    }

    private static void AssertReadsOrRefuses(NanoYamlReader reader, string yaml)
    {
        if (reader.TryRead(yaml, out NanoYamlValue root, out NanoReadError error))
        {
            Assert.Equal(NanoReadErrorKind.None, error.Kind);
            Assert.Equal(reader.DocumentCount == 0, root.Type == NanoYamlType.Undefined);
            for (int i = 0; i < reader.DocumentCount; i++)
            {
                NanoYamlValue document = reader.GetDocument(i);
                Assert.InRange(document.Start, 0, yaml.Length);
                Assert.InRange(document.End, document.Start, yaml.Length);
                Walk(document);
                AssertScalarsAreTypedByTheirSource(document);
            }
        }
        else
        {
            Assert.NotEqual(NanoReadErrorKind.None, error.Kind);
            Assert.NotEmpty(error.Message);
            Assert.InRange(error.Index, 0, yaml.Length);
            Assert.InRange(error.Line, 1, int.MaxValue);
            Assert.InRange(error.Column, 1, int.MaxValue);
            Assert.Equal(0, reader.DocumentCount);
        }
    }

    // A scalar that is not a string has its source as its text, so the source alone gives its type.
    private static void AssertScalarsAreTypedByTheirSource(NanoYamlValue value)
    {
        foreach (NanoYamlProperty entry in value.EnumerateObject())
        {
            AssertScalarsAreTypedByTheirSource(entry.Key);
            AssertScalarsAreTypedByTheirSource(entry.Value);
        }

        foreach (NanoYamlValue item in value.EnumerateArray())
        {
            AssertScalarsAreTypedByTheirSource(item);
        }

        if (value.IsScalar && value.Type != NanoYamlType.String)
        {
            Assert.Equal(NanoYamlScalarStyle.Plain, value.ScalarStyle);
            Assert.Equal(value.Type, NanoYamlCoreSchema.Resolve(value.RawSpan));
        }
    }

    // The valid app.yaml files of the app contract, as they are, with a byte order mark kept.
    private static IEnumerable<string> Fixtures()
    {
        string directory = Path.Combine(AppContext.BaseDirectory, "AppContract", "app-yaml", "valid");
        string[] files = Directory.GetFiles(directory, "*.yaml");
        Assert.NotEmpty(files);
        return files.Select(file => Encoding.UTF8.GetString(File.ReadAllBytes(file)));
    }

    private static JsonNode? ToJsonNode(NanoYamlValue value)
    {
        switch (value.Type)
        {
            case NanoYamlType.Null:
                return null;
            case NanoYamlType.Boolean:
                return JsonValue.Create(value.GetBool());
            case NanoYamlType.Integer:
                Assert.True(value.TryGetInt64(out long whole));
                return JsonValue.Create(whole);
            case NanoYamlType.Float:
                return JsonValue.Create(value.GetNumber());
            case NanoYamlType.String:
                return JsonValue.Create(value.GetString());
            case NanoYamlType.Sequence:
                var array = new JsonArray();
                foreach (NanoYamlValue item in value.EnumerateArray())
                {
                    array.Add(ToJsonNode(item));
                }

                return array;
            case NanoYamlType.Mapping:
                var result = new JsonObject();
                foreach (NanoYamlProperty entry in value.EnumerateObject())
                {
                    result[entry.Name] = ToJsonNode(entry.Value);
                }

                return result;
            default:
                throw new InvalidOperationException($"Unexpected {value.Type}.");
        }
    }
}
