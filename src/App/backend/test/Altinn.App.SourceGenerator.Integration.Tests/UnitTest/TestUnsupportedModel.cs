using System;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.SourceGenerator.Integration.Tests.Models;
using Xunit;

namespace Altinn.App.SourceGenerator.Integration.Tests.UnitTest;

public class TestUnsupportedModel
{
    [Fact]
    public void Create_GivesTheReflectionWrapperForAModelWithAJaggedArray()
    {
        var model = new WithJaggedArray
        {
            Note = "note",
            Matrix =
            [
                ["a", "b"],
            ],
        };

        var wrapper = FormDataWrapperFactory.Create(model, null!, null);

        Assert.IsType<ReflectionFormDataWrapper>(wrapper);
        Assert.Equal("note", wrapper.Get("Note"));
        Assert.Equal(new[] { "a", "b" }, Assert.IsType<string[]>(wrapper.Get("Matrix[0]")));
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
