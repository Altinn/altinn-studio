using Altinn.App.Api.Models;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Enums;

namespace Altinn.App.Api.Tests.Models;

public class InstanceFileScanResultTests
{
    //TODO: Add test for empty list and NotApplicable status
    [Fact]
    public void ZeroDataElement_AggregatedStatusShouldBeNotApplicable()
    {
        var instanceFileScanResult = new InstanceFileScanResult(new InstanceIdentifier(12345, Guid.NewGuid()));

        Assert.Equal(FileScanResult.NotApplicable, instanceFileScanResult.FileScanResult);
    }

    [Theory]
    [InlineData(FileScanResult.Pending)]
    [InlineData(FileScanResult.Infected)]
    [InlineData(FileScanResult.Clean)]
    [InlineData(FileScanResult.NotApplicable)]
    public void OneDataElement_AggregatedStatusShouldBeSame(FileScanResult fileScanResult)
    {
        var instanceFileScanResult = new InstanceFileScanResult(new InstanceIdentifier(12345, Guid.NewGuid()));

        instanceFileScanResult.AddFileScanResult(
            new DataElementFileScanResult() { Id = Guid.NewGuid().ToString(), FileScanResult = fileScanResult }
        );

        Assert.Equal(fileScanResult, instanceFileScanResult.FileScanResult);
    }

    [Theory]
    [InlineData(FileScanResult.Pending)]
    [InlineData(FileScanResult.Infected)]
    [InlineData(FileScanResult.Clean)]
    [InlineData(FileScanResult.NotApplicable)]
    public void AtLeastOneDataElementInfected_AggregatedStatusShouldBeInfected(FileScanResult fileScanResult)
    {
        var instanceFileScanResult = new InstanceFileScanResult(new InstanceIdentifier(12345, Guid.NewGuid()));

        instanceFileScanResult.AddFileScanResult(
            new DataElementFileScanResult() { Id = Guid.NewGuid().ToString(), FileScanResult = fileScanResult }
        );
        instanceFileScanResult.AddFileScanResult(
            new DataElementFileScanResult() { Id = Guid.NewGuid().ToString(), FileScanResult = FileScanResult.Infected }
        );

        Assert.Equal(FileScanResult.Infected, instanceFileScanResult.FileScanResult);
    }

    [Fact]
    public void AllDataElemementsClean_AggregatedStatusShouldBeClean()
    {
        var instanceFileScanResult = new InstanceFileScanResult(new InstanceIdentifier(12345, Guid.NewGuid()));

        instanceFileScanResult.AddFileScanResult(
            new DataElementFileScanResult() { Id = Guid.NewGuid().ToString(), FileScanResult = FileScanResult.Clean }
        );
        instanceFileScanResult.AddFileScanResult(
            new DataElementFileScanResult() { Id = Guid.NewGuid().ToString(), FileScanResult = FileScanResult.Clean }
        );

        Assert.Equal(FileScanResult.Clean, instanceFileScanResult.FileScanResult);
    }

    [Fact]
    public void OneCleanOnePending_AggregatedStatusShouldBePending()
    {
        var instanceFileScanResult = new InstanceFileScanResult(new InstanceIdentifier(12345, Guid.NewGuid()));

        instanceFileScanResult.AddFileScanResult(
            new DataElementFileScanResult() { Id = Guid.NewGuid().ToString(), FileScanResult = FileScanResult.Clean }
        );
        instanceFileScanResult.AddFileScanResult(
            new DataElementFileScanResult() { Id = Guid.NewGuid().ToString(), FileScanResult = FileScanResult.Pending }
        );

        Assert.Equal(FileScanResult.Pending, instanceFileScanResult.FileScanResult);
    }

    [Fact]
    public void MultiplePending_AggregatedStatusShouldBePending()
    {
        var instanceFileScanResult = new InstanceFileScanResult(new InstanceIdentifier(12345, Guid.NewGuid()));

        instanceFileScanResult.AddFileScanResult(
            new DataElementFileScanResult() { Id = Guid.NewGuid().ToString(), FileScanResult = FileScanResult.Pending }
        );
        instanceFileScanResult.AddFileScanResult(
            new DataElementFileScanResult() { Id = Guid.NewGuid().ToString(), FileScanResult = FileScanResult.Pending }
        );

        Assert.Equal(FileScanResult.Pending, instanceFileScanResult.FileScanResult);
    }

    [Fact]
    public void OneOfEach_AggregatedStatusShouldBeInfected()
    {
        var instanceFileScanResult = new InstanceFileScanResult(new InstanceIdentifier(12345, Guid.NewGuid()));

        instanceFileScanResult.AddFileScanResult(
            new DataElementFileScanResult() { Id = Guid.NewGuid().ToString(), FileScanResult = FileScanResult.Infected }
        );
        instanceFileScanResult.AddFileScanResult(
            new DataElementFileScanResult() { Id = Guid.NewGuid().ToString(), FileScanResult = FileScanResult.Pending }
        );
        instanceFileScanResult.AddFileScanResult(
            new DataElementFileScanResult() { Id = Guid.NewGuid().ToString(), FileScanResult = FileScanResult.Clean }
        );
        instanceFileScanResult.AddFileScanResult(
            new DataElementFileScanResult()
            {
                Id = Guid.NewGuid().ToString(),
                FileScanResult = FileScanResult.NotApplicable,
            }
        );

        Assert.Equal(FileScanResult.Infected, instanceFileScanResult.FileScanResult);
    }
}
