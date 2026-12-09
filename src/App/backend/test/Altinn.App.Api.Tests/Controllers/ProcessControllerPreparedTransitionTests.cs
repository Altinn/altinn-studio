using System.Net;
using System.Text.Json;
using Altinn.App.Api.Tests.Data;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Pdf;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Models;
using App.IntegrationTests.Mocks.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit.Abstractions;

namespace Altinn.App.Api.Tests.Controllers;

/// <summary>
/// process/next prepares the transition's changes in Storage, and the acquire commits them until its deadline.
/// </summary>
public class ProcessControllerPreparedTransitionTests : ApiTestBase
{
    private const string Org = "tdd";
    private const string App = "contributer-restriction";
    private const int InstanceOwnerPartyId = 500600;
    private static readonly Guid _instanceGuid = new("7ed7ea11-5a2f-4816-b57a-dc78a981917e");
    private static readonly string _instanceId = $"{InstanceOwnerPartyId}/{_instanceGuid}";

    public ProcessControllerPreparedTransitionTests(ITestOutputHelper outputHelper)
        : base(outputHelper)
    {
        TestData.PrepareInstance(Org, App, InstanceOwnerPartyId, _instanceGuid);
    }

    /// <summary>
    /// The system clock moved on by a shift, as a slow request lets it, while timers keep the real time.
    /// </summary>
    private sealed class ShiftedTimeProvider : TimeProvider
    {
        private long _shiftTicks;

        public void Shift(TimeSpan by) => Interlocked.Add(ref _shiftTicks, by.Ticks);

        public override DateTimeOffset GetUtcNow() =>
            base.GetUtcNow() + TimeSpan.FromTicks(Interlocked.Read(ref _shiftTicks));
    }

    /// <summary>
    /// A first press whose prepared mutation is gone before its acquire commits is abandoned: 503, and nothing changed.
    /// The instance is still at the version the press read, and the next press has an acquire of its own, which moves
    /// the process on.
    /// </summary>
    [Fact]
    public async Task Next_AfterAnAbandonedAcquire_ATryAgainMovesTheProcessOn()
    {
        int validations = 0;
        OverrideServicesForThisTest = services =>
        {
            services.AddSingleton(
                Validator(() =>
                {
                    if (Interlocked.Increment(ref validations) == 1)
                    {
                        // Storage lost the first press's prepared mutation before its acquire ran.
                        DataClientMock.ExpirePreparedMutations(_instanceGuid);
                    }
                })
            );
            services.AddSingleton(PdfGenerator());
        };
        using HttpClient client = GetRootedUserClient(Org, App, 1337, InstanceOwnerPartyId);

        using HttpResponseMessage first = await client.PutAsync(
            $"{Org}/{App}/instances/{_instanceId}/process/next",
            null
        );
        string firstContent = await first.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(firstContent);
        first.Should().HaveStatusCode(HttpStatusCode.ServiceUnavailable);
        using (JsonDocument document = JsonDocument.Parse(firstContent))
        {
            document.RootElement.GetProperty("processNextState").GetString().Should().Be("abandoned");
        }

        using HttpResponseMessage again = await client.PutAsync(
            $"{Org}/{App}/instances/{_instanceId}/process/next",
            null
        );
        OutputHelper.WriteLine(await again.Content.ReadAsStringAsync());

        again.Should().HaveStatusCode(HttpStatusCode.OK);
        Instance instance = await TestData.GetInstance(Org, App, InstanceOwnerPartyId, _instanceGuid);
        Assert.Equal("EndEvent_1", instance.Process.EndEvent);
    }

    /// <summary>
    /// The acquire's deadline starts as it is enqueued, so validation that takes longer than the commit window does not
    /// cost the press its transition.
    /// </summary>
    [Fact]
    public async Task Next_WhenValidationTakesLongerThanTheCommitWindow_MovesTheProcessOn()
    {
        var clock = new ShiftedTimeProvider();
        OverrideServicesForThisTest = services =>
        {
            services.AddSingleton<TimeProvider>(clock);
            services.AddSingleton(Validator(() => clock.Shift(TimeSpan.FromSeconds(30))));
            services.AddSingleton(PdfGenerator());
        };
        using HttpClient client = GetRootedUserClient(Org, App, 1337, InstanceOwnerPartyId);

        using HttpResponseMessage response = await client.PutAsync(
            $"{Org}/{App}/instances/{_instanceId}/process/next",
            null
        );
        OutputHelper.WriteLine(await response.Content.ReadAsStringAsync());

        response.Should().HaveStatusCode(HttpStatusCode.OK);
        Instance instance = await TestData.GetInstance(Org, App, InstanceOwnerPartyId, _instanceGuid);
        Assert.Equal("EndEvent_1", instance.Process.EndEvent);
    }

    /// <summary>
    /// A form data validator that does <paramref name="onValidate"/> and finds nothing.
    /// </summary>
    private static IFormDataValidator Validator(Action onValidate)
    {
        var validator = new Mock<IFormDataValidator>(MockBehavior.Strict);
        validator.SetupGet(v => v.NoIncrementalValidation).Returns(false);
        validator.SetupGet(v => v.ShouldRunAfterRemovingHiddenData).Returns(false);
        validator.Setup(v => v.DataType).Returns("*");
        validator.Setup(v => v.ValidationSource).Returns("prepared-transition-test");
        validator
            .Setup(v =>
                v.ValidateFormData(
                    It.IsAny<Instance>(),
                    It.IsAny<DataElement>(),
                    It.IsAny<object>(),
                    It.IsAny<string>()
                )
            )
            .ReturnsAsync(() =>
            {
                onValidate();
                return new List<ValidationIssue>();
            });
        return validator.Object;
    }

    private static IPdfGeneratorClient PdfGenerator()
    {
        var pdf = new Mock<IPdfGeneratorClient>(MockBehavior.Strict);
        pdf.Setup(p =>
                p.GeneratePdf(
                    It.IsAny<Uri>(),
                    It.IsAny<string?>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(Array.Empty<byte>());
        return pdf.Object;
    }
}
