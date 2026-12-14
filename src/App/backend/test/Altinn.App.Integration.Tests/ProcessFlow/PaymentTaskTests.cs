using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Altinn.App.Api.Models;
using Altinn.App.Core.Features.Payment.Models;
using Altinn.App.Core.Models.Validation;
using Altinn.App.Integration.Tests.WorkflowEngine;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Xunit.Abstractions;

namespace Altinn.App.Integration.Tests.ProcessFlow;

[Trait("Category", "Integration")]
[Collection(WorkflowEngineTestCollection.Name)]
public sealed class PaymentTaskTests(ITestOutputHelper output, AppFixtureClassFixture classFixture)
    : IClassFixture<AppFixtureClassFixture>
{
    [Fact]
    public async Task EarlyConfirmationLeavesTheInstanceIdleAndTheUserCanFinishPaying()
    {
        await using var scope = await GetFixture();
        using var session = await InstanceSession.Start(scope.Fixture);
        await EnterPayment(session);

        AssertPaymentNotCompleted((await session.Next("confirm")).ValidationIssues());
        Uri checkout = await Pay(session);
        AssertPaymentNotCompleted((await session.Next("confirm")).ValidationIssues());
        Instance waiting = await session.Reload();
        Assert.Equal(ProcessStatus.Idle, waiting.Process.Status);
        Assert.Equal("Task_Payment", waiting.Process.CurrentTask.ElementId);
        Assert.DoesNotContain(waiting.Data, d => d.DataType == "paymentReceipt");

        await Complete(session, checkout);
        Assert.Equal(PaymentStatus.Paid, (await session.Get<PaymentInformation>("payment")).Ok().Status);
        Assert.Equal("EndEvent_1", (await session.Next("confirm")).Ok().EndEvent);
        DataElement receipt = Assert.Single((await session.Reload()).Data, d => d.DataType == "paymentReceipt");
        Assert.Equal("application/pdf", receipt.ContentType);
    }

    [Fact]
    public async Task ConfirmChecksRestrictedPaymentWithoutReturningItsStatus()
    {
        await using var scope = await GetFixture();
        using var session = await InstanceSession.Start(scope.Fixture);
        await EnterPayment(session, restricted: true);
        Uri checkout = await Pay(session);
        Assert.DoesNotContain((await session.Reload()).Data, d => d.DataType == "restrictedPayment");
        var issue = AssertPaymentNotCompleted((await session.Validate(language: "en")).Ok());
        Assert.Equal("The payment is not complete.", issue.Description);
        Assert.DoesNotContain(
            (await session.Validate(onlyIncrementalValidators: true)).Ok(),
            issue => issue.Code == "PaymentNotCompleted"
        );
        AssertPaymentNotCompleted((await session.Next("confirm")).ValidationIssues());

        await Complete(session, checkout);
        // Only the service owner can read this payment. The original user can still confirm it.
        var owner = await scope.Fixture.Auth.GetServiceOwnerToken();
        using var response = await scope.Fixture.Generic.Get($"{session.InstancePath}/payment", owner);
        using var paid = await response.Read<PaymentInformation>();
        Assert.Equal(PaymentStatus.Paid, paid.Data.Model?.Status);
        Assert.DoesNotContain((await session.Validate()).Ok(), issue => issue.Code == "PaymentNotCompleted");
        Assert.Equal("EndEvent_1", (await session.Next("confirm")).Ok().EndEvent);
    }

    [Fact]
    public async Task UnlistedRejectValidatesThePayment()
    {
        await using var scope = await GetFixture();
        using var session = await InstanceSession.Start(scope.Fixture);
        await EnterPayment(session, restricted: true);

        AssertPaymentNotCompleted((await session.Next("reject")).ValidationIssues());
    }

    [Fact]
    public async Task ConfiguredRejectAbandonsAnUnpaidTask()
    {
        await using var scope = await GetFixture();
        using var session = await InstanceSession.Start(scope.Fixture);
        await EnterPayment(session);
        Uri checkout = await Pay(session);

        Assert.Equal("Task_1", (await session.Next("reject")).Ok().CurrentTask?.ElementId);
        using var stale = await session
            .Fixture.GetDirectAppClient()
            .PostAsync($"/test/payment/complete{checkout.AbsolutePath}", null);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task BackRefusesAPaidOrderEvenBeforeTheStatusPoll(bool pollFirst, bool restricted)
    {
        await using var scope = await GetFixture();
        using var session = await InstanceSession.Start(scope.Fixture);
        await EnterPayment(session, restricted: restricted);
        await Complete(session, await Pay(session));
        if (pollFirst)
        {
            Assert.Equal(PaymentStatus.Paid, (await session.Get<PaymentInformation>("payment")).Ok().Status);
        }

        if (restricted)
        {
            // This task omits reject, so ordinary validation runs before the checkout can be settled.
            AssertPaymentNotCompleted((await session.Next("reject")).ValidationIssues());
            var owner = await scope.Fixture.Auth.GetServiceOwnerToken();
            using var response = await scope.Fixture.Generic.Get($"{session.InstancePath}/payment", owner);
            using var paid = await response.Read<PaymentInformation>();
            Assert.Equal(PaymentStatus.Paid, paid.Data.Model?.Status);
        }

        AssertPaymentIssue((await session.Next("reject")).ValidationIssues(), "PaymentAlreadyCompleted");
        Assert.Equal(ProcessStatus.Idle, (await session.Reload()).Process.Status);
        Assert.Equal("EndEvent_1", (await session.Next("confirm")).Ok().EndEvent);
    }

    [Theory]
    [InlineData(false, HttpStatusCode.OK)]
    [InlineData(true, HttpStatusCode.Forbidden)]
    public async Task AutomaticConfirmationRequiresTheCurrentVersionAndPermissionOnThePaymentTask(
        bool restricted,
        HttpStatusCode expected
    )
    {
        await using var scope = await GetFixture();
        var fixture = scope.Fixture;
        using var session = await InstanceSession.Start(fixture);
        await EnterPayment(session, restricted: restricted);
        await Complete(session, await Pay(session));

        string owner = await fixture.Auth.GetServiceOwnerToken();
        using var payment = await fixture.Generic.Get($"{session.InstancePath}/payment", owner);
        using var paid = await payment.Read<PaymentInformation>();
        Assert.Equal(PaymentStatus.Paid, paid.Data.Model?.Status);

        using var read = new HttpRequestMessage(HttpMethod.Get, $"/storage/api/v1/instances/{session.Created.Id}");
        read.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner);
        using var current = await fixture.GetAppClient().SendAsync(read);
        current.EnsureSuccessStatusCode();
        string version = Assert.Single(current.Headers.GetValues("Instance-Version"));

        async Task<HttpStatusCode> Confirm()
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Put,
                $"/{session.Created.AppId}/instances/{session.Created.Id}/process/next"
            );
            request.Headers.Authorization = read.Headers.Authorization;
            request.Headers.Add("If-Instance-Version-Match", version);
            request.Content = JsonContent.Create(new { action = "confirm" });
            using var response = await fixture.GetAppClient().SendAsync(request);
            return response.StatusCode;
        }

        Assert.Equal(expected, await Confirm());
        if (restricted)
        {
            Assert.Equal("EndEvent_1", (await session.Next("confirm")).Ok().EndEvent);
        }
        else
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, await Confirm());
        }
        Assert.Single((await session.Reload()).Data, d => d.DataType == "paymentReceipt");
    }

    [Fact]
    public async Task ReturningToAnUnpaidOrderStartsANewCheckoutForTheEditedTotal()
    {
        await using var scope = await GetFixture();
        using var session = await InstanceSession.Start(scope.Fixture);
        await EnterPayment(session);
        Uri previous = await Pay(session);
        Assert.Equal("Task_1", (await session.Next("reject")).Ok().CurrentTask?.ElementId);

        await EnterPayment(session, quantity: 4);
        AssertPaymentNotCompleted((await session.Next("confirm")).ValidationIssues());
        Uri current = await Pay(session);
        Assert.NotEqual(previous, current);
        var payment = (await session.Get<PaymentInformation>("payment")).Ok();
        Assert.Equal(1000m, payment.OrderDetails.TotalPriceIncVat);
        Assert.Equal(PaymentStatus.Created, payment.Status);
    }

    [Fact]
    public async Task ConcurrentPayRequestsReturnOnlyTheCheckoutThatWasStored()
    {
        await using var scope = await GetFixture();
        using var session = await InstanceSession.Start(scope.Fixture);
        await EnterPayment(session);
        await SynchronizeCheckouts(session);

        var results = await Task.WhenAll(
            session.PostAction<UserActionResponse>("pay"),
            session.PostAction<UserActionResponse>("pay")
        );

        var checkout = Assert.Single(results, r => r.Status == HttpStatusCode.OK).Ok().RedirectUrl;
        Assert.Single(results, r => r.Status == HttpStatusCode.Conflict);
        var payment = (await session.Get<PaymentInformation>("payment")).Ok();
        Assert.Equal(Assert.IsType<Uri>(checkout).AbsoluteUri, payment.PaymentDetails?.RedirectUrl);
    }

    [Fact]
    public async Task ConcurrentPayThroughProcessNextStoresOnlyOneCheckoutAndKeepsTheTaskOpen()
    {
        await using var scope = await GetFixture();
        using var session = await InstanceSession.Start(scope.Fixture);
        await EnterPayment(session);
        await SynchronizeCheckouts(session);

        var results = await Task.WhenAll(session.Next("pay"), session.Next("pay"));

        // One request loses the version check. The other still needs a completed payment to advance.
        Assert.All(results, result => Assert.Equal(HttpStatusCode.Conflict, result.Status));
        var instance = await session.Reload();
        Assert.Single(instance.Data, d => d.DataType == "paymentInformation");
        Assert.Equal("Task_Payment", instance.Process.CurrentTask.ElementId);
    }

    private static async Task SynchronizeCheckouts(InstanceSession session)
    {
        using var race = await session
            .Fixture.GetDirectAppClient()
            .PostAsync($"/test/payment/race/{session.Created.Id}", null);
        race.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task RetryingAFreeOrderLeavesOnePaymentAndEndsWithoutAReceipt()
    {
        await using var scope = await GetFixture();
        using var session = await InstanceSession.Start(scope.Fixture);
        await EnterPayment(session, quantity: 0);
        Assert.Null((await session.PostAction<UserActionResponse>("pay")).Ok().RedirectUrl);
        Assert.Null((await session.PostAction<UserActionResponse>("pay")).Ok().RedirectUrl);
        Assert.Single((await session.Reload()).Data, d => d.DataType == "paymentInformation");
        Assert.Equal(PaymentStatus.Skipped, (await session.Get<PaymentInformation>("payment")).Ok().Status);
        Assert.Equal("EndEvent_1", (await session.Next("confirm")).Ok().EndEvent);
        Assert.DoesNotContain((await session.Reload()).Data, d => d.DataType == "paymentReceipt");
    }

    private Task<AppFixtureScope> GetFixture() => classFixture.Get(output, TestApps.Basic, scenario: "payment");

    private static async Task EnterPayment(InstanceSession session, int quantity = 1, bool restricted = false)
    {
        (await session.Patch(("quantity", quantity), ("property1", restricted ? "reject-not-listed" : "normal"))).Ok();
        Assert.Equal(
            restricted ? "Task_PaymentWithoutReject" : "Task_Payment",
            (await session.Next()).Ok().CurrentTask?.ElementId
        );
    }

    private static async Task<Uri> Pay(InstanceSession session) =>
        Assert.IsType<Uri>((await session.PostAction<UserActionResponse>("pay")).Ok().RedirectUrl);

    private static async Task Complete(InstanceSession session, Uri checkout)
    {
        using var response = await session
            .Fixture.GetDirectAppClient()
            .PostAsync($"/test/payment/complete{checkout.AbsolutePath}", null);
        response.EnsureSuccessStatusCode();
    }

    private static ValidationIssueWithSource AssertPaymentNotCompleted(List<ValidationIssueWithSource> issues) =>
        AssertPaymentIssue(issues, "PaymentNotCompleted");

    private static ValidationIssueWithSource AssertPaymentIssue(List<ValidationIssueWithSource> issues, string code)
    {
        var issue = Assert.Single(issues, i => i.Severity == ValidationIssueSeverity.Error);
        Assert.Equal(code, issue.Code);
        Assert.True(issue.NoIncrementalUpdates);
        Assert.Null(issue.CustomTextParameters);
        return issue;
    }
}
