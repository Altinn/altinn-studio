using Altinn.App.Clients.Fiks.FiksArkiv;
using Altinn.App.Core.Features.Process;
using Microsoft.Extensions.Time.Testing;

namespace Altinn.App.Clients.Fiks.Tests.FiksArkiv;

public class FiksArkivRetryPolicyTest
{
    [Fact]
    public void FinalWait_ExpiresEvenWhenTheTimerRoundsDownToWholeMilliseconds()
    {
        var clock = new FakeTimeProvider();
        var policy = new FiksArkivRetryPolicy(clock);
        long started = clock.GetTimestamp();
        clock.Advance(TimeSpan.FromMinutes(2) - TimeSpan.FromTicks(1));

        var retry = policy.NextRetry(Guid.NewGuid(), null, started, 0);

        Assert.True(policy.ExpiredAfterWait(retry));
    }

    [Theory]
    [InlineData(9, true, false)]
    [InlineData(9, false, true)]
    [InlineData(25, true, true)]
    public void OutageDeadline_AppliesOnlyToTheSameReplyWithinADay(int hours, bool sameReply, bool retry)
    {
        var clock = new FakeTimeProvider();
        var policy = new FiksArkivRetryPolicy(clock);
        var id = Guid.NewGuid();
        policy.NextRetry(id, ServiceTaskReplyForwardOutcome.EngineUnavailable, clock.GetTimestamp(), 0);
        clock.Advance(TimeSpan.FromHours(hours));

        var next = policy.NextRetry(
            sameReply ? id : Guid.NewGuid(),
            ServiceTaskReplyForwardOutcome.SigningUnavailable,
            clock.GetTimestamp(),
            0
        );

        Assert.Equal(retry, next.Delay > TimeSpan.Zero);
    }
}
