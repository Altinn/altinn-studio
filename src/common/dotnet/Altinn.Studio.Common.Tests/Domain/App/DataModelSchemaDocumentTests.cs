using System;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class DataModelSchemaDocumentTests
{
    private static FormsDataModelSchemaDocument Document(string text)
    {
        Assert.True(FormsDataModelSchemaDocument.TryParse(TextContent.From(text), out var document, out _));
        return document;
    }

    [Fact]
    public void AllowsNullOnScalarAndArrayTypesDirectly()
    {
        var document = Document(
            """
            {
              "properties": {
                "count": { "type": "integer" },
                "ratio": { "type": ["number"] },
                "already": { "type": ["number", "null"] }
              }
            }
            """
        );
        Assert.True(document.CanAllowNull("count"));
        Assert.True(document.CanAllowNull("ratio"));
        Assert.True(document.CanAllowNull("already"));

        var edit = document.Edit();
        Assert.True(new FormsDataModelSchemaWriter(edit).AllowNull(["count", "ratio", "already"]));

        var updated = Document(edit.ToContent().Value);
        Assert.True(updated.AcceptsNull(Find(updated, "count")));
        Assert.True(updated.AcceptsNull(Find(updated, "ratio")));
        Assert.True(updated.AcceptsNull(Find(updated, "already")));
        Assert.False(new FormsDataModelSchemaWriter(updated.Edit()).AllowNull(["count", "ratio", "already"]));
    }

    [Fact]
    public void WrapsEnumAndRefPropertiesInAnyOfAndSimplifiesSingletonTypeArray()
    {
        var document = Document(
            """
            {
              "properties": {
                "status": { "type": ["integer"], "enum": [1, 2] },
                "linked": { "$ref": "#/definitions/Amount" }
              },
              "definitions": {
                "Amount": { "type": "number" }
              }
            }
            """
        );

        var edit = document.Edit();
        Assert.True(new FormsDataModelSchemaWriter(edit).AllowNull(["status", "linked"]));

        var text = edit.ToContent().Value;
        var updated = Document(text);
        Assert.True(updated.AcceptsNull(Find(updated, "status")));
        Assert.True(updated.AcceptsNull(Find(updated, "linked")));
        Assert.Contains("\"type\": \"integer\"", text, StringComparison.Ordinal);
        Assert.Contains("\"anyOf\"", text, StringComparison.Ordinal);
        Assert.False(new FormsDataModelSchemaWriter(updated.Edit()).AllowNull(["status", "linked"]));
    }

    [Fact]
    public void InlinesOnlyTheTargetedUseOfASharedDefinition()
    {
        var document = Document(
            """
            {
              "properties": {
                "first": { "$ref": "#/definitions/Row" },
                "second": { "$ref": "#/definitions/Row" }
              },
              "definitions": {
                "Row": {
                  "type": "object",
                  "properties": {
                    "a": { "type": "number" },
                    "b": { "type": "integer" }
                  }
                }
              }
            }
            """
        );

        var edit = document.Edit();
        Assert.True(new FormsDataModelSchemaWriter(edit).AllowNull(["first.a", "first.b"]));

        var updated = Document(edit.ToContent().Value);
        Assert.True(updated.AcceptsNull(Find(updated, "first.a")));
        Assert.True(updated.AcceptsNull(Find(updated, "first.b")));
        Assert.False(updated.AcceptsNull(Find(updated, "second.a")));
        Assert.False(updated.AcceptsNull(Find(updated, "second.b")));
    }

    [Fact]
    public void HandlesRepeatingItemsThroughSharedRefAndStripsRowIndices()
    {
        var document = Document(
            """
            {
              "properties": {
                "rows": { "type": "array", "items": { "$ref": "#/definitions/Row" } }
              },
              "definitions": {
                "Row": {
                  "type": "object",
                  "properties": {
                    "total": { "type": "number" }
                  }
                }
              }
            }
            """
        );

        var edit = document.Edit();
        Assert.True(new FormsDataModelSchemaWriter(edit).AllowNull(["rows[0].total", "rows[1].total"]));

        var updated = Document(edit.ToContent().Value);
        Assert.True(updated.AcceptsNull(Find(updated, "rows.total")));
        Assert.False(new FormsDataModelSchemaWriter(updated.Edit()).AllowNull(["rows.total"]));
    }

    [Fact]
    public void RejectsMissingCyclicOrSiblingRefAncestorsAndDuplicateKeys()
    {
        var sibling = Document(
            """
            {
              "properties": {
                "parent": { "$ref": "#/definitions/Parent", "title": "P" }
              },
              "definitions": {
                "Parent": { "properties": { "x": { "type": "number" } } }
              }
            }
            """
        );
        var cyclic = Document(
            """
            {
              "properties": { "a": { "$ref": "#/definitions/Loop" } },
              "definitions": { "Loop": { "$ref": "#/definitions/Loop" } }
            }
            """
        );
        var duplicate = Document("""{"properties":{"a":{"type":"number"},"a":{"type":"string"}}}""");

        Assert.False(sibling.CanAllowNull("parent.x"));
        Assert.False(cyclic.CanAllowNull("a"));
        Assert.False(duplicate.CanAllowNull("a"));
    }

    private static Altinn.Studio.Common.Serialization.NanoJsonValue Find(
        FormsDataModelSchemaDocument document,
        string field
    )
    {
        Assert.True(document.TryFindProperty(field, out var property, out _, out _, out _));
        return property;
    }
}
