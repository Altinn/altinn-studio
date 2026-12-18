using System.Diagnostics;
using Altinn.App.Api.Infrastructure.Middleware;
using Altinn.App.Core.Features;
using Altinn.App.Core.Models.Process;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Moq;

namespace Altinn.App.Api.Tests.Middleware;

public sealed class RequestSpanSummaryTests
{
    [Fact]
    public async Task Concurrent_children_contribute_to_their_own_request()
    {
        using var sink = new TelemetrySink();
        using var request = sink.Object.ActivitySource.StartActivity("request", ActivityKind.Server);
        Assert.NotNull(request);

        await Invoke(
            request,
            async _ =>
            {
                await Task.WhenAll(
                    Enumerable
                        .Range(0, 10)
                        .Select(async _ =>
                        {
                            using var child = sink.Object.LibraryActivitySource.StartActivity("validate");
                            using (RequestSpanSummary.Current?.TimeValidation())
                            {
                                await Task.Yield();
                                RequestSpanSummary.Current?.RecordValidation(2);
                            }
                            using (RequestSpanSummary.Current?.TimeSave())
                            {
                                await Task.Yield();
                                RequestSpanSummary.Current?.RecordChanges(1);
                            }
                            RequestSpanSummary.Current?.RecordHttpRequest();
                        })
                );

                sink.Object.SetProcessChangeResult(
                    null,
                    new ProcessChangeResult
                    {
                        Success = true,
                        WorkflowParked = true,
                        ProcessStateChange = new ProcessStateChange
                        {
                            OldProcessState = new ProcessState
                            {
                                CurrentTask = new ProcessElementInfo { ElementId = "first" },
                            },
                            NewProcessState = new ProcessState
                            {
                                CurrentTask = new ProcessElementInfo { ElementId = "second" },
                            },
                        },
                    }
                );

                using var nested = sink.Object.ActivitySource.StartActivity("nested", ActivityKind.Server);
                Assert.Null(RequestSpanSummary.Current);
            }
        );

        Assert.Null(RequestSpanSummary.Current);
        Assert.Equal(20, request.GetTagItem("altinn.validation.total_issue_count"));
        Assert.Equal(10, request.GetTagItem("altinn.instance.changed_data_elements.count"));
        Assert.Equal(10, request.GetTagItem("altinn.app_lib.http.client.request.count"));
        Assert.True(Assert.IsType<double>(request.GetTagItem("altinn.app_lib.validation.duration_ms")) > 0);
        Assert.True(Assert.IsType<double>(request.GetTagItem("altinn.app_lib.save.duration_ms")) > 0);
        Assert.Equal("parked", request.GetTagItem("altinn.process.outcome"));
        Assert.Equal("first", request.GetTagItem("altinn.process.from.task.id"));
        Assert.Equal("second", request.GetTagItem("altinn.process.to.task.id"));
    }

    [Theory]
    [InlineData(200, false)]
    [InlineData(409, false)]
    [InlineData(500, true)]
    public async Task Child_failure_reaches_the_request_only_when_it_fails(int statusCode, bool failed)
    {
        using var sink = new TelemetrySink();
        using var request = sink.Object.ActivitySource.StartActivity("request", ActivityKind.Server);
        Assert.NotNull(request);

        await Invoke(
            request,
            context =>
            {
                using var child = sink.Object.LibraryActivitySource.StartActivity("validation.run_validator");
                child?.Errored("validator_failure", "Validator failed");
                context.Response.StatusCode = statusCode;
                return Task.CompletedTask;
            }
        );

        Assert.Equal(failed ? ActivityStatusCode.Error : ActivityStatusCode.Unset, request.Status);
        Assert.Equal(failed ? "500" : null, request.GetTagItem("error.type"));
        Assert.Equal(failed ? "validation.run_validator" : null, request.GetTagItem("altinn.app_lib.failed_phase"));
    }

    [Fact]
    public async Task Rejected_process_keeps_its_outcome_without_flagging_the_request_as_failed()
    {
        using var sink = new TelemetrySink();
        using var request = sink.Object.ActivitySource.StartActivity("request", ActivityKind.Server);
        Assert.NotNull(request);

        await Invoke(
            request,
            context =>
            {
                sink.Object.SetProcessChangeResult(
                    null,
                    new ProcessChangeResult { ErrorType = ProcessErrorType.Conflict }
                );
                context.Response.StatusCode = StatusCodes.Status409Conflict;
                return Task.CompletedTask;
            }
        );

        Assert.Equal("conflict", request.GetTagItem("altinn.process.outcome"));
        Assert.Equal(ActivityStatusCode.Unset, request.Status);
        Assert.Null(request.GetTagItem("error.type"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_caller_cancellation_leaves_request_status_unset(bool callerCancelled)
    {
        using var sink = new TelemetrySink();
        using var request = sink.Object.ActivitySource.StartActivity("request", ActivityKind.Server);
        Assert.NotNull(request);

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            Invoke(
                request,
                context =>
                {
                    context.RequestAborted = new CancellationToken(canceled: callerCancelled);
                    throw new OperationCanceledException();
                }
            )
        );

        Assert.Equal(callerCancelled ? ActivityStatusCode.Unset : ActivityStatusCode.Error, request.Status);
        Assert.Equal(
            callerCancelled ? null : typeof(OperationCanceledException).FullName,
            request.GetTagItem("error.type")
        );
        Assert.Null(RequestSpanSummary.Current);
    }

    [Fact]
    public async Task Unhandled_exception_records_the_type_and_reaches_the_caller()
    {
        using var sink = new TelemetrySink();
        using var request = sink.Object.ActivitySource.StartActivity("request", ActivityKind.Server);
        Assert.NotNull(request);
        var exception = new InvalidOperationException("not for telemetry");

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => Invoke(request, _ => throw exception));

        Assert.Same(exception, thrown);
        Assert.Equal(ActivityStatusCode.Error, request.Status);
        Assert.Equal(typeof(InvalidOperationException).FullName, request.GetTagItem("error.type"));
        Assert.Equal("Request failed", request.StatusDescription);
        Assert.Null(RequestSpanSummary.Current);
    }

    private static Task Invoke(Activity request, RequestDelegate next)
    {
        var context = new DefaultHttpContext();
        context.Features.Set(Mock.Of<IHttpActivityFeature>(feature => feature.Activity == request));
        return new RequestSpanSummaryMiddleware(next).InvokeAsync(context);
    }
}
