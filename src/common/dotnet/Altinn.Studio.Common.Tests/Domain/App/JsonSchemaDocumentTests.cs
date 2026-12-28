using System;
using System.Text;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class JsonSchemaDocumentTests
{
    [Fact]
    public void ReadsAndRewritesOnlyTheRootSchemaPreservingCommentsSpacingAndBom()
    {
        const string before =
            "\uFEFF{\n"
            + "  // A comment\n"
            + "  \"data\": {\n"
            + "    \"$schema\": \"https://altinncdn.no/schemas/json/layout/layout.schema.v1.json\",\n"
            + "    \"layout\": [],\n"
            + "  },\n"
            + "  \"$schema\" :  \"https://altinncdn.no/schemas/json/layout/layout.schema.v1.json\"\n"
            + "}";
        const string target = "https://altinn.studio/designer/app-dist/9.0.0/schemas/json/layout/layout.schema.v1.json";

        byte[] bytes = Encoding.UTF8.GetBytes(before);
        Assert.True(JsonSchemaDocument.MentionsSchemaPath(bytes));
        Assert.True(JsonSchemaDocument.TryParse(bytes, out var document, out _));
        Assert.Equal("https://altinncdn.no/schemas/json/layout/layout.schema.v1.json", document.Schema);

        var edit = document.Edit();
        Assert.True(new JsonSchemaWriter(edit).SetSchema(target));
        Assert.Equal(
            "\uFEFF{\n"
                + "  // A comment\n"
                + "  \"data\": {\n"
                + "    \"$schema\": \"https://altinncdn.no/schemas/json/layout/layout.schema.v1.json\",\n"
                + "    \"layout\": [],\n"
                + "  },\n"
                + "  \"$schema\" :  \""
                + target
                + "\"\n"
                + "}",
            Encoding.UTF8.GetString(edit.ToContent().Encode())
        );
    }

    [Theory]
    [InlineData("""{}""", null)]
    [InlineData("""{"$SCHEMA":"https://example.com/a"}""", null)]
    [InlineData("""{"$schema":123}""", null)]
    [InlineData("""{"nested":{"$schema":"https://example.com/a"}}""", null)]
    [InlineData("""{"$schema":"https://example.com/a"}""", "https://example.com/a")]
    public void ReadsOnlyExactCaseRootStringSchema(string json, string? expected)
    {
        Assert.True(JsonSchemaDocument.TryParse(TextContent.From(json).Encode(), out var document, out _));
        Assert.Equal(expected, document.Schema);

        if (expected is null)
        {
            var edit = document.Edit();
            Assert.False(new JsonSchemaWriter(edit).SetSchema("https://example.com/b"));
            Assert.Same(document.Content, edit.ToContent());
        }
    }

    [Fact]
    public void ReportsErrorForNonObjectInvalidJsonAndInvalidUtf8()
    {
        Assert.False(JsonSchemaDocument.TryParse("[]"u8, out _, out var notObject));
        Assert.IsType<AppFileError.NotAnObject>(notObject);

        Assert.False(JsonSchemaDocument.TryParse("{ \"$schema\" \"x\" }"u8, out _, out var notJson));
        Assert.Equal(1, Assert.IsType<AppFileError.NotJson>(notJson).Position.Line);

        Assert.False(JsonSchemaDocument.TryParse([0xFF, 0xFE], out _, out var notUtf8));
        Assert.IsType<AppFileError.NotUtf8>(notUtf8);

        Assert.False(JsonSchemaDocument.MentionsSchemaPath("""{"a":1}"""u8));
    }

    [Fact]
    public void SettingTheSameSchemaChangesNothing()
    {
        const string json = """{ "$schema": "https://example.com/a" }""";
        Assert.True(JsonSchemaDocument.TryParse(TextContent.From(json).Encode(), out var document, out _));
        var edit = document.Edit();
        Assert.True(new JsonSchemaWriter(edit).SetSchema("https://example.com/a"));
        Assert.Same(document.Content, edit.ToContent());
    }
}
