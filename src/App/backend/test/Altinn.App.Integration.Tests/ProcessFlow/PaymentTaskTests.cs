using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Altinn.App.Api.Models;
using Altinn.App.Core.Features.Payment.Models;
using Altinn.App.Core.Internal.Process.Elements;
using Altinn.App.Core.Models.Validation;
using Altinn.App.Integration.Tests.WorkflowEngine;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Xunit.Abstractions;

namespace Altinn.App.Integration.Tests.ProcessFlow;

/// <summary>
/// A payment task through the real process, Storage and PDF generator, against a fake payment provider that the
/// test completes payments at, as the payer would. The order is 200 NOK plus 25% VAT, 250 NOK, per item in
/// <c>quantity</c>. Task_Payment can be rejected back to Task_1. When <c>property1</c> is
/// <c>reject-not-listed</c>, Task_1 leads to Task_PaymentWithoutReject instead, whose BPMN does not list reject.
/// </summary>
[Trait("Category", "Integration")]
[Collection(WorkflowEngineTestCollection.Name)]
public sealed class PaymentTaskTests(ITestOutputHelper output, AppFixtureClassFixture classFixture)
    : IClassFixture<AppFixtureClassFixture>
{
    private const string Scenario = "payment";
    private const string PaymentDataType = "paymentInformation";
    private const string ReceiptDataType = "paymentReceipt";
    private const string WebhookCode = "integration-payments-callback-code";
    private static readonly JsonSerializerOptions _webOptions = new(JsonSerializerDefaults.Web);

    // The Nets webhook endpoint exists only when Nets is configured. It checks the secret derived from the payments
    // callback code that the scenario's services add. No payment goes to Nets: every payment uses the fake provider.
    private static readonly Dictionary<string, string> _netsConfigured = new()
    {
        ["NetsPaymentSettings__SecretApiKey"] = "unused",
        ["NetsPaymentSettings__BaseUrl"] = "https://nets.example.test/",
        ["NetsPaymentSettings__TermsUrl"] = "https://example.test/terms",
    };

    [Fact]
    public async Task PayThenConfirm_StoresThePaidPaymentAndOneReceipt()
    {
        await using var fixtureScope = await GetFixture();
        var fixture = fixtureScope.Fixture;
        await ResetProvider(fixture);
        using var session = await EnterPayment(fixture, quantity: 3);

        // Before the user pays, the app shows the price without involving the provider.
        PaymentInformation preview = (await session.Get<PaymentInformation>("payment")).Ok();
        Assert.Equal(PaymentStatus.Uninitialized, preview.Status);
        Assert.Equal(750m, preview.OrderDetails.TotalPriceIncVat);
        Assert.Empty((await GetProvider(fixture)).Started);

        UserActionResponse paid = (await session.PostAction<UserActionResponse>("pay")).Ok();
        StartedPayment started = Assert.Single((await GetProvider(fixture)).Started);
        Assert.Equal(new Uri($"https://payments.example.test/{started.PaymentId}"), paid.RedirectUrl);
        Assert.Equal(750m, started.TotalPriceIncVat);
        Assert.Equal(3, started.Quantity);
        Assert.Equal(PaymentStatus.Created, (await session.Get<PaymentInformation>("payment")).Ok().Status);

        await CompleteAtProvider(fixture, started.PaymentId);
        PaymentInformation completed = (await session.Get<PaymentInformation>("payment")).Ok();
        Assert.Equal(PaymentStatus.Paid, completed.Status);
        // The app asks the provider for the status against the total it stored when the payment started.
        Assert.All((await GetProvider(fixture)).StatusChecks, check => Assert.Equal(750m, check.ExpectedTotalIncVat));
        Assert.Equal(PaymentStatus.Paid, (await ReadStoredPayment(session)).Status);

        // A second pay after the payment went through starts nothing and charges nobody twice.
        var payAgain = await session.PostAction<UserActionResponse>("pay");
        Assert.Equal(HttpStatusCode.Conflict, payAgain.Status);
        Assert.Equal("PaymentAlreadyCompleted", payAgain.Model?.Error?.Code);
        Assert.Single((await GetProvider(fixture)).Started);

        AppProcessState ended = (await session.Next("confirm")).Ok();
        Assert.Equal("EndEvent_1", ended.EndEvent);

        Instance final = await session.Reload();
        DataElement receipt = Assert.Single(final.Data, d => d.DataType == ReceiptDataType);
        Assert.Equal("application/pdf", receipt.ContentType);
        Assert.Contains(
            receipt.References!,
            r =>
                r.Relation == RelationType.GeneratedFrom
                && r.ValueType == ReferenceType.Task
                && r.Value == "Task_Payment"
        );
        PaymentInformation stored = await ReadStoredPayment(session);
        Assert.Equal(PaymentStatus.Paid, stored.Status);
        Assert.Equal(started.PaymentId, stored.PaymentDetails?.PaymentId);
        Assert.Empty((await GetProvider(fixture)).Terminated);
    }

    [Fact]
    public async Task PayTwice_TerminatesTheFirstPaymentBeforeStartingTheSecond()
    {
        await using var fixtureScope = await GetFixture();
        var fixture = fixtureScope.Fixture;
        await ResetProvider(fixture);
        using var session = await EnterPayment(fixture, quantity: 2);

        (await session.PostAction<UserActionResponse>("pay")).Ok();
        UserActionResponse second = (await session.PostAction<UserActionResponse>("pay")).Ok();

        PaymentProviderState provider = await GetProvider(fixture);
        Assert.Equal(2, provider.Started.Length);
        string firstId = provider.Started[0].PaymentId;
        string secondId = provider.Started[1].PaymentId;
        Assert.Equal(new Uri($"https://payments.example.test/{secondId}"), second.RedirectUrl);
        Assert.Equal([$"start:{firstId}", $"terminate:{firstId}", $"start:{secondId}"], provider.Calls);
        Assert.Equal(PaymentStatus.Cancelled, provider.Statuses[firstId]);
        Assert.Single((await session.Reload()).Data, d => d.DataType == PaymentDataType);
        Assert.Equal(secondId, (await ReadStoredPayment(session)).PaymentDetails?.PaymentId);

        // The first checkout can no longer take the payer's money.
        using var staleCheckout = await fixture
            .GetDirectAppClient()
            .PostAsync($"/test/payment/complete/{firstId}", content: null);
        Assert.Equal(HttpStatusCode.Conflict, staleCheckout.StatusCode);

        await CompleteAtProvider(fixture, secondId);
        Assert.Equal(PaymentStatus.Paid, (await session.Get<PaymentInformation>("payment")).Ok().Status);
        Assert.Equal("EndEvent_1", (await session.Next("confirm")).Ok().EndEvent);
    }

    [Fact]
    public async Task Reject_TerminatesTheOpenPayment_AndTheNextVisitChargesTheNewTotal()
    {
        await using var fixtureScope = await GetFixture();
        var fixture = fixtureScope.Fixture;
        await ResetProvider(fixture);
        using var session = await EnterPayment(fixture, quantity: 2);
        (await session.PostAction<UserActionResponse>("pay")).Ok();
        string firstId = Assert.Single((await GetProvider(fixture)).Started).PaymentId;

        AppProcessState rejected = (await session.Next("reject")).Ok();

        Assert.Equal("Task_1", rejected.CurrentTask?.ElementId);
        Assert.Equal([firstId], (await GetProvider(fixture)).Terminated);
        Assert.DoesNotContain((await session.Reload()).Data, d => d.DataType == PaymentDataType);

        (await session.Patch(("quantity", 4))).Ok();
        Assert.Equal("Task_Payment", (await session.Next()).Ok().CurrentTask?.ElementId);
        PaymentInformation preview = (await session.Get<PaymentInformation>("payment")).Ok();
        Assert.Equal(PaymentStatus.Uninitialized, preview.Status);
        Assert.Equal(1000m, preview.OrderDetails.TotalPriceIncVat);

        (await session.PostAction<UserActionResponse>("pay")).Ok();
        StartedPayment[] started = (await GetProvider(fixture)).Started;
        Assert.Equal(2, started.Length);
        StartedPayment second = started[1];
        Assert.Equal(1000m, second.TotalPriceIncVat);

        await CompleteAtProvider(fixture, second.PaymentId);
        Assert.Equal(PaymentStatus.Paid, (await session.Get<PaymentInformation>("payment")).Ok().Status);
        Assert.Equal("EndEvent_1", (await session.Next("confirm")).Ok().EndEvent);
        Assert.Single((await session.Reload()).Data, d => d.DataType == ReceiptDataType);
    }

    [Fact]
    public async Task Reject_NotListedForTheTask_IsRefusedUntilThePaymentIsPaid()
    {
        await using var fixtureScope = await GetFixture();
        var fixture = fixtureScope.Fixture;
        await ResetProvider(fixture);
        using var session = await InstanceSession.Start(fixture);
        (await session.Patch(("quantity", 1), ("property1", "reject-not-listed"))).Ok();
        Assert.Equal("Task_PaymentWithoutReject", (await session.Next()).Ok().CurrentTask?.ElementId);
        (await session.PostAction<UserActionResponse>("pay")).Ok();
        string paymentId = Assert.Single((await GetProvider(fixture)).Started).PaymentId;

        // Only a reject the task lists skips validation, since only then does the BPMN say where a reject leads.
        AssertRefusedAsUnpaid(await session.Next("reject"), "Created");

        Instance afterRefusal = await session.Reload();
        Assert.Equal("Task_PaymentWithoutReject", afterRefusal.Process.CurrentTask?.ElementId);
        Assert.Contains(afterRefusal.Data, d => d.DataType == PaymentDataType);
        Assert.Empty((await GetProvider(fixture)).Terminated);

        await CompleteAtProvider(fixture, paymentId);
        Assert.Equal(PaymentStatus.Paid, (await session.Get<PaymentInformation>("payment")).Ok().Status);
        Assert.Equal("EndEvent_1", (await session.Next("confirm")).Ok().EndEvent);
    }

    [Fact]
    public async Task FreeOrder_SkipsTheProviderAndEndsWithoutAReceipt()
    {
        await using var fixtureScope = await GetFixture();
        var fixture = fixtureScope.Fixture;
        await ResetProvider(fixture);
        using var session = await EnterPayment(fixture, quantity: 0);

        UserActionResponse pay = (await session.PostAction<UserActionResponse>("pay")).Ok();

        Assert.Null(pay.RedirectUrl);
        Assert.Empty((await GetProvider(fixture)).Started);
        Assert.Equal(PaymentStatus.Skipped, (await session.Get<PaymentInformation>("payment")).Ok().Status);
        Assert.Empty((await GetProvider(fixture)).StatusChecks);

        Assert.Equal("EndEvent_1", (await session.Next("confirm")).Ok().EndEvent);
        Instance final = await session.Reload();
        Assert.DoesNotContain(final.Data, d => d.DataType == ReceiptDataType);
        Assert.Equal(PaymentStatus.Skipped, (await ReadStoredPayment(session)).Status);
    }

    [Fact]
    public async Task Confirm_BeforeThePaymentIsCompleted_IsRefusedAndTheUserCanStillPay()
    {
        await using var fixtureScope = await GetFixture();
        var fixture = fixtureScope.Fixture;
        await ResetProvider(fixture);
        using var session = await EnterPayment(fixture, quantity: 1);

        // Before the user has started a payment...
        AssertRefusedAsUnpaid(await session.Next("confirm"), "Uninitialized");
        (await session.PostAction<UserActionResponse>("pay")).Ok();
        string paymentId = Assert.Single((await GetProvider(fixture)).Started).PaymentId;

        // ...and while it waits at the provider, confirm is refused in the request, so nothing holds the instance.
        AssertRefusedAsUnpaid(await session.Next("confirm"), "Created");
        Instance stillPaying = await session.Reload();
        Assert.Equal("Task_Payment", stillPaying.Process.CurrentTask.ElementId);
        Assert.Equal(ProcessStatus.Idle, stillPaying.Process.Status);
        Assert.DoesNotContain(stillPaying.Data, d => d.DataType == ReceiptDataType);

        await CompleteAtProvider(fixture, paymentId);
        Assert.Equal(PaymentStatus.Paid, (await session.Get<PaymentInformation>("payment")).Ok().Status);
        Assert.Equal("EndEvent_1", (await session.Next("confirm")).Ok().EndEvent);
    }

    [Fact]
    public async Task NetsWebhook_EndsTheTaskOnceThePaymentIsPaid_WhenThePayerNeverReturns()
    {
        await using var fixtureScope = await GetFixture();
        var fixture = fixtureScope.Fixture;
        await ResetProvider(fixture);
        using var session = await EnterPayment(fixture, quantity: 2);
        (await session.PostAction<UserActionResponse>("pay")).Ok();
        string paymentId = Assert.Single((await GetProvider(fixture)).Started).PaymentId;

        using (var forged = await PostNetsWebhook(fixture, session, paymentId, "not-the-secret"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, forged.StatusCode);
        }

        // A webhook for a payment still open at the provider records its status and leaves the task open.
        using (var early = await PostNetsWebhook(fixture, session, paymentId))
        {
            Assert.Equal(HttpStatusCode.OK, early.StatusCode);
        }
        Instance stillPaying = await session.Reload();
        Assert.Equal("Task_Payment", stillPaying.Process.CurrentTask?.ElementId);
        Assert.Equal(ProcessStatus.Idle, stillPaying.Process.Status);
        Assert.Equal(PaymentStatus.Created, (await ReadStoredPayment(session)).Status);

        // The payer completes at the provider and closes the window, so only the webhook tells the app.
        await CompleteAtProvider(fixture, paymentId);
        using (var completed = await PostNetsWebhook(fixture, session, paymentId))
        {
            Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        }

        Instance final = await session.Reload();
        Assert.Null(final.Process.CurrentTask);
        Assert.Equal("EndEvent_1", final.Process.EndEvent);
        Assert.Single(final.Data, d => d.DataType == ReceiptDataType);
        Assert.Equal(PaymentStatus.Paid, (await ReadStoredPayment(session)).Status);
        Assert.Single((await GetProvider(fixture)).Started);
    }

    private Task<AppFixtureScope> GetFixture() =>
        classFixture.Get(output, TestApps.Basic, scenario: Scenario, environmentVariables: _netsConfigured);

    private static async Task<HttpResponseMessage> PostNetsWebhook(
        AppFixture fixture,
        InstanceSession session,
        string paymentId,
        string? authorization = null
    )
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            fixture.ResolveAppEndpoint($"{session.InstancePath}/payment/nets-webhook-listener")
        );
        request.Headers.TryAddWithoutValidation(
            "Authorization",
            authorization ?? Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(WebhookCode)))
        );
        request.Content = JsonContent.Create(
            new
            {
                id = Guid.NewGuid().ToString("N"),
                merchantId = 1,
                timestamp = DateTimeOffset.UtcNow,
                @event = "payment.checkout.completed",
                data = new { paymentId },
            }
        );
        return await fixture.GetAppClient().SendAsync(request);
    }

    private static void AssertRefusedAsUnpaid(ApiResult<AppProcessState> refused, string storedStatus)
    {
        JsonElement problem = refused.Problem(HttpStatusCode.Conflict);
        Assert.Equal("Validation failed for task", problem.GetProperty("title").GetString());
        ValidationIssueWithSource issue = Assert.Single(
            problem.GetProperty("validationIssues").Deserialize<List<ValidationIssueWithSource>>(_webOptions)!,
            issue => issue.Severity == ValidationIssueSeverity.Error
        );
        Assert.Equal(ValidationIssueCodes.InstanceCodes.PaymentNotCompleted, issue.Code);
        Assert.Equal(storedStatus, issue.CustomTextParameters?["status"]);
    }

    private static async Task<InstanceSession> EnterPayment(AppFixture fixture, int quantity)
    {
        var session = await InstanceSession.Start(fixture);
        try
        {
            (await session.Patch(("quantity", quantity))).Ok();
            AppProcessState payment = (await session.Next()).Ok();
            Assert.Equal("Task_Payment", payment.CurrentTask?.ElementId);
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    private static async Task<PaymentInformation> ReadStoredPayment(InstanceSession session)
    {
        DataElement element = Assert.Single((await session.Reload()).Data, d => d.DataType == PaymentDataType);
        return (await session.Get<PaymentInformation>($"data/{element.Id}")).Ok();
    }

    private static async Task ResetProvider(AppFixture fixture)
    {
        using var response = await fixture.GetDirectAppClient().PostAsync("/test/payment/reset", content: null);
        response.EnsureSuccessStatusCode();
    }

    private static async Task CompleteAtProvider(AppFixture fixture, string paymentId)
    {
        using var response = await fixture
            .GetDirectAppClient()
            .PostAsync($"/test/payment/complete/{paymentId}", content: null);
        response.EnsureSuccessStatusCode();
    }

    private static async Task<PaymentProviderState> GetProvider(AppFixture fixture) =>
        await fixture.GetDirectAppClient().GetFromJsonAsync<PaymentProviderState>("/test/payment/state", _webOptions)
        ?? throw new InvalidOperationException("The payment provider returned no state.");

    private sealed record StartedPayment(string PaymentId, string InstanceId, decimal TotalPriceIncVat, int Quantity);

    private sealed record StatusCheck(string PaymentId, decimal ExpectedTotalIncVat);

    private sealed record PaymentProviderState(
        StartedPayment[] Started,
        string[] Terminated,
        string[] Calls,
        StatusCheck[] StatusChecks,
        Dictionary<string, PaymentStatus> Statuses
    );
}
