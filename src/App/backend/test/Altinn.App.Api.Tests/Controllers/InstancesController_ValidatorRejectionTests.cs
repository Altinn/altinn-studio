using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Altinn.App.Api.Tests.Data;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Features;
using Altinn.App.Core.Models.Validation;
using Altinn.Authorization.ABAC.Xacml.JsonProfile;
using Altinn.Common.PEP.Interfaces;
using Altinn.Platform.Register.Models;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Moq;
using Xunit.Abstractions;

namespace Altinn.App.Api.Tests.Controllers;

public class InstancesController_ValidatorRejectionTests : ApiTestBase
{
    private const string Org = "tdd";
    private const string App = "contributer-restriction";
    private const int InstanceOwnerPartyId = 501337;
    private const string PersonNumber = "01039012345";
    private const string MaskedPersonNumber = "010390*****";
    private const string ChildPersonNumber = "02039054321";
    private const string MaskedChildPersonNumber = "020390*****";
    private const string OrganisationNumber = "310000001";

    private readonly Mock<IInstantiationValidator> _instantiationValidator = new();
    private readonly Mock<ICopyInstanceValidator> _copyInstanceValidator = new();
    private readonly StateCapturingLoggerProvider _loggedState = new();

    public InstancesController_ValidatorRejectionTests(ITestOutputHelper outputHelper)
        : base(outputHelper)
    {
        OverrideServicesForAllTests = services =>
        {
            services.AddSingleton(_instantiationValidator.Object);
            services.AddSingleton(_copyInstanceValidator.Object);
            services.AddSingleton<ILoggerProvider>(_loggedState);
            // Rejections log at Information, which the test host's log collector leaves out by default
            services.Configure<FakeLogCollectorOptions>(options => options.FilteredLevels.Add(LogLevel.Information));
        };
    }

    public enum RejectingEndpoint
    {
        Post,
        PostSimplified,
        PostSimplifiedCopy,
        CopyInstance,
        CopyInstanceCopyValidator,
    }

    public static TheoryData<RejectingEndpoint, bool> Rejections =>
        new()
        {
            { RejectingEndpoint.Post, false },
            { RejectingEndpoint.Post, true },
            { RejectingEndpoint.PostSimplified, false },
            { RejectingEndpoint.PostSimplified, true },
            { RejectingEndpoint.PostSimplifiedCopy, false },
            { RejectingEndpoint.CopyInstance, false },
            { RejectingEndpoint.CopyInstanceCopyValidator, false },
        };

    [Theory]
    [MemberData(nameof(Rejections))]
    public async Task Rejection_MasksTheValidPartiesInTheResponseAndLeavesTheValidatorsResultAsItWas(
        RejectingEndpoint endpoint,
        bool asServiceOwner
    )
    {
        InstantiationValidationResult rejection = Rejection();

        (HttpStatusCode status, string? mediaType, string body) = await Reject(endpoint, asServiceOwner, rejection);

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal("application/json", mediaType);
        Assert.DoesNotContain(PersonNumber, body);
        Assert.DoesNotContain(ChildPersonNumber, body);
        var result = JsonSerializer.Deserialize<InstantiationValidationResult>(body, JsonSerializerOptions);
        Assert.NotNull(result);
        Assert.False(result.Valid);
        Assert.Equal("Choose another party", result.Message);
        Assert.Equal("instantiation.rejected", result.CustomTextKey);
        Assert.Equal(new Dictionary<string, string> { ["0"] = "Kari Nordmann" }, result.CustomTextParameters);
        Assert.Equal(2, result.ValidParties.Count);
        Party person = result.ValidParties[0];
        Assert.Equal(InstanceOwnerPartyId, person.PartyId);
        Assert.Equal("Ola Olsen", person.Name);
        Assert.Equal(MaskedPersonNumber, person.SSN);
        Assert.Equal(MaskedPersonNumber, person.Person?.SSN);
        Assert.Equal(MaskedChildPersonNumber, Assert.Single(person.ChildParties).SSN);
        Party organisation = result.ValidParties[1];
        Assert.Equal(OrganisationNumber, organisation.OrgNumber);
        Assert.Equal(OrganisationNumber, organisation.Organization?.OrgNumber);

        Assert.Equal(PersonNumber, rejection.ValidParties[0].SSN);
        Assert.Equal(PersonNumber, rejection.ValidParties[0].Person.SSN);
        Assert.Equal(ChildPersonNumber, rejection.ValidParties[0].ChildParties[0].SSN);
    }

    [Theory]
    [MemberData(nameof(Rejections))]
    public async Task Rejection_TranslatesTheTextKeyInTheResponseAndNotInTheValidatorsResult(
        RejectingEndpoint endpoint,
        bool asServiceOwner
    )
    {
        InstantiationValidationResult rejection = Rejection();
        rejection.Message = string.Empty;
        rejection.CustomTextKey = "Radioknapp.Label";

        (HttpStatusCode status, _, string body) = await Reject(endpoint, asServiceOwner, rejection);

        Assert.Equal(HttpStatusCode.Forbidden, status);
        var result = JsonSerializer.Deserialize<InstantiationValidationResult>(body, JsonSerializerOptions);
        Assert.NotNull(result);
        Assert.Equal("Radioknapp komponent for automatisert testing", result.Message);
        Assert.Equal(string.Empty, rejection.Message);
    }

    [Theory]
    [MemberData(nameof(Rejections))]
    public async Task Rejection_LogsWhichValidatorRejectedAndWhyButNoPersonalData(
        RejectingEndpoint endpoint,
        bool asServiceOwner
    )
    {
        await Reject(endpoint, asServiceOwner, Rejection());

        foreach (string value in _loggedState.Values)
        {
            Assert.DoesNotContain(PersonNumber, value);
            Assert.DoesNotContain(ChildPersonNumber, value);
            Assert.DoesNotContain("Ola Olsen", value);
            Assert.DoesNotContain("Kari Nordmann", value);
        }
        IReadOnlyList<FakeLogRecord> records = Services.GetRequiredService<FakeLogCollector>().GetSnapshot();
        if (ExpectedValidator(endpoint) is { } validator)
        {
            FakeLogRecord record = Assert.Single(records, r => r.Message.Contains("rejected instantiation"));
            Assert.Equal(LogLevel.Information, record.Level);
            Assert.Equal(
                $"Validator {validator} rejected instantiation for instance owner {InstanceOwnerPartyId}: "
                    + "Choose another party (text key instantiation.rejected)",
                record.Message
            );
            Assert.Contains(
                new KeyValuePair<string, string?>("altinn.instance.owner.party.id", InstanceOwnerPartyId.ToString()),
                record.StructuredState!
            );
        }
    }

    // Post rejects without logging; the others log which validator rejected, by its class.
    private string? ExpectedValidator(RejectingEndpoint endpoint) =>
        endpoint switch
        {
            RejectingEndpoint.Post => null,
            RejectingEndpoint.PostSimplified or RejectingEndpoint.CopyInstance => _instantiationValidator
                .Object.GetType()
                .FullName,
            _ => _copyInstanceValidator.Object.GetType().FullName,
        };

    private static InstantiationValidationResult Rejection() =>
        new()
        {
            Valid = false,
            Message = "Choose another party",
            CustomTextKey = "instantiation.rejected",
            CustomTextParameters = new() { ["0"] = "Kari Nordmann" },
            ValidParties =
            [
                new Party
                {
                    PartyId = InstanceOwnerPartyId,
                    Name = "Ola Olsen",
                    SSN = PersonNumber,
                    Person = new Person { SSN = PersonNumber, Name = "Ola Olsen" },
                    ChildParties = [new Party { PartyId = 501338, SSN = ChildPersonNumber }],
                },
                new Party
                {
                    PartyId = 500600,
                    OrgNumber = OrganisationNumber,
                    Organization = new Organization { OrgNumber = OrganisationNumber },
                },
            ],
        };

    private async Task<(HttpStatusCode Status, string? MediaType, string Body)> Reject(
        RejectingEndpoint endpoint,
        bool asServiceOwner,
        InstantiationValidationResult rejection
    )
    {
        string userToken = TestAuthentication.GetUserToken(1337, InstanceOwnerPartyId);
        if (endpoint is RejectingEndpoint.CopyInstance or RejectingEndpoint.CopyInstanceCopyValidator)
        {
            // The test app's policy does not let users read archived instances, which the copy endpoint requires.
            var pdp = new Mock<IPDP>();
            pdp.Setup(p => p.GetDecisionForRequest(It.IsAny<XacmlJsonRequestRoot>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => new XacmlJsonResponse { Response = [new XacmlJsonResult { Decision = "Permit" }] });
            OverrideServicesForThisTest = services => services.AddSingleton(pdp.Object);
        }
        HttpClient client = GetRootedClient(Org, App);

        string? sourceInstanceId = null;
        if (endpoint is not (RejectingEndpoint.Post or RejectingEndpoint.PostSimplified))
        {
            sourceInstanceId = await CreateArchivedInstance(client, userToken);
            Services.GetRequiredService<FakeLogCollector>().Clear();
            _loggedState.Clear();
        }

        if (endpoint is RejectingEndpoint.PostSimplifiedCopy or RejectingEndpoint.CopyInstanceCopyValidator)
        {
            _copyInstanceValidator.Setup(v => v.Validate(It.IsAny<IInstanceDataAccessor>())).ReturnsAsync(rejection);
        }
        else
        {
            _instantiationValidator.Setup(v => v.Validate(It.IsAny<Instance>())).ReturnsAsync(rejection);
        }

        try
        {
            string token = asServiceOwner ? TestAuthentication.GetServiceOwnerToken("405003309", org: Org) : userToken;
            using HttpRequestMessage request = Request(endpoint, sourceInstanceId);
            request.Headers.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);
            request.Headers.Accept.ParseAdd("application/json");
            using HttpResponseMessage response = await client.SendAsync(request);
            string body = await response.Content.ReadAsStringAsync();
            OutputHelper.WriteLine(body);
            return (response.StatusCode, response.Content.Headers.ContentType?.MediaType, body);
        }
        finally
        {
            if (sourceInstanceId is not null)
            {
                TestData.DeleteInstanceAndData(Org, App, sourceInstanceId);
            }
        }
    }

    private static HttpRequestMessage Request(RejectingEndpoint endpoint, string? sourceInstanceId)
    {
        switch (endpoint)
        {
            case RejectingEndpoint.Post:
                var formData = new MultipartFormDataContent
                {
                    {
                        new StringContent(
                            "<Skjema><melding><name>Ola Olsen</name></melding></Skjema>",
                            Encoding.UTF8,
                            "application/xml"
                        ),
                        "default"
                    },
                };
                return new(HttpMethod.Post, $"{Org}/{App}/instances?instanceOwnerPartyId={InstanceOwnerPartyId}")
                {
                    Content = formData,
                };
            case RejectingEndpoint.PostSimplified:
            case RejectingEndpoint.PostSimplifiedCopy:
                string source = sourceInstanceId is null ? "" : $", \"sourceInstanceId\": \"{sourceInstanceId}\"";
                return new(HttpMethod.Post, $"{Org}/{App}/instances/create")
                {
                    Content = new StringContent(
                        $$"""{ "instanceOwner": { "partyId": "{{InstanceOwnerPartyId}}" }{{source}} }""",
                        Encoding.UTF8,
                        "application/json"
                    ),
                };
            default:
                return new(HttpMethod.Get, $"{Org}/{App}/legacy/instances/{sourceInstanceId}/copy");
        }
    }

    private async Task<string> CreateArchivedInstance(HttpClient client, string userToken)
    {
        var (instance, _) = await InstancesControllerFixture.CreateInstanceSimplified(
            Org,
            App,
            InstanceOwnerPartyId,
            client,
            userToken,
            prefill: new() { ["melding.name"] = "Ola Olsen" }
        );
        using var next = await client.PutAsync($"{Org}/{App}/instances/{instance.Id}/process/next", null);
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
        return instance.Id;
    }

    /// <summary>
    /// Keeps each logged value serialized, as a logger that destructures <c>{@Value}</c> (such as Serilog) writes it.
    /// The fake logger keeps only their <c>ToString()</c>, which for most objects is the type name.
    /// </summary>
    private sealed class StateCapturingLoggerProvider : ILoggerProvider, ILogger
    {
        private readonly List<string> _values = [];

        public IReadOnlyList<string> Values
        {
            get
            {
                lock (_values)
                {
                    return _values.ToList();
                }
            }
        }

        public void Clear()
        {
            lock (_values)
            {
                _values.Clear();
            }
        }

        public ILogger CreateLogger(string categoryName) => this;

        public void Dispose() { }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        )
        {
            List<string> values = [formatter(state, exception)];
            if (exception is not null)
            {
                values.Add(exception.ToString());
            }
            if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
            {
                values.AddRange(pairs.Select(pair => Serialize(pair.Value)));
            }
            lock (_values)
            {
                _values.AddRange(values);
            }
        }

        private static string Serialize(object? value)
        {
            try
            {
                return JsonSerializer.Serialize(value);
            }
            catch (Exception e) when (e is NotSupportedException or JsonException or InvalidOperationException)
            {
                return value?.ToString() ?? "";
            }
        }
    }
}
