using Altinn.App.Api.Helpers;
using Altinn.App.Core.Features.Auth;
using Altinn.App.Core.Infrastructure.Clients.Pdf;
using Altinn.App.Core.Internal.App;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Http;
using Moq;

namespace Altinn.App.Api.Tests.Helpers;

public class NationalIdentityNumberVisibilityTests
{
    private const string FullNumber = "01039012345";
    private const string MaskedNumber = "010390*****";

    public enum Caller
    {
        None,
        User,
        SelfIdentifiedUser,
        Org,
        SystemUser,
        ServiceOwner,
        App,
    }

    // Setting is the app's showFullNationalIdentityNumber, null when it isn't set.
    private sealed record Scenario(Caller Caller, bool? Setting, bool PdfRender, bool ExpectFull);

    private static readonly Scenario[] _scenarios =
    [
        new(Caller.None, Setting: null, PdfRender: false, ExpectFull: false),
        new(Caller.User, Setting: null, PdfRender: false, ExpectFull: false),
        new(Caller.SelfIdentifiedUser, Setting: null, PdfRender: false, ExpectFull: false),
        new(Caller.Org, Setting: null, PdfRender: false, ExpectFull: false),
        new(Caller.SystemUser, Setting: null, PdfRender: false, ExpectFull: false),
        new(Caller.ServiceOwner, Setting: null, PdfRender: false, ExpectFull: true),
        new(Caller.App, Setting: null, PdfRender: false, ExpectFull: true),
        new(Caller.User, Setting: null, PdfRender: true, ExpectFull: false),
        new(Caller.Org, Setting: null, PdfRender: true, ExpectFull: false),
        new(Caller.SystemUser, Setting: null, PdfRender: true, ExpectFull: false),
        new(Caller.ServiceOwner, Setting: null, PdfRender: true, ExpectFull: false),
        new(Caller.App, Setting: null, PdfRender: true, ExpectFull: false),
        new(Caller.User, Setting: false, PdfRender: false, ExpectFull: false),
        new(Caller.Org, Setting: false, PdfRender: false, ExpectFull: false),
        new(Caller.SystemUser, Setting: false, PdfRender: false, ExpectFull: false),
        new(Caller.ServiceOwner, Setting: false, PdfRender: false, ExpectFull: true),
        new(Caller.App, Setting: false, PdfRender: false, ExpectFull: true),
        new(Caller.ServiceOwner, Setting: false, PdfRender: true, ExpectFull: false),
        new(Caller.App, Setting: false, PdfRender: true, ExpectFull: false),
        new(Caller.None, Setting: true, PdfRender: false, ExpectFull: true),
        new(Caller.User, Setting: true, PdfRender: false, ExpectFull: true),
        new(Caller.SelfIdentifiedUser, Setting: true, PdfRender: false, ExpectFull: true),
        new(Caller.Org, Setting: true, PdfRender: false, ExpectFull: true),
        new(Caller.SystemUser, Setting: true, PdfRender: false, ExpectFull: true),
        new(Caller.ServiceOwner, Setting: true, PdfRender: false, ExpectFull: true),
        new(Caller.App, Setting: true, PdfRender: false, ExpectFull: true),
        new(Caller.User, Setting: true, PdfRender: true, ExpectFull: true),
        new(Caller.ServiceOwner, Setting: true, PdfRender: true, ExpectFull: true),
        new(Caller.App, Setting: true, PdfRender: true, ExpectFull: true),
    ];

    public static TheoryData<Caller, bool?, bool, bool> Cases()
    {
        var data = new TheoryData<Caller, bool?, bool, bool>();
        foreach (var (caller, setting, pdfRender, expectFull) in _scenarios)
        {
            data.Add(caller, setting, pdfRender, expectFull);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void IsFullNumberVisible_FollowsTheCallerTheSettingAndThePdfRender(
        Caller caller,
        bool? showFullNationalIdentityNumber,
        bool pdfRender,
        bool expected
    )
    {
        var visibility = CreateVisibility(caller, showFullNationalIdentityNumber, pdfRender);

        Assert.Equal(expected, visibility.IsFullNumberVisible());
        Assert.Equal(expected ? FullNumber : MaskedNumber, visibility.MaskIfRequired(FullNumber));
        Assert.Equal(
            expected ? FullNumber : MaskedNumber,
            visibility.MaskIfRequired(NewInstance(FullNumber)).InstanceOwner.PersonNumber
        );
        Assert.Equal(
            expected ? FullNumber : MaskedNumber,
            visibility.MaskIfRequired(NewHistory(FullNumber)).ProcessHistory[0].PerformedBy
        );
    }

    [Fact]
    public void MaskIfRequired_MasksACopy_AndLeavesTheInstanceTheAppHolds()
    {
        var visibility = CreateVisibility(Caller.User, showFullNationalIdentityNumber: null, pdfRender: false);
        Instance instance = NewInstance(FullNumber);
        InstanceOwner owner = instance.InstanceOwner;

        Instance response = visibility.MaskIfRequired(instance);

        Assert.NotSame(instance, response);
        Assert.NotSame(owner, response.InstanceOwner);
        Assert.Same(owner, instance.InstanceOwner);
        Assert.Equal(FullNumber, instance.InstanceOwner.PersonNumber);
        Assert.Equal(MaskedNumber, response.InstanceOwner.PersonNumber);
    }

    [Fact]
    public void MaskIfRequired_CopiesEveryOtherPropertyOfTheInstanceAndItsOwner()
    {
        var visibility = CreateVisibility(Caller.User, showFullNationalIdentityNumber: null, pdfRender: false);
        Instance instance = NewInstance(FullNumber);

        Instance response = visibility.MaskIfRequired(instance);

        Assert.Equal(instance.Id, response.Id);
        Assert.Equal(instance.AppId, response.AppId);
        Assert.Equal(instance.Org, response.Org);
        Assert.Same(instance.Process, response.Process);
        Assert.Same(instance.Data, response.Data);
        Assert.Same(instance.Status, response.Status);
        Assert.Same(instance.DataValues, response.DataValues);
        Assert.Equal(instance.LastChanged, response.LastChanged);
        Assert.Equal(instance.InstanceOwner.PartyId, response.InstanceOwner.PartyId);
        Assert.Equal(instance.InstanceOwner.Username, response.InstanceOwner.Username);
        Assert.Equal(instance.InstanceOwner.ExternalIdentifier, response.InstanceOwner.ExternalIdentifier);
    }

    [Fact]
    public void MaskIfRequired_ReturnsTheInstanceItself_WhenTheFullNumberIsVisible()
    {
        var visibility = CreateVisibility(Caller.ServiceOwner, showFullNationalIdentityNumber: null, pdfRender: false);
        Instance instance = NewInstance(FullNumber);

        Assert.Same(instance, visibility.MaskIfRequired(instance));
    }

    [Fact]
    public void MaskIfRequired_LeavesAnOrganizationOwnersNumbersAlone()
    {
        var visibility = CreateVisibility(Caller.User, showFullNationalIdentityNumber: null, pdfRender: false);
        Instance instance = NewInstance(personNumber: null);
        instance.InstanceOwner.OrganisationNumber = "910423185";

        Instance response = visibility.MaskIfRequired(instance);

        Assert.Null(response.InstanceOwner.PersonNumber);
        Assert.Equal("910423185", response.InstanceOwner.OrganisationNumber);
        Assert.Null(visibility.MaskIfRequired((string?)null));
    }

    [Fact]
    public void MaskIfRequired_MasksOnlyThePerformersWithANationalIdentityNumber()
    {
        var visibility = CreateVisibility(Caller.User, showFullNationalIdentityNumber: null, pdfRender: false);
        ProcessHistoryList history = NewHistory(
            FullNumber,
            "ttd",
            "310702641",
            "",
            null,
            "0103901234",
            "010390123456",
            "elevenchars"
        );

        ProcessHistoryList response = visibility.MaskIfRequired(history);

        Assert.Equal(
            new[] { MaskedNumber, "ttd", "310702641", "", null, "0103901234", "010390123456", "elevenchars" },
            response.ProcessHistory.Select(item => item.PerformedBy)
        );
    }

    [Fact]
    public void MaskIfRequired_MasksCopiesOfTheProcessHistory_AndLeavesTheHistoryTheAppHolds()
    {
        var visibility = CreateVisibility(Caller.User, showFullNationalIdentityNumber: null, pdfRender: false);
        ProcessHistoryList history = NewHistory(FullNumber, "ttd");
        List<ProcessHistoryItem> items = history.ProcessHistory;
        ProcessHistoryItem userItem = items[0];

        ProcessHistoryList response = visibility.MaskIfRequired(history);

        Assert.NotSame(history, response);
        Assert.NotSame(items, response.ProcessHistory);
        Assert.NotSame(userItem, response.ProcessHistory[0]);
        Assert.Same(items, history.ProcessHistory);
        Assert.Equal(FullNumber, userItem.PerformedBy);
        Assert.Equal(userItem.EventType, response.ProcessHistory[0].EventType);
        Assert.Equal(userItem.ElementId, response.ProcessHistory[0].ElementId);
        Assert.Equal(userItem.Occured, response.ProcessHistory[0].Occured);
        Assert.Equal(userItem.Started, response.ProcessHistory[0].Started);
        Assert.Equal(userItem.Ended, response.ProcessHistory[0].Ended);
    }

    [Fact]
    public void MaskIfRequired_ReturnsTheProcessHistoryItself_WhenTheFullNumberIsVisible()
    {
        var visibility = CreateVisibility(Caller.ServiceOwner, showFullNationalIdentityNumber: null, pdfRender: false);
        ProcessHistoryList history = NewHistory(FullNumber);

        Assert.Same(history, visibility.MaskIfRequired(history));
    }

    private static NationalIdentityNumberVisibility CreateVisibility(
        Caller caller,
        bool? showFullNationalIdentityNumber,
        bool pdfRender
    )
    {
        var applicationMetadata = TestAuthentication.NewApplicationMetadata(org: "tdd");
        applicationMetadata.ShowFullNationalIdentityNumber = showFullNationalIdentityNumber;
        Authenticated authenticated = caller switch
        {
            Caller.None => TestAuthentication.GetNoneAuthentication(applicationMetadata),
            Caller.User => TestAuthentication.GetUserAuthentication(applicationMetadata: applicationMetadata),
            Caller.SelfIdentifiedUser => TestAuthentication.GetSelfIdentifiedUserAuthentication(
                applicationMetadata: applicationMetadata
            ),
            Caller.Org => TestAuthentication.GetOrgAuthentication(applicationMetadata: applicationMetadata),
            Caller.SystemUser => TestAuthentication.GetSystemUserAuthentication(
                applicationMetadata: applicationMetadata
            ),
            Caller.ServiceOwner => TestAuthentication.GetServiceOwnerAuthentication(
                applicationMetadata: applicationMetadata
            ),
            Caller.App => TestAuthentication.GetAppAuthentication(applicationMetadata: applicationMetadata),
            _ => throw new ArgumentOutOfRangeException(nameof(caller), caller, null),
        };

        var authenticationContext = new Mock<IAuthenticationContext>(MockBehavior.Strict);
        authenticationContext.SetupGet(context => context.Current).Returns(authenticated);
        var appMetadata = new Mock<IAppMetadata>(MockBehavior.Strict);
        appMetadata.SetupGet(metadata => metadata.ApplicationMetadata).Returns(applicationMetadata);

        var httpContext = new DefaultHttpContext();
        if (pdfRender)
        {
            httpContext.Request.Headers.Cookie = $"{PdfGeneratorClient.RenderCookieName}=true";
        }

        return new NationalIdentityNumberVisibility(
            authenticationContext.Object,
            new HttpContextAccessor { HttpContext = httpContext },
            appMetadata.Object
        );
    }

    private static ProcessHistoryList NewHistory(params string?[] performers) =>
        new()
        {
            ProcessHistory =
            [
                .. performers.Select(
                    (performedBy, index) =>
                        new ProcessHistoryItem
                        {
                            EventType = "process_StartTask",
                            ElementId = $"Task_{index}",
                            Occured = new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc),
                            Started = new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc),
                            Ended = new DateTime(2026, 12, 19, 13, 0, 0, DateTimeKind.Utc),
                            PerformedBy = performedBy,
                        }
                ),
            ],
        };

    private static Instance NewInstance(string? personNumber) =>
        new()
        {
            Id = "501337/8a6f2c1e-2f4c-4c3f-9d7e-0d2b7c9f1a11",
            AppId = "tdd/test-app",
            Org = "tdd",
            InstanceOwner = new InstanceOwner
            {
                PartyId = "501337",
                PersonNumber = personNumber,
                Username = "someone",
                ExternalIdentifier = "external",
            },
            Process = new ProcessState(),
            Data = [],
            Status = new InstanceStatus(),
            DataValues = new Dictionary<string, string> { ["key"] = "value" },
            LastChanged = new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc),
        };
}
