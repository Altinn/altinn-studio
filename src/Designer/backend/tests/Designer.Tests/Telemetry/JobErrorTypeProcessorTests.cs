#nullable enable
using System;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Scheduling;
using Altinn.Studio.Designer.Services.Interfaces.Assistant;
using Altinn.Studio.Designer.Telemetry;
using Moq;
using OpenTelemetry;
using OpenTelemetry.Trace;
using Quartz;
using Quartz.Impl;
using Quartz.Spi;
using Xunit;

namespace Designer.Tests.Telemetry;

public class JobErrorTypeProcessorTests
{
    [Fact]
    public async Task FailedJobRun_HasTheExceptionsTypeAsErrorType()
    {
        var assistantClient = new Mock<IAssistantServiceClient>();
        assistantClient
            .Setup(client => client.TriggerTraceCleanupAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("The assistant service is down"));

        Activity span = await RunAsync(new LangfuseTraceCleanupJob(assistantClient.Object));

        Assert.Equal(ActivityStatusCode.Error, span.Status);
        Assert.Equal(typeof(HttpRequestException).FullName, span.GetTagItem("error.type"));
    }

    [Fact]
    public async Task SuccessfulJobRun_HasNoErrorType()
    {
        Activity span = await RunAsync(new LangfuseTraceCleanupJob(Mock.Of<IAssistantServiceClient>()));

        Assert.NotEqual(ActivityStatusCode.Error, span.Status);
        Assert.Null(span.GetTagItem("error.type"));
    }

    [Fact]
    public void FailedSpanThatIsNotAJobRun_IsLeftAsItIs()
    {
        using var span = new Activity("GET /designer/api/environments");
        span.SetStatus(ActivityStatusCode.Error);
        span.AddException(new InvalidOperationException());

        new RootSpan.JobErrorTypeProcessor().OnEnd(span);

        Assert.Null(span.GetTagItem("error.type"));
    }

    // Runs the job once with a real scheduler, traced as Designer traces job runs, and returns the run's span.
    private static async Task<Activity> RunAsync(IJob job)
    {
        var ended = new EndedSpan($"execute {job.GetType().Name}");
        using (
            TracerProvider tracerProvider = Sdk.CreateTracerProviderBuilder()
                .AddQuartzInstrumentation(options => options.Enrich = RootSpan.EnrichJobRun)
                .AddProcessor(new RootSpan.JobErrorTypeProcessor())
                .AddProcessor(ended)
                .Build()
        )
        {
            string name = $"{nameof(JobErrorTypeProcessorTests)}-{Guid.NewGuid():N}";
            var properties = new NameValueCollection
            {
                ["quartz.scheduler.instanceName"] = name,
                ["quartz.threadPool.maxConcurrency"] = "1",
            };
            IScheduler scheduler = await new StdSchedulerFactory(properties).GetScheduler();
            scheduler.JobFactory = new SingleJobFactory(job);
            try
            {
                await scheduler.Start();
                IJobDetail jobDetail = JobBuilder.Create(job.GetType()).WithIdentity(name).Build();
                await scheduler.ScheduleJob(jobDetail, TriggerBuilder.Create().StartNow().Build());

                return await ended.Span.WaitAsync(TimeSpan.FromSeconds(10));
            }
            finally
            {
                await scheduler.Shutdown(waitForJobsToComplete: true);
            }
        }
    }

    // The span of the job run as the exporter would get it, after the processors before it.
    private sealed class EndedSpan(string displayName) : BaseProcessor<Activity>
    {
        private readonly TaskCompletionSource<Activity> _span = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<Activity> Span => _span.Task;

        public override void OnEnd(Activity data)
        {
            if (data.DisplayName == displayName)
            {
                _span.TrySetResult(data);
            }
        }
    }

    private sealed class SingleJobFactory(IJob job) : IJobFactory
    {
        public IJob NewJob(TriggerFiredBundle bundle, IScheduler scheduler) => job;

        public void ReturnJob(IJob job) { }
    }
}
