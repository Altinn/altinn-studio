using Microsoft.Extensions.DependencyInjection;

namespace Altinn.App.Core.Tests.Features.Telemetry;

public class TelemetryDITests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TelemetryFake_Is_Disposed(bool materialize)
    {
        using var scope = TelemetrySink.CreateScope();
        Assert.False(scope.IsDisposed);

        var services = new ServiceCollection();
        services.AddTelemetrySink();
        var sp = services.BuildStrictServiceProvider();

        if (materialize)
        {
            var fake = sp.GetRequiredService<TelemetrySink>();
            Assert.False(fake.IsDisposed);
            Assert.False(scope.IsDisposed);
            sp.Dispose();
            Assert.True(fake.IsDisposed);
            Assert.True(scope.IsDisposed);
        }
        else
        {
            Assert.False(scope.IsDisposed);
            sp.Dispose();
            Assert.False(scope.IsDisposed);
        }
    }
}
