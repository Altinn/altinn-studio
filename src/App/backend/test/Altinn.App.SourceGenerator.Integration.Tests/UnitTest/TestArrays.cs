using System;
using System.Text.Json;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.SourceGenerator.Integration.Tests.Models;
using Xunit;

namespace Altinn.App.SourceGenerator.Integration.Tests.UnitTest;

/// <summary>
/// Arrays are lists in both wrappers. Every case runs on the generated and the reflection wrapper, which must agree.
/// </summary>
public class TestArrays
{
    private static readonly Guid _rowId = Guid.Parse("8b3a6b0e-6a7e-4c0e-9f4e-2f1c8f0e6d11");

    private static WithArrays CreateModel() =>
        new()
        {
            Note = "note",
            Tags = ["a", "b", "c"],
            Numbers = [1, 2, 3],
            OptionalNumbers = [1, null, 3],
            Attachment = [1, 2],
            Choices = [ArrayChoice.Second, ArrayChoice.First],
            OptionalChoices = [null, ArrayChoice.Second],
            ChoiceList = [ArrayChoice.Second],
            Rows =
            [
                new()
                {
                    AltinnRowId = _rowId,
                    Name = "first",
                    Amount = 1.5m,
                    Address = new() { Street = "street", PostalCode = 1234 },
                    Tags = ["x", "y"],
                    PreviousAddresses = [new() { Street = "old street" }, new() { Street = "older street" }],
                },
                null,
                new() { Name = "third" },
            ],
        };

    private static IFormDataWrapper Generated(WithArrays model) =>
        new Altinn_App_SourceGenerator_Integration_Tests_Models_WithArraysFormDataWrapper(model, null!);

    private static IFormDataWrapper Reflection(WithArrays model) => new ReflectionFormDataWrapper(model, null!);

    [Fact]
    public void Factory_GivesTheGeneratedWrapper()
    {
        Assert.IsType<Altinn_App_SourceGenerator_Integration_Tests_Models_WithArraysFormDataWrapper>(
            FormDataWrapperFactory.Create(new WithArrays(), null!, null)
        );
    }

    [Theory]
    [InlineData("Note")]
    [InlineData("tags")]
    [InlineData("tags[1]")]
    [InlineData("tags[3]")]
    [InlineData("Numbers[2]")]
    [InlineData("OptionalNumbers[1]")]
    [InlineData("Attachment")]
    [InlineData("Attachment[0]")]
    [InlineData("Attachment.Length")]
    [InlineData("Choices[0]")]
    [InlineData("OptionalChoices[1]")]
    [InlineData("ChoiceList[0]")]
    [InlineData("rows")]
    [InlineData("rows[0]")]
    [InlineData("rows[0].Name")]
    [InlineData("rows[0].Amount")]
    [InlineData("rows[0].Address.Street")]
    [InlineData("rows[0].Tags[1]")]
    [InlineData("rows[0].previous-addresses[1].Street")]
    [InlineData("rows[1]")]
    [InlineData("rows[1].Name")]
    [InlineData("rows[2].Address.Street")]
    [InlineData("rows[2].Tags[0]")]
    [InlineData("rows[9].Name")]
    public void Get(string path)
    {
        var generated = Generated(CreateModel()).Get(path);
        var reflection = Reflection(CreateModel()).Get(path);

        Assert.Equal(JsonSerializer.Serialize(reflection), JsonSerializer.Serialize(generated));
    }

    [Theory]
    [InlineData("tags[1]", "\"new\"", true)]
    [InlineData("tags[3]", "\"new\"", false)] // after the last row - use AddRow to append
    [InlineData("tags", """["d","e"]""", true)]
    [InlineData("tags", "null", true)]
    [InlineData("Numbers[0]", "7", true)]
    [InlineData("Numbers[0]", "\"8\"", true)]
    [InlineData("Numbers[0]", "\"text\"", false)]
    [InlineData("OptionalNumbers[0]", "null", true)]
    [InlineData("rows", """[{"Name":"only"}]""", true)]
    [InlineData("rows[0]", """{"Name":"replaced"}""", true)]
    [InlineData("rows[1]", """{"Name":"was null"}""", true)]
    [InlineData("rows[0].Name", "\"renamed\"", true)]
    [InlineData("rows[0].Amount", "2.5", true)]
    [InlineData("rows[0].Address.Street", "\"new street\"", true)]
    [InlineData("rows[2].Address.Street", "\"created\"", true)] // the object on the way is created
    [InlineData("rows[0].Tags[0]", "\"z\"", true)]
    [InlineData("rows[0].previous-addresses[1].PostalCode", "5000", true)]
    [InlineData("rows[1].Name", "\"x\"", false)] // null row on the way
    [InlineData("rows[9].Name", "\"x\"", false)]
    [InlineData("rows[2].Tags[0]", "\"x\"", false)] // a null array is not created, as the index is not in it
    [InlineData("Attachment[0]", "1", false)] // a byte[] is a value
    [InlineData("Attachment.Length", "5", false)]
    public void Set(string path, string json, bool expected)
    {
        var generatedModel = CreateModel();
        var reflectionModel = CreateModel();

        Assert.Equal(expected, Generated(generatedModel).Set(path, ExpressionValue.FromJsonString(json)));
        Assert.Equal(expected, Reflection(reflectionModel).Set(path, ExpressionValue.FromJsonString(json)));

        Assert.Equal(JsonSerializer.Serialize(reflectionModel), JsonSerializer.Serialize(generatedModel));
    }

    [Theory]
    [InlineData("tags[0]")]
    [InlineData("rows[0].Name")]
    public void Set_InAModelWithoutArrays_ReturnsFalse(string path)
    {
        var generatedModel = new WithArrays();
        var reflectionModel = new WithArrays();

        Assert.False(Generated(generatedModel).Set(path, ExpressionValue.FromJsonString("\"x\"")));
        Assert.False(Reflection(reflectionModel).Set(path, ExpressionValue.FromJsonString("\"x\"")));

        Assert.Equal(JsonSerializer.Serialize(reflectionModel), JsonSerializer.Serialize(generatedModel));
    }

    [Theory]
    [InlineData("tags", "\"d\"")]
    [InlineData("tags", "null")]
    [InlineData("Numbers", "4")]
    [InlineData("Numbers", "\"5\"")]
    [InlineData("OptionalNumbers", "null")]
    [InlineData("rows", """{"Name":"appended"}""")]
    [InlineData("rows", "null")]
    [InlineData("rows[0].Tags", "\"z\"")]
    [InlineData("rows[2].Tags", "\"z\"")] // the null array is created
    [InlineData("rows[0].previous-addresses", """{"Street":"appended"}""")]
    [InlineData("rows[2].previous-addresses", """{"Street":"first"}""")]
    public void AddRow(string path, string json)
    {
        var generatedModel = CreateModel();
        var reflectionModel = CreateModel();
        var generatedBefore = Generated(generatedModel).Get(path);

        Assert.True(Generated(generatedModel).AddRow(path, ExpressionValue.FromJsonString(json)));
        Assert.True(Reflection(reflectionModel).AddRow(path, ExpressionValue.FromJsonString(json)));

        Assert.Equal(JsonSerializer.Serialize(reflectionModel), JsonSerializer.Serialize(generatedModel));
        var before = Assert.IsType<Array>(generatedBefore ?? Array.Empty<object>(), exactMatch: false);
        var after = Assert.IsType<Array>(Generated(generatedModel).Get(path), exactMatch: false);
        Assert.Equal(before.Length + 1, after.Length);
    }

    [Fact]
    public void AddRow_CreatesTheArray()
    {
        var generatedModel = new WithArrays();
        var reflectionModel = new WithArrays();

        Assert.True(Generated(generatedModel).AddRow("rows", ExpressionValue.FromJsonString("""{"Name":"first"}""")));
        Assert.True(Reflection(reflectionModel).AddRow("rows", ExpressionValue.FromJsonString("""{"Name":"first"}""")));

        Assert.Equal("first", Assert.Single(generatedModel.Rows!)!.Name);
        Assert.Equal(JsonSerializer.Serialize(reflectionModel), JsonSerializer.Serialize(generatedModel));
    }

    [Theory]
    [InlineData("tags[0]", "\"x\"")] // a row, not a list
    [InlineData("Numbers", "null")] // null into a value type
    [InlineData("Numbers", "\"text\"")] // wrong kind of value
    [InlineData("rows", "\"text\"")] // wrong kind of value
    [InlineData("rows[1].Tags", "\"x\"")] // null row on the way
    [InlineData("Attachment", "1")] // a value, not a list
    public void AddRow_InvalidPathsAndValues(string path, string json)
    {
        var generatedModel = CreateModel();
        var reflectionModel = CreateModel();

        Assert.False(Generated(generatedModel).AddRow(path, ExpressionValue.FromJsonString(json)));
        Assert.False(Reflection(reflectionModel).AddRow(path, ExpressionValue.FromJsonString(json)));

        Assert.Equal(JsonSerializer.Serialize(reflectionModel), JsonSerializer.Serialize(generatedModel));
        Assert.Equal(JsonSerializer.Serialize(CreateModel()), JsonSerializer.Serialize(generatedModel));
    }

    [Theory]
    [InlineData("tags")]
    [InlineData("tags[0]")]
    [InlineData("tags[2]")]
    [InlineData("tags[3]")]
    [InlineData("Numbers")]
    [InlineData("Numbers[1]")]
    [InlineData("OptionalNumbers[1]")]
    [InlineData("Attachment")]
    [InlineData("Attachment[0]")]
    [InlineData("rows[0]")]
    [InlineData("rows[1]")]
    [InlineData("rows[2]")]
    [InlineData("rows[3]")]
    [InlineData("rows[0].Name")]
    [InlineData("rows[0].Address")]
    [InlineData("rows[0].Address.Street")]
    [InlineData("rows[0].Tags[1]")]
    [InlineData("rows[0].previous-addresses[0]")]
    [InlineData("rows[0].previous-addresses[1].Street")]
    [InlineData("rows[1].Name")]
    [InlineData("rows[2].Tags[0]")]
    public void RemoveField(string path)
    {
        var generatedModel = CreateModel();
        var reflectionModel = CreateModel();

        Generated(generatedModel).RemoveField(path);
        Reflection(reflectionModel).RemoveField(path);

        Assert.Equal(JsonSerializer.Serialize(reflectionModel), JsonSerializer.Serialize(generatedModel));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RemoveField_RemovesTheRow(bool reflection)
    {
        var model = CreateModel();
        var wrapper = reflection ? Reflection(model) : Generated(model);
        var rows = model.Rows;

        wrapper.RemoveField("tags[1]");
        wrapper.RemoveField("rows[1]");

        Assert.Equal(["a", "c"], model.Tags!);
        Assert.Equal(2, model.Rows!.Length);
        Assert.Equal("first", model.Rows[0]!.Name);
        Assert.Equal("third", model.Rows[1]!.Name);
        // The array that was in the model before is unchanged
        Assert.Null(rows![1]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Copy_SharesNoArrayWithTheOriginal(bool reflection)
    {
        var model = CreateModel();
        var wrapper = reflection ? Reflection(model) : Generated(model);

        var copy = wrapper.Copy().BackingData<WithArrays>();

        Assert.Equal(JsonSerializer.Serialize(model), JsonSerializer.Serialize(copy));
        Assert.NotSame(model.Tags, copy.Tags);
        Assert.NotSame(model.Numbers, copy.Numbers);
        Assert.NotSame(model.OptionalNumbers, copy.OptionalNumbers);
        Assert.NotSame(model.Attachment, copy.Attachment);
        Assert.NotSame(model.Rows, copy.Rows);
        Assert.NotSame(model.Rows![0], copy.Rows![0]);
        Assert.Null(copy.Rows[1]);
        Assert.NotSame(model.Rows[0]!.Address, copy.Rows[0]!.Address);
        Assert.NotSame(model.Rows[0]!.Tags, copy.Rows[0]!.Tags);
        Assert.NotSame(model.Rows[0]!.PreviousAddresses, copy.Rows[0]!.PreviousAddresses);
        Assert.NotSame(model.Rows[0]!.PreviousAddresses![0], copy.Rows[0]!.PreviousAddresses![0]);

        // A change to the copy leaves the original as it was
        Assert.True(wrapper.Copy().Set("tags[0]", ExpressionValue.FromJsonString("\"changed\"")));
        Assert.Equal("a", model.Tags![0]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AltinnRowIds(bool reflection)
    {
        var model = CreateModel();
        var wrapper = reflection ? Reflection(model) : Generated(model);

        wrapper.InitializeAltinnRowIds();

        Assert.Equal(_rowId, model.Rows![0]!.AltinnRowId);
        Assert.NotEqual(Guid.Empty, model.Rows[2]!.AltinnRowId);

        wrapper.RemoveAltinnRowIds();

        Assert.Equal(Guid.Empty, model.Rows[0]!.AltinnRowId);
        Assert.Equal(Guid.Empty, model.Rows[2]!.AltinnRowId);
    }

    [Theory]
    [InlineData("rows", new[] { 1 }, "rows[1]")]
    [InlineData("rows.Name", new[] { 1 }, "rows[1].Name")]
    [InlineData("rows.Tags", new[] { 0, 2 }, "rows[0].Tags[2]")]
    [InlineData("rows.previous-addresses.Street", new[] { 0, 1 }, "rows[0].previous-addresses[1].Street")]
    [InlineData("rows[2].Tags", new[] { 0, 1 }, "rows[2].Tags")]
    [InlineData("tags", new[] { 3 }, "tags[3]")]
    [InlineData("Attachment", new[] { 3 }, "Attachment")]
    [InlineData("Attachment[0]", new int[0], null)] // a byte[] is one value, so the path can't go past it
    [InlineData("Attachment.Length", new int[0], null)]
    [InlineData("tags[0].Length", new int[0], null)]
    [InlineData("rows[0].Name.Length", new int[0], null)]
    [InlineData("rows.Name", new int[0], null)]
    public void AddIndexToPath(string path, int[] indexes, string? expected)
    {
        Assert.Equal(expected, Generated(CreateModel()).AddIndexToPath(path, indexes));
        Assert.Equal(expected, Reflection(CreateModel()).AddIndexToPath(path, indexes));
    }
}
