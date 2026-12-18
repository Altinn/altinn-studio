using Altinn.App.Core.Models.Result;

namespace Altinn.App.Core.Tests.Models.Result;

public class ServiceResultTests
{
    [Fact]
    public void Ok_result()
    {
        var value = "value";
        ServiceResult<string, DummyError> res = value;
        Assert.True(res.Success);
        Assert.Equal(value, res.Ok);
        Assert.Null(res.Error);
    }

    [Fact]
    public void Ok_result_handles_null()
    {
        string? value = null;
        ServiceResult<string?, DummyError> res = value;
        Assert.True(res.Success);
        Assert.Null(res.Ok);
        Assert.Null(res.Error);
    }

    [Fact]
    public void Error_result()
    {
        var dummyError = new DummyError();
        ServiceResult<string, DummyError> res = dummyError;
        Assert.False(res.Success);
        Assert.Equal(dummyError, res.Error);
        Assert.Null(res.Ok);
    }

    private class DummyError;
}
