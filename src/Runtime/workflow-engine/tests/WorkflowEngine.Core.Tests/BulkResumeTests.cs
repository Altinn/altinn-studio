using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using WorkflowEngine.Core.Constants;
using WorkflowEngine.Core.Endpoints;
using WorkflowEngine.Data;
using WorkflowEngine.Data.Repository;
using WorkflowEngine.Models;

namespace WorkflowEngine.Core.Tests;

/// <summary>
/// What the failure group list and the bulk resume decide before they reach the database: the instant the list
/// counts up to, how far ahead a paced resume sets a release, and how long a message variant may be.
/// </summary>
public sealed class BulkResumeTests
{
    private const string Ns = "app";
    private const string Step = "SavePdf";

    private static readonly DateTimeOffset _now = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan _horizon = ResumeFailedWorkflowsRequest.MaxReleaseDelay;

    public static TheoryData<DateTimeOffset?, DateTimeOffset> ListBounds =>
        new()
        {
            { null, _now },
            { _now.AddDays(-1), _now.AddDays(-1) },
            { _now.AddDays(-1).ToOffset(TimeSpan.FromHours(1)), _now.AddDays(-1) },
            { _now.AddDays(1), _now },
        };

    [Theory]
    [MemberData(nameof(ListBounds))]
    public async Task FailureGroupList_CountsUpToTheInstantItReturns(
        DateTimeOffset? failedBefore,
        DateTimeOffset expected
    )
    {
        var repository = new Mock<IEngineRepository>();
        DateTimeOffset? countedBefore = null;
        repository
            .Setup(r =>
                r.GetFailureGroups(Ns, null, It.IsAny<DateTimeOffset?>(), 100, 20, It.IsAny<CancellationToken>())
            )
            .Callback(
                (string _, DateTimeOffset? _, DateTimeOffset? before, int _, int _, CancellationToken _) =>
                    countedBefore = before
            )
            .ReturnsAsync([
                new WorkflowFailureGroup(
                    Step,
                    new Dictionary<string, string>(),
                    HttpStatusCode: 500,
                    ErrorType: null,
                    Count: 1,
                    FirstFailedAt: _now.AddDays(-2),
                    LastFailedAt: _now.AddDays(-2),
                    SampleMessage: null,
                    SampleWorkflowId: Guid.NewGuid(),
                    SampleCollectionKey: null,
                    VariantCount: 1,
                    Variants: []
                ),
            ]);

        var result = await EngineRequestHandlers.ListWorkflowFailureGroups(
            Ns,
            failedFrom: null,
            failedBefore,
            repository.Object,
            new FakeTimeProvider(_now),
            TestContext.Current.CancellationToken
        );

        var list = Assert.IsType<Ok<WorkflowFailureGroupListResponse>>(result.Result).Value;
        Assert.Equal(expected, list?.EvaluatedAt);
        Assert.Equal(expected, countedBefore);
        Assert.Equal(TimeSpan.Zero, list?.EvaluatedAt.Offset);
    }

    [Fact]
    public async Task Resume_Unpaced_TakesTheWholeLimit()
    {
        var (engine, repository, _) = CreateEngine(remaining: 5);

        var resumed = await Resume(engine, new ResumeFailedWorkflowsRequest { Limit = 1000 });

        Assert.Equal(1000, repository.Limit);
        Assert.Equal(TimeSpan.Zero, repository.Interval);
        Assert.Null(resumed.ContinueAt);
    }

    [Fact]
    public async Task Resume_PaceThatFitsInsideTheHorizon_TakesTheWholeLimit()
    {
        var (engine, repository, _) = CreateEngine(remaining: 5);

        var resumed = await Resume(engine, new ResumeFailedWorkflowsRequest { Limit = 1000, PerMinute = 1 });

        Assert.Equal(1000, repository.Limit);
        Assert.Equal(_now, repository.ReleaseFrom);
        Assert.Null(resumed.ContinueAt);
    }

    [Fact]
    public async Task Resume_PaceThatReachesPastTheHorizon_ResumesWhatFitsAndSaysWhenToContinue()
    {
        var (engine, repository, clock) = CreateEngine(remaining: 5);
        var request = new ResumeFailedWorkflowsRequest
        {
            Limit = 10,
            PerMinute = 1,
            ReleaseAfter = _now + _horizon - TimeSpan.FromSeconds(150),
        };

        var first = await Resume(engine, request);

        Assert.Equal(2, repository.Limit);
        Assert.Equal(_now + _horizon - TimeSpan.FromSeconds(90), repository.ReleaseFrom);
        Assert.Equal(_now + _horizon - TimeSpan.FromSeconds(30), first.LastReleaseAt);
        Assert.Equal(_now.AddSeconds(30), first.ContinueAt);

        clock.SetUtcNow(first.ContinueAt!.Value);
        var next = await Resume(engine, request with { ReleaseAfter = first.LastReleaseAt });

        Assert.Equal(1, repository.Limit);
        Assert.Equal(_now + _horizon + TimeSpan.FromSeconds(30), next.LastReleaseAt);
    }

    [Fact]
    public async Task Resume_ContinuedBeforeItsTime_ResumesNothingAndSaysWhenToContinue()
    {
        var (engine, repository, _) = CreateEngine(remaining: 5);
        var request = new ResumeFailedWorkflowsRequest
        {
            Limit = 10,
            PerMinute = 1,
            ReleaseAfter = _now + _horizon,
        };

        var resumed = await Resume(engine, request);

        Assert.Equal(0, repository.Limit);
        Assert.Empty(resumed.WorkflowIds);
        Assert.Null(resumed.LastReleaseAt);
        Assert.Equal(5, resumed.Remaining);
        Assert.Equal(_now.AddMinutes(1), resumed.ContinueAt);
    }

    [Fact]
    public async Task Resume_HorizonReachedWithNothingLeft_HasNothingToContinue()
    {
        var (engine, _, _) = CreateEngine(remaining: 0);
        var request = new ResumeFailedWorkflowsRequest
        {
            Limit = 10,
            PerMinute = 1,
            ReleaseAfter = _now + _horizon - TimeSpan.FromSeconds(150),
        };

        var resumed = await Resume(engine, request);

        Assert.Null(resumed.ContinueAt);
    }

    [Theory]
    [InlineData(499, true)]
    [InlineData(500, false)]
    public async Task Resume_NormalizedMessage_IsMeasuredInCharactersAsTheDatabaseCutIt(
        int lettersBeforeTheEmoji,
        bool accepted
    )
    {
        var (engine, _, _) = CreateEngine(remaining: 0);
        var request = new ResumeFailedWorkflowsRequest
        {
            StepOperationId = Step,
            FailedBefore = _now,
            Limit = 1,
            NormalizedMessage = new string('a', lettersBeforeTheEmoji) + "📦",
        };

        var result = await engine.ResumeFailedWorkflows(Ns, request, TestContext.Current.CancellationToken);

        if (accepted)
            Assert.IsType<ResumeFailedWorkflowsResult.Resumed>(result);
        else
            Assert.Contains(
                "normalizedMessage",
                Assert.IsType<ResumeFailedWorkflowsResult.Invalid>(result).Message,
                StringComparison.Ordinal
            );
    }

    private static async Task<ResumeFailedWorkflowsResult.Resumed> Resume(
        Engine engine,
        ResumeFailedWorkflowsRequest request
    ) =>
        Assert.IsType<ResumeFailedWorkflowsResult.Resumed>(
            await engine.ResumeFailedWorkflows(
                Ns,
                request with
                {
                    StepOperationId = Step,
                    FailedBefore = _now.AddMinutes(-1),
                },
                TestContext.Current.CancellationToken
            )
        );

    /// <summary>
    /// An engine over a repository that resumes as many workflows as it is asked for, at the pace it is given, and
    /// reports <paramref name="remaining"/> as still matching.
    /// </summary>
    private static (Engine Engine, RecordedResume Repository, FakeTimeProvider Clock) CreateEngine(int remaining)
    {
        var clock = new FakeTimeProvider(_now);
        var recorded = new RecordedResume();
        var repository = new Mock<IEngineRepository>();
        repository
            .Setup(r =>
                r.ResumeFailedWorkflows(
                    Ns,
                    It.IsAny<WorkflowFailureSelection>(),
                    It.IsAny<int>(),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<TimeSpan>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                (
                    string _,
                    WorkflowFailureSelection _,
                    int limit,
                    DateTimeOffset _,
                    DateTimeOffset releaseFrom,
                    TimeSpan interval,
                    CancellationToken _
                ) =>
                {
                    recorded.Limit = limit;
                    recorded.ReleaseFrom = releaseFrom;
                    recorded.Interval = interval;
                    return new BulkResumeResult(
                        Enumerable.Range(0, limit).Select(_ => Guid.NewGuid()).ToList(),
                        [],
                        limit > 0 ? releaseFrom + (limit - 1) * interval : null,
                        remaining
                    );
                }
            );

        var engine = new Engine(
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            repository.Object,
            null!,
            new AsyncSignal(),
            clock,
            Options.Create(Defaults.EngineSettings)
        );
        return (engine, recorded, clock);
    }

    private sealed class RecordedResume
    {
        public int Limit { get; set; }
        public DateTimeOffset ReleaseFrom { get; set; }
        public TimeSpan Interval { get; set; }
    }
}
