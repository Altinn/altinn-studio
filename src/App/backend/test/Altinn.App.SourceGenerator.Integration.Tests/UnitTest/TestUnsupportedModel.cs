using System;
using System.Text.Json;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.SourceGenerator.Integration.Tests.Models;
using Xunit;

namespace Altinn.App.SourceGenerator.Integration.Tests.UnitTest;

/// <summary>
/// WithJaggedArray has properties that the generated wrapper does not support (ALTINNAPP0003). It still gets a
/// generated wrapper, where paths into them throw, and paths to the other properties work as in the reflection wrapper.
/// </summary>
public class TestUnsupportedModel
{
    private static readonly Guid _rowId = Guid.Parse("0c7f5d2e-3b1a-4e8f-9a6d-5b2c1e0f4a33");

    private static WithJaggedArray CreateModel()
    {
        var model = new WithJaggedArray
        {
            Note = "note",
            Rows = [new() { AltinnRowId = _rowId, Value = "first" }, new() { Value = "second", Tags = ["es"] }],
            Matrix =
            [
                ["a", "b"],
                ["c"],
            ],
            Grid =
            [
                [new() { Value = "grid", Tags = ["fi"] }, null!],
                [],
            ],
            CellMatrix =
            [
                [new() { Value = "cell" }],
            ],
            Fixed = new() { Value = "fixed", Tags = ["es", "fi"] },
        };
        model.SetHidden([new() { Value = "hidden", Tags = ["fi"] }]);
        return model;
    }

    private static IFormDataWrapper Generated(WithJaggedArray model) =>
        new Altinn_App_SourceGenerator_Integration_Tests_Models_WithJaggedArrayFormDataWrapper(model, null!);

    private static IFormDataWrapper Reflection(WithJaggedArray model) => new ReflectionFormDataWrapper(model, null!);

    [Fact]
    public void Factory_GivesTheGeneratedWrapper()
    {
        Assert.IsType<Altinn_App_SourceGenerator_Integration_Tests_Models_WithJaggedArrayFormDataWrapper>(
            FormDataWrapperFactory.Create(CreateModel(), null!, null)
        );
    }

    [Theory]
    [InlineData("Note")]
    [InlineData("rows")]
    [InlineData("rows[1]")]
    [InlineData("rows[1].Value")]
    [InlineData("rows[1].Tags[0]")]
    [InlineData("rows[2].Value")]
    [InlineData("Unknown")]
    public void Get_SupportedPaths(string path)
    {
        var generated = Generated(CreateModel()).Get(path);
        var reflection = Reflection(CreateModel()).Get(path);

        Assert.Equal(JsonSerializer.Serialize(reflection), JsonSerializer.Serialize(generated));
    }

    [Theory]
    [InlineData("Note", "\"changed\"")]
    [InlineData("rows[0].Value", "\"changed\"")]
    [InlineData("rows[1]", """{"Value":"replaced"}""")]
    [InlineData("rows", "null")]
    public void Set_SupportedPaths(string path, string json)
    {
        var generatedModel = CreateModel();
        var reflectionModel = CreateModel();

        Assert.True(Generated(generatedModel).Set(path, ExpressionValue.FromJsonString(json)));
        Assert.True(Reflection(reflectionModel).Set(path, ExpressionValue.FromJsonString(json)));

        Assert.Equal(JsonSerializer.Serialize(reflectionModel), JsonSerializer.Serialize(generatedModel));
    }

    [Theory]
    [InlineData("Note")]
    [InlineData("rows[0]")]
    [InlineData("rows[1].Tags")]
    public void RemoveField_SupportedPaths(string path)
    {
        var generatedModel = CreateModel();
        var reflectionModel = CreateModel();

        Generated(generatedModel).RemoveField(path);
        Reflection(reflectionModel).RemoveField(path);

        Assert.Equal(JsonSerializer.Serialize(reflectionModel), JsonSerializer.Serialize(generatedModel));
    }

    [Theory]
    [InlineData("rows", """{"Value":"appended"}""")]
    [InlineData("rows[1].Tags", "\"es\"")]
    public void AddRow_SupportedPaths(string path, string json)
    {
        var generatedModel = CreateModel();
        var reflectionModel = CreateModel();

        Assert.True(Generated(generatedModel).AddRow(path, ExpressionValue.FromJsonString(json)));
        Assert.True(Reflection(reflectionModel).AddRow(path, ExpressionValue.FromJsonString(json)));

        Assert.Equal(JsonSerializer.Serialize(reflectionModel), JsonSerializer.Serialize(generatedModel));
    }

    [Theory]
    [InlineData("rows.Value", new[] { 1 }, "rows[1].Value")]
    [InlineData("rows.Tags", new[] { 1, 0 }, "rows[1].Tags[0]")]
    [InlineData("Note", new int[0], "Note")]
    public void AddIndexToPath_SupportedPaths(string path, int[] indexes, string expected)
    {
        Assert.Equal(expected, Generated(CreateModel()).AddIndexToPath(path, indexes));
        Assert.Equal(expected, Reflection(CreateModel()).AddIndexToPath(path, indexes));
    }

    public static TheoryData<string, string> NotSupportedPaths =>
        new()
        {
            { "Matrix", "Matrix" },
            { "Matrix[0]", "Matrix" },
            { "grid", "Grid" },
            { "grid[0]", "Grid" },
            { "grid[0].Value", "Grid" },
            { "CellMatrix[0].Value", "CellMatrix" },
            { "Fixed", "Fixed" },
            { "Fixed.Value", "Fixed" },
            { "Hidden", "Hidden" },
            { "Hidden[0].Tags", "Hidden" },
        };

    [Theory]
    [MemberData(nameof(NotSupportedPaths))]
    public void EveryOperation_ThrowsForAPathIntoAPropertyThatIsNotSupported(string path, string property)
    {
        var model = CreateModel();
        var before = JsonSerializer.Serialize(model);
        var wrapper = Generated(model);
        var value = ExpressionValue.FromJsonString("\"es\"");

        AssertNotSupported(() => wrapper.Get(path));
        AssertNotSupported(() => wrapper.Set(path, value));
        AssertNotSupported(() => wrapper.RemoveField(path));
        AssertNotSupported(() => wrapper.AddRow(path, value));
        AssertNotSupported(() => wrapper.AddIndexToPath(path, [0, 0]));
        Assert.Equal(before, JsonSerializer.Serialize(model));

        void AssertNotSupported(Action action)
        {
            var exception = Assert.Throws<NotSupportedException>(action);
            Assert.Contains($"{typeof(WithJaggedArray).FullName}.{property} ", exception.Message);
            Assert.Contains("ALTINNAPP0003", exception.Message);
        }
    }

    [Fact]
    public void Copy_KeepsTheDataOfPropertiesThatAreNotSupported_AndSharesNoObjectWithTheOriginal()
    {
        var model = CreateModel();

        var copy = Generated(model).Copy().BackingData<WithJaggedArray>();

        Assert.Equal(JsonSerializer.Serialize(model), JsonSerializer.Serialize(copy));
        Assert.Equal(
            JsonSerializer.Serialize(Reflection(model).Copy().BackingData<WithJaggedArray>()),
            JsonSerializer.Serialize(copy)
        );

        Assert.NotSame(model.Matrix, copy.Matrix);
        Assert.NotSame(model.Matrix![0], copy.Matrix![0]);
        Assert.NotSame(model.Grid, copy.Grid);
        Assert.NotSame(model.Grid![0], copy.Grid![0]);
        Assert.NotSame(model.Grid[0][0], copy.Grid[0][0]);
        Assert.NotSame(model.Grid[0][0].Tags, copy.Grid[0][0].Tags);
        Assert.Null(copy.Grid[0][1]);
        Assert.NotSame(model.CellMatrix, copy.CellMatrix);
        Assert.NotSame(model.CellMatrix![0], copy.CellMatrix![0]);
        Assert.NotSame(model.CellMatrix[0][0], copy.CellMatrix[0][0]);
        Assert.NotSame(model.Fixed, copy.Fixed);
        Assert.NotSame(model.Fixed!.Tags, copy.Fixed!.Tags);
        Assert.NotSame(model.Hidden, copy.Hidden);
        Assert.NotSame(model.Hidden![0], copy.Hidden![0]);
        Assert.NotSame(model.Hidden[0].Tags, copy.Hidden[0].Tags);
        Assert.NotSame(model.Rows, copy.Rows);
        Assert.NotSame(model.Rows![0], copy.Rows![0]);

        // A change to the copy leaves the original as it was
        copy.Matrix[0][0] = "changed";
        copy.Grid[0][0].Value = "changed";
        copy.Hidden[0].Tags!.Add("changed");
        Assert.Equal(JsonSerializer.Serialize(CreateModel()), JsonSerializer.Serialize(model));
    }

    [Fact]
    public void Copy_OfNullProperties()
    {
        var copy = Generated(new WithJaggedArray()).Copy().BackingData<WithJaggedArray>();

        Assert.Equal(JsonSerializer.Serialize(new WithJaggedArray()), JsonSerializer.Serialize(copy));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AltinnRowIds_InPropertiesThatAreNotSupported_AreSetAsInTheReflectionWrapper(bool reflection)
    {
        var model = CreateModel();
        var wrapper = reflection ? Reflection(model) : Generated(model);

        wrapper.InitializeAltinnRowIds();

        Assert.Equal(_rowId, model.Rows![0].AltinnRowId);
        Assert.NotEqual(Guid.Empty, model.Rows[1].AltinnRowId);
        Assert.NotEqual(Guid.Empty, model.Fixed!.AltinnRowId);
        Assert.NotEqual(Guid.Empty, model.Hidden![0].AltinnRowId);
        // ObjectUtils does not go into a list in a list
        Assert.Equal(Guid.Empty, model.Grid![0][0].AltinnRowId);
        Assert.Equal(Guid.Empty, model.CellMatrix![0][0].AltinnRowId);

        wrapper.RemoveAltinnRowIds();

        Assert.Equal(Guid.Empty, model.Rows[0].AltinnRowId);
        Assert.Equal(Guid.Empty, model.Rows[1].AltinnRowId);
        Assert.Equal(Guid.Empty, model.Fixed.AltinnRowId);
        Assert.Equal(Guid.Empty, model.Hidden[0].AltinnRowId);
    }

    [Fact]
    public void Create_StillGivesTheGeneratedWrapperForTheOtherModels()
    {
        Assert.IsType<Altinn_App_SourceGenerator_Integration_Tests_Models_SkjemaFormDataWrapper>(
            FormDataWrapperFactory.Create(new Skjema(), null!, null)
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ByteArray_IsAValue(bool reflection)
    {
        byte[] bytes = [1, 2, 3];
        var model = new Skjema { Vedlegg = bytes };
        IFormDataWrapper wrapper = reflection
            ? new ReflectionFormDataWrapper(model, null!, null)
            : new Altinn_App_SourceGenerator_Integration_Tests_Models_SkjemaFormDataWrapper(model, null!);

        Assert.Same(bytes, wrapper.Get("vedlegg"));
        var copy = wrapper.Copy().BackingData<Skjema>().Vedlegg;
        Assert.Equal(bytes, copy);
        Assert.NotSame(bytes, copy);

        Assert.True(wrapper.Set("vedlegg", ExpressionValue.FromObject(Convert.ToBase64String([4, 5]))));
        Assert.Equal([4, 5], model.Vedlegg);

        wrapper.RemoveField("vedlegg");
        Assert.Null(model.Vedlegg);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Copy_ClonesByteArraysInLists(bool reflection)
    {
        byte[] header = [1, 2, 3];
        byte[] row = [4, 5];
        var model = new Skjema { Vedlegg = header, VedleggListe = [row, null] };
        IFormDataWrapper wrapper = reflection
            ? new ReflectionFormDataWrapper(model, null!, null)
            : new Altinn_App_SourceGenerator_Integration_Tests_Models_SkjemaFormDataWrapper(model, null!);

        var copy = wrapper.Copy().BackingData<Skjema>();

        Assert.NotNull(copy.VedleggListe);
        Assert.Equal(2, copy.VedleggListe.Count);
        Assert.Equal(row, copy.VedleggListe[0]);
        Assert.NotSame(row, copy.VedleggListe[0]);
        Assert.Null(copy.VedleggListe[1]);
        Assert.NotSame(header, copy.Vedlegg);
    }
}
