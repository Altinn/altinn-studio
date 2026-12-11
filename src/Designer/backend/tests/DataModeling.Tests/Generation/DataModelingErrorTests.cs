#nullable enable
using System;
using Altinn.Studio.DataModeling.Converter.Csharp;
using Altinn.Studio.DataModeling.Generation;
using Xunit;

namespace DataModeling.Tests.Generation;

public class DataModelingErrorTests
{
    [Fact]
    public void From_CompilationError_KeepsTheCompilerMessagesOutOfTheMessage()
    {
        var exception = new CsharpCompilationException("Csharp compilation failed.", ["CS0542 first", "CS0103 second"]);

        DataModelingError? error = DataModelingError.From(exception);

        Assert.NotNull(error);
        Assert.Equal(DataModelingErrorCodes.CsharpGenerationError, error.Code);
        Assert.Equal("Csharp compilation failed.", error.Message);
        Assert.Equal(["CS0542 first", "CS0103 second"], error.Details);
    }

    [Fact]
    public void From_ExceptionThatIsNotADataModelingError_GivesNull()
    {
        Assert.Null(DataModelingError.From(new InvalidOperationException("other")));
    }
}
