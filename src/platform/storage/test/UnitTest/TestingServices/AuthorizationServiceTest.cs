#nullable disable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Authorization.ABAC.Xacml.JsonProfile;
using Altinn.Common.PEP.Interfaces;
using Altinn.Platform.Storage.Authorization;
using Altinn.Platform.Storage.Configuration;
using Altinn.Platform.Storage.Helpers;
using Altinn.Platform.Storage.Interface.Models;
using Altinn.Platform.Storage.Models;
using Altinn.Platform.Storage.Repository;
using Altinn.Platform.Storage.UnitTest.Mocks;
using AltinnCore.Authentication.Constants;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Altinn.Platform.Storage.UnitTest.TestingServices;

public class AuthorizationServiceTest
{
    private const string Org = "tdd";
    private const string App = "test-applikasjon-1";
    private const string UrnName = "urn:name";
    private const string UrnAuthLv = "urn:altinn:authlevel";
    private const string UrnUserId = "urn:altinn:userid";

    private readonly AuthorizationService _authzService;
    private readonly IPDP _pdpMockSI;
    private readonly Mock<IPDP> _pdpSimpleMock;
    private readonly Mock<IInstanceRepository> _instanceRepository = new();
    private readonly DefaultHttpContext _httpContext = new();

    public AuthorizationServiceTest()
    {
        _pdpSimpleMock = new Mock<IPDP>();
        _pdpMockSI = new PepWithPDPAuthorizationMockSI(_instanceRepository.Object);
        _authzService = AuthorizationServiceFactory.Create(
            _pdpMockSI,
            _instanceRepository.Object,
            _httpContext,
            new GeneralSettings { AuthorizeA2ListInstancesDelete = true }
        );
    }

    [Fact]
    public async Task GetDecisionForRequest_ConfirmPDPCalled()
    {
        var res = new XacmlJsonResponse
        {
            Response = new List<XacmlJsonResult>() { new XacmlJsonResult { Decision = "Permit" } },
        };

        _pdpSimpleMock
            .Setup(pdp =>
                pdp.GetDecisionForRequest(
                    It.IsAny<XacmlJsonRequestRoot>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(res);

        var sut = AuthorizationServiceFactory.Create(
            _pdpSimpleMock,
            _instanceRepository,
            _httpContext
        );
        await sut.GetDecisionForRequest(new XacmlJsonRequestRoot());

        _pdpSimpleMock.VerifyRequests(Times.Once());
    }

    [Theory]
    [InlineData("altinn:storage/instances.syncadapter", true)]
    [InlineData("altinn:instances.read altinn:storage/instances.syncadapter", true)]
    [InlineData("altinn:storage/instances.syncadapterX", false)]
    [InlineData("xaltinn:storage/instances.syncadapter", false)]
    [InlineData("ALTINN:STORAGE/INSTANCES.SYNCADAPTER", false)]
    [InlineData("altinn:instances.read", false)]
    [InlineData("", false)]
    public void HasSyncAdapterScope_MatchesWholeScope(string scope, bool expected)
    {
        ClaimsIdentity identity = new("AuthenticationTypes.Federation");
        identity.AddClaim(
            new Claim("urn:altinn:scope", scope, ClaimValueTypes.String, "maskinporten")
        );
        _httpContext.User = new ClaimsPrincipal(identity);
        AuthorizationService service = AuthorizationServiceFactory.Create(
            _pdpSimpleMock,
            _instanceRepository,
            _httpContext
        );

        Assert.Equal(expected, service.HasSyncAdapterScope());
    }

    [Fact]
    public void UserHasRequiredScope_CaseIgnored_ReturnsTrue()
    {
        // Arrange
        string reqiured = "altinn:serviceowner/instances.read";

        var claims = new List<Claim>();
        claims.Add(
            new Claim(
                "urn:altinn:scope",
                "ALTINN:SERVICEOWNER/INSTANCES.READ",
                ClaimValueTypes.String,
                "maskinporten"
            )
        );

        var identity = new ClaimsIdentity("AuthenticationTypes.Federation");
        identity.AddClaims(claims);
        var principal = new ClaimsPrincipal(identity);
        _httpContext.User = principal;

        // Act
        var actual = _authzService.UserHasRequiredScope(new List<string> { reqiured });

        // Assert
        Assert.True(actual);
    }

    [Fact]
    public void UserHasRequiredScope_MissingRequiredScope_ReturnsFalse()
    {
        // Arrange
        string reqiured = "altinn:serviceowner/instances.read";

        var claims = new List<Claim>();
        string issuer = "www.altinn.no";
        claims.Add(new Claim("urn:altinn:org", "nav", ClaimValueTypes.String, issuer));
        claims.Add(
            new Claim("urn:altinn:orgNumber", "123456789", ClaimValueTypes.Integer32, issuer)
        );
        claims.Add(
            new Claim(
                AltinnCoreClaimTypes.AuthenticateMethod,
                "Mock",
                ClaimValueTypes.String,
                issuer
            )
        );
        claims.Add(
            new Claim(
                AltinnCoreClaimTypes.AuthenticationLevel,
                "3",
                ClaimValueTypes.Integer32,
                issuer
            )
        );
        claims.Add(
            new Claim(
                "urn:altinn:scope",
                "altinn:random.scope",
                ClaimValueTypes.String,
                "maskinporten"
            )
        );

        var identity = new ClaimsIdentity("AuthenticationTypes.Federation");
        identity.AddClaims(claims);
        var principal = new ClaimsPrincipal(identity);

        _httpContext.User = principal;

        // Act
        var actual = _authzService.UserHasRequiredScope(new List<string> { reqiured });

        // Assert
        Assert.False(actual);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void UserHasRequiredScope_EmptyOrNullRequiredScope_ReturnsFalse(string requiredScope)
    {
        // Arrange - a user that actually has a scope claim
        var identity = new ClaimsIdentity("AuthenticationTypes.Federation");
        identity.AddClaim(
            new Claim(
                "urn:altinn:scope",
                "altinn:some.scope",
                ClaimValueTypes.String,
                "maskinporten"
            )
        );
        _httpContext.User = new ClaimsPrincipal(identity);

        // Act & Assert - an empty required scope must not match every scope, and null must not throw
        Assert.False(_authzService.UserHasRequiredScope(new List<string> { requiredScope }));
        Assert.False(_authzService.UserHasRequiredScope(requiredScope));
    }

    /// <summary>
    /// Test case: Send attributes and creates multiple request out of it
    /// Expected: All values sent in will be created to attributes
    /// </summary>
    [Fact]
    public void CreateXacmlJsonMultipleRequest_TC01()
    {
        // Arrange
        List<string> actionTypes = new List<string> { "read", "write" };
        List<InstanceInternal> instances = CreateInstances();

        // Act
        XacmlJsonRequestRoot requestRoot = AuthorizationService.CreateMultiDecisionRequest(
            CreateUserClaims(1),
            instances,
            actionTypes
        );

        // Assert
        // Checks it has the right number of attributes in each category
        Assert.Single(requestRoot.Request.AccessSubject);
        Assert.Equal(2, requestRoot.Request.Action.Count);
        Assert.Equal(3, requestRoot.Request.Resource.Count);
        Assert.Equal(4, requestRoot.Request.Resource.First().Attribute.Count);
        Assert.Equal(6, requestRoot.Request.MultiRequests.RequestReference.Count);

        foreach (var referenceId in requestRoot.Request.MultiRequests.RequestReference)
        {
            Assert.Equal(3, referenceId.ReferenceId.Count);
        }
    }

    /// <summary>
    /// Test case: Send in user with claims that is null
    /// Expected: throws ArgumentNullException
    /// </summary>
    [Fact]
    public void CreateXacmlJsonMultipleRequest_TC02()
    {
        // Arrange
        List<string> actionTypes = new List<string> { "read", "write" };
        List<InstanceInternal> instances = CreateInstances();

        // Act & Assert
        Assert.Throws<ArgumentNullException>(() =>
            AuthorizationService.CreateMultiDecisionRequest(null, instances, actionTypes)
        );
    }

    /// <summary>
    /// Test case: Migrated A2 instances
    /// Expected: Dummy end events are added
    /// </summary>
    [Fact]
    public void CreateXacmlJsonMultipleRequest_TC03()
    {
        // Arrange
        List<string> actionTypes = new List<string> { "read", "write" };
        List<InstanceInternal> instances = CreateInstances();
        foreach (InstanceInternal instance in instances)
        {
            // Add data values to the instances
            instance.DataValues = new() { { "A2ArchRef", "test" } };
        }

        // Act
        XacmlJsonRequestRoot requestRoot = AuthorizationService.CreateMultiDecisionRequest(
            CreateUserClaims(1),
            instances,
            actionTypes
        );

        // Assert
        requestRoot.Request.Resource.ForEach(resource =>
        {
            Assert.Contains(resource.Attribute, attr =>
                attr.AttributeId == "urn:altinn:end-event" && attr.Value == "MigratedA1A2"
            );
        });
    }

    /// <summary>
    /// Test case: Migrated A1 instances
    /// Expected: Dummy end events are added
    /// </summary>
    [Fact]
    public void CreateXacmlJsonMultipleRequest_TC04()
    {
        // Arrange
        List<string> actionTypes = new List<string> { "read", "write" };
        List<InstanceInternal> instances = CreateInstances();
        foreach (InstanceInternal instance in instances)
        {
            // Add data values to the instances
            instance.DataValues = new() { { "A1ArchRef", "test" } };
        }

        // Act
        XacmlJsonRequestRoot requestRoot = AuthorizationService.CreateMultiDecisionRequest(
            CreateUserClaims(1),
            instances,
            actionTypes
        );

        // Assert
        requestRoot.Request.Resource.ForEach(resource =>
        {
            Assert.Contains(resource.Attribute, attr =>
                attr.AttributeId == "urn:altinn:end-event" && attr.Value == "MigratedA1A2"
            );
        });
    }

    /// <summary>
    /// Test case: Normal A3 instances
    /// Expected: Dummy end events are not added
    /// </summary>
    [Fact]
    public void CreateXacmlJsonMultipleRequest_TC05()
    {
        // Arrange
        List<string> actionTypes = new List<string> { "read", "write" };
        List<InstanceInternal> instances = CreateInstances();
        foreach (InstanceInternal instance in instances)
        {
            // Add data values to the instances
            instance.DataValues = new() { { "SomeValue", "test" } };
        }

        // Act
        XacmlJsonRequestRoot requestRoot = AuthorizationService.CreateMultiDecisionRequest(
            CreateUserClaims(1),
            instances,
            actionTypes
        );

        // Assert
        requestRoot.Request.Resource.ForEach(resource =>
        {
            Assert.DoesNotContain(resource.Attribute, attr =>
                attr.AttributeId == "urn:altinn:end-event" && attr.Value == "MigratedA1A2"
            );
        });
    }

    /// <summary>
    /// Test case: Authorize an convert emtpy list of instances to messageboxInstances
    /// Expected: An empty list is returned.
    /// </summary>
    [Fact]
    public async Task AuthorizeMessageBoxInstances_TC01_EmptyList()
    {
        // Arrange
        List<MessageBoxInstance> expected = new List<MessageBoxInstance>();
        List<InstanceInternal> instances = [];
        _httpContext.User = CreateUserClaims(3);

        // Act
        (List<MessageBoxInstance> actual, _) = await _authzService.AuthorizeMessageBoxInstances(
            instances,
            false
        );

        // Assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task AuthorizeMessageBoxInstances_DomainBatch_UsesCompositeIdsAndSortedPermitResults()
    {
        InstanceInternal second = CreateMessageBoxDomainInstance(
            new Guid("B45EA5DB-6DD4-4476-B774-BDB2A09DA7EA")
        );
        InstanceInternal first = CreateMessageBoxDomainInstance(
            new Guid("A45EA5DB-6DD4-4476-B774-BDB2A09DA7EA")
        );
        InstanceInternal denied = CreateMessageBoxDomainInstance(
            new Guid("C45EA5DB-6DD4-4476-B774-BDB2A09DA7EA")
        );
        XacmlJsonResponse response = new()
        {
            Response =
            [
                CreateInstanceDecision($"1000/{second.Id}", "Permit"),
                CreateInstanceDecision($"1000/{denied.Id}", "Deny"),
                CreateInstanceDecision($"1000/{first.Id}", "Permit"),
            ],
        };
        List<XacmlJsonRequestRoot> requests = [];
        AuthorizationService service = CreateRequestCapturingService(requests, response: response);

        (List<MessageBoxInstance> authorized, _) = await service.AuthorizeMessageBoxInstances(
            [second, first, denied],
            false
        );

        XacmlJsonRequestRoot request = Assert.Single(requests);
        Assert.Equal(3, request.Request.Resource.Count);
        Assert.Equal(6, request.Request.MultiRequests.RequestReference.Count);
        Assert.Equal(
            [$"1000/{second.Id}", $"1000/{first.Id}", $"1000/{denied.Id}"],
            request
                .Request.Resource.SelectMany(category => category.Attribute)
                .Where(attribute => attribute.AttributeId == "urn:altinn:instance-id")
                .Select(attribute => attribute.Value)
        );
        Assert.Equal(
            [first.Id.ToString(), second.Id.ToString()],
            authorized.Select(instance => instance.Id)
        );
        Assert.DoesNotContain(authorized, instance => instance.Id == denied.Id.ToString());
    }

    [Fact]
    public async Task AuthorizeMessageBoxInstances_UndecidedActionOnPermittedInstance_ListsInstanceWithoutIt()
    {
        InstanceInternal instance = CreateMessageBoxDomainInstance(Guid.NewGuid());
        XacmlJsonResponse response = new()
        {
            Response =
            [
                CreateInstanceDecision($"1000/{instance.Id}", "Permit", "read"),
                CreateInstanceDecision($"1000/{instance.Id}", "Indeterminate", "delete"),
            ],
        };
        AuthorizationService service = CreateRequestCapturingService([], response: response);

        (List<MessageBoxInstance> authorized, ProblemDetails problem) =
            await service.AuthorizeMessageBoxInstances([instance], true);

        Assert.Null(problem);
        MessageBoxInstance listed = Assert.Single(authorized);
        Assert.Equal(instance.Id.ToString(), listed.Id);
        Assert.False(listed.AllowDelete);
    }

    [Fact]
    public async Task AuthorizeMessageBoxInstances_UndecidedInstanceWithoutPermittedAction_IsLeftOut()
    {
        InstanceInternal permitted = CreateMessageBoxDomainInstance(Guid.NewGuid());
        InstanceInternal undecided = CreateMessageBoxDomainInstance(Guid.NewGuid());
        XacmlJsonResponse response = new()
        {
            Response =
            [
                CreateInstanceDecision($"1000/{permitted.Id}", "Permit", "read"),
                CreateInstanceDecision($"1000/{undecided.Id}", "Deny", "read"),
                CreateInstanceDecision($"1000/{undecided.Id}", "Indeterminate", "delete"),
                new XacmlJsonResult { Decision = "Indeterminate" },
            ],
        };
        AuthorizationService service = CreateRequestCapturingService([], response: response);

        (List<MessageBoxInstance> authorized, ProblemDetails problem) =
            await service.AuthorizeMessageBoxInstances([permitted, undecided], true);

        Assert.Null(problem);
        MessageBoxInstance listed = Assert.Single(authorized);
        Assert.Equal(permitted.Id.ToString(), listed.Id);
    }

    [Theory]
    [InlineData("Indeterminate", "read", StatusCodes.Status503ServiceUnavailable)]
    [InlineData("Indeterminate", null, StatusCodes.Status503ServiceUnavailable)]
    [InlineData("Permit", "read", null)]
    public async Task AuthorizeMessageBoxInstances_UnavailableWhenUndecided_GivesUnavailableForUndecidedInstance(
        string readDecision,
        string undecidedResultAction,
        int? expectedStatus
    )
    {
        InstanceInternal instance = CreateMessageBoxDomainInstance(Guid.NewGuid());
        XacmlJsonResponse response = new()
        {
            Response =
            [
                CreateInstanceDecision($"1000/{instance.Id}", readDecision, "read"),
                undecidedResultAction is null
                    ? new XacmlJsonResult { Decision = "Indeterminate" }
                    : CreateInstanceDecision($"1000/{instance.Id}", "Indeterminate", "delete"),
            ],
        };
        AuthorizationService service = CreateRequestCapturingService([], response: response);

        (List<MessageBoxInstance> authorized, ProblemDetails problem) =
            await service.AuthorizeMessageBoxInstances(
                [instance],
                true,
                unavailableWhenUndecided: true
            );

        Assert.Equal(expectedStatus, problem?.Status);
        Assert.Equal(expectedStatus is null ? 1 : null, authorized?.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AuthorizeMessageBoxInstances_NoResponse_ReturnsUnavailable(bool emptyResponse)
    {
        AuthorizationService service = CreateRequestCapturingService(
            [],
            response: emptyResponse
                ? new XacmlJsonResponse { Response = [] }
                : new XacmlJsonResponse()
        );

        (List<MessageBoxInstance> authorized, ProblemDetails problem) =
            await service.AuthorizeMessageBoxInstances(
                [CreateMessageBoxDomainInstance(Guid.NewGuid())],
                true
            );

        Assert.Null(authorized);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, problem?.Status);
    }

    [Fact]
    public async Task AuthorizeInstances_UndecidedInstance_IsLeftOut()
    {
        InstanceInternal permitted = CreateDomainInstance();
        InstanceInternal undecided = CreateDomainInstance();
        XacmlJsonResponse response = new()
        {
            Response =
            [
                CreateInstanceDecision($"1000/{permitted.Id}", "Permit"),
                CreateInstanceDecision($"1000/{undecided.Id}", "Indeterminate"),
                new XacmlJsonResult(),
            ],
        };
        AuthorizationService service = CreateRequestCapturingService([], response: response);

        (List<InstanceInternal> authorized, ProblemDetails problem) =
            await service.AuthorizeInstances([permitted, undecided]);

        Assert.Null(problem);
        Assert.Same(permitted, Assert.Single(authorized));
    }

    [Fact]
    public async Task AuthorizeInstances_DomainInput_UsesCompositeInstanceId()
    {
        Guid storageId = new("a45ea5db-6dd4-4476-b774-bdb2a09da7ea");
        InstanceInternal instance = CreateDomainInstance(storageId);
        List<XacmlJsonRequestRoot> requests = [];

        await CreateRequestCapturingService(requests).AuthorizeInstances([instance]);

        Assert.Contains(
            requests[0].Request.Resource.SelectMany(category => category.Attribute),
            attribute =>
                attribute.AttributeId == "urn:altinn:instance-id"
                && attribute.Value == $"1000/{storageId}"
        );
    }

    [Fact]
    public async Task AuthorizeInstances_DomainList_ReturnsOnlyPermittedInstancesInDecisionOrder()
    {
        InstanceInternal first = CreateDomainInstance(
            new Guid("045ea5db-6dd4-4476-b774-bdb2a09da7ea")
        );
        InstanceInternal second = CreateDomainInstance(
            new Guid("145ea5db-6dd4-4476-b774-bdb2a09da7ea")
        );
        InstanceInternal denied = CreateDomainInstance(
            new Guid("245ea5db-6dd4-4476-b774-bdb2a09da7ea")
        );
        InstanceInternal omitted = CreateDomainInstance(
            new Guid("345ea5db-6dd4-4476-b774-bdb2a09da7ea")
        );
        XacmlJsonResponse response = new()
        {
            Response =
            [
                CreateInstanceDecision("1000/145ea5db-6dd4-4476-b774-bdb2a09da7ea", "Permit"),
                CreateInstanceDecision("1000/245ea5db-6dd4-4476-b774-bdb2a09da7ea", "Deny"),
                CreateInstanceDecision("1000/045ea5db-6dd4-4476-b774-bdb2a09da7ea", "Permit"),
            ],
        };
        AuthorizationService service = CreateRequestCapturingService([], response: response);

        (List<InstanceInternal> authorized, _) = await service.AuthorizeInstances([
            first,
            second,
            denied,
            omitted,
        ]);

        Assert.Equal([second, first], authorized);
        Assert.DoesNotContain(omitted, authorized);
    }

    [Fact]
    public async Task AuthorizeInstanceAction_DomainInput_IncludesExplicitTask()
    {
        InstanceInternal instance = CreateDomainInstance();
        List<XacmlJsonRequestRoot> requests = [];
        AuthorizationService service = CreateRequestCapturingService(requests);

        await service.AuthorizeInstanceAction(instance, "read", "Task_Override");

        Assert.Contains(
            requests[0].Request.Resource.SelectMany(category => category.Attribute),
            attribute => attribute.AttributeId == "urn:altinn:task"
        );
    }

    [Fact]
    public async Task AuthorizeInstanceAction_UnsetId_OmitsTask()
    {
        InstanceInternal instance = CreateDomainInstance();
        instance.Id = Guid.Empty;
        List<XacmlJsonRequestRoot> requests = [];

        await CreateRequestCapturingService(requests)
            .AuthorizeInstanceAction(instance, "read", "Task_Must_Not_Be_Included");

        Assert.DoesNotContain(
            requests[0].Request.Resource.SelectMany(category => category.Attribute),
            attribute => attribute.AttributeId == "urn:altinn:task"
        );
    }

    [Fact]
    public async Task AuthorizeInstanceRequest_ProcessEnd_IncludesEndEvent()
    {
        InstanceInternal instance = CreateDomainInstance();
        instance.Process.CurrentTask = null;
        instance.Process.EndEvent = "EndEvent_1";
        List<XacmlJsonRequestRoot> requests = [];

        await CreateRequestCapturingService(requests).AuthorizeInstanceRequest(instance, "read");

        Assert.Contains(
            requests[0].Request.Resource.SelectMany(category => category.Attribute),
            attribute =>
                attribute.AttributeId == "urn:altinn:end-event" && attribute.Value == "EndEvent_1"
        );
    }

    [Fact]
    public async Task AuthorizeInstanceRequest_MigratedDataValues_PreservesApprovedRequestShape()
    {
        InstanceInternal instance = CreateDomainInstance();
        instance.Process = null;
        instance.DataValues = new Dictionary<string, string> { ["A2ArchRef"] = "12345" };
        List<XacmlJsonRequestRoot> requests = [];

        await CreateRequestCapturingService(requests).AuthorizeInstanceRequest(instance, "read");

        Assert.DoesNotContain(
            requests[0].Request.Resource.SelectMany(category => category.Attribute),
            attribute =>
                attribute.AttributeId == "urn:altinn:end-event" && attribute.Value == "MigratedA1A2"
        );
    }

    [Fact]
    public async Task AuthorizeInstanceRequest_EquivalentInputsShareCacheEntry()
    {
        Guid instanceGuid = Guid.NewGuid();
        InstanceInternal first = CreateDomainInstance(instanceGuid);
        InstanceInternal second = CreateDomainInstance(instanceGuid);
        List<XacmlJsonRequestRoot> requests = [];
        Mock<IPDP> pdp = new();
        using MemoryCache cache = new(new MemoryCacheOptions());
        AuthorizationService service = CreateRequestCapturingService(requests, pdp, cache);

        await service.AuthorizeInstanceRequest(first, "read");
        await service.AuthorizeInstanceRequest(second, "read");

        Assert.Single(requests);
        pdp.VerifyRequests(Times.Once());
    }

    [Fact]
    public async Task AuthorizeInstanceRequest_CachesDecisionUnderPepPrefix()
    {
        List<XacmlJsonRequestRoot> requests = [];
        using MemoryCache cache = new(new MemoryCacheOptions());
        AuthorizationService service = CreateRequestCapturingService(requests, memoryCache: cache);

        await service.AuthorizeInstanceRequest(CreateDomainInstance(), "read");

        string key = Assert.IsType<string>(Assert.Single(cache.Keys));
        Assert.StartsWith("PEP:urn:", key, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AuthorizeAnyOfInstanceActions_MigratedDataValues_PreservesApprovedRequestShape()
    {
        InstanceInternal instance = CreateDomainInstance();
        instance.Process = null;
        instance.DataValues = new Dictionary<string, string> { ["A2ArchRef"] = "12345" };
        List<XacmlJsonRequestRoot> requests = [];

        await CreateRequestCapturingService(requests)
            .AuthorizeAnyOfInstanceActions(instance, ["read", "write"]);

        Assert.Equal(2, requests[0].Request.Action.Count);
        Assert.Contains(
            requests[0].Request.Resource.SelectMany(category => category.Attribute),
            attribute =>
                attribute.AttributeId == "urn:altinn:end-event" && attribute.Value == "MigratedA1A2"
        );
    }

    [Theory]
    [InlineData("Permit", null)]
    [InlineData("Deny", StatusCodes.Status503ServiceUnavailable)]
    public async Task AuthorizeAnyOfInstanceActions_ResultWithoutDecision_IsUndecided(
        string otherDecision,
        int? expectedStatus
    )
    {
        XacmlJsonResponse response = new()
        {
            Response = [new XacmlJsonResult(), new XacmlJsonResult { Decision = otherDecision }],
        };
        AuthorizationService service = CreateRequestCapturingService([], response: response);

        ProblemDetails problem = await service.AuthorizeAnyOfInstanceActions(
            CreateDomainInstance(),
            ["write", "unlock"]
        );

        Assert.Equal(expectedStatus, problem?.Status);
    }

    [Fact]
    public async Task AuthorizeAnyOfInstanceActions_EmptyActionsAndNullInstance_ReturnsFalseWithoutPdp()
    {
        List<XacmlJsonRequestRoot> requests = [];
        Mock<IPDP> pdp = new();
        AuthorizationService service = CreateRequestCapturingService(requests, pdp);

        ProblemDetails problem = await service.AuthorizeAnyOfInstanceActions(
            (InstanceInternal)null,
            []
        );

        Assert.Equal(StatusCodes.Status403Forbidden, problem?.Status);
        Assert.Empty(requests);
        pdp.VerifyNotAsked();
    }

    [Theory]
    [InlineData("read")]
    [InlineData("write")]
    [InlineData("delete")]
    [InlineData("sign")]
    public async Task AuthorizeInstanceRequest_SyncAdapterBypass_AuthorizesSyncAdapterWithoutPdp(
        string action
    )
    {
        // Arrange
        Mock<IPDP> pdp = new();
        _httpContext.User = CreateUserWithScope("altinn:storage/instances.syncadapter");
        AuthorizationService sut = AuthorizationServiceFactory.Create(
            pdp,
            _instanceRepository,
            _httpContext
        );

        // Act
        ProblemDetails problem = await sut.AuthorizeInstanceRequest(
            CreateDomainInstance(),
            action,
            syncAdapterBypass: true
        );

        // Assert
        Assert.Null(problem);
        pdp.VerifyNotAsked();
    }

    [Theory]
    [InlineData("read")]
    [InlineData("sign")]
    public async Task AuthorizeInstanceRequest_NoSyncAdapterBypass_PdpDecidesForSyncAdapter(
        string action
    )
    {
        // Arrange
        Mock<IPDP> pdp = new();
        pdp.SetupDecision(PdpMockExtensions.Deny);
        _httpContext.User = CreateUserWithScope("altinn:storage/instances.syncadapter");
        AuthorizationService sut = AuthorizationServiceFactory.Create(
            pdp,
            _instanceRepository,
            _httpContext
        );

        // Act
        ProblemDetails problem = await sut.AuthorizeInstanceRequest(CreateDomainInstance(), action);

        // Assert
        Assert.Equal(StatusCodes.Status403Forbidden, problem?.Status);
        pdp.VerifyRequests(Times.Once());
    }

    [Fact]
    public async Task AuthorizeInstanceRequest_SyncAdapterBypassWithoutScope_CallsPdp()
    {
        // Arrange
        Mock<IPDP> pdp = new();
        pdp.SetupDecision(PdpMockExtensions.Permit);
        _httpContext.User = CreateUserWithScope("altinn:some.other.scope");
        AuthorizationService sut = AuthorizationServiceFactory.Create(
            pdp,
            _instanceRepository,
            _httpContext
        );

        // Act
        ProblemDetails problem = await sut.AuthorizeInstanceRequest(
            CreateDomainInstance(),
            "write",
            syncAdapterBypass: true
        );

        // Assert
        Assert.Null(problem);
        pdp.VerifyRequests(Times.Once());
    }

    [Theory]
    [InlineData("no response")]
    [InlineData("no result")]
    [InlineData("no decision value")]
    [InlineData("empty decision value")]
    [InlineData("Indeterminate")]
    public async Task AuthorizeInstanceRequest_NoDecision_ReturnsUnavailableAndIsNotCached(
        string answer
    )
    {
        // Arrange
        XacmlJsonResponse response = answer switch
        {
            "no response" => null,
            "no result" => new XacmlJsonResponse { Response = [] },
            "no decision value" => new XacmlJsonResponse { Response = [new XacmlJsonResult()] },
            "empty decision value" => new XacmlJsonResponse
            {
                Response = [new XacmlJsonResult { Decision = string.Empty }],
            },
            _ => new XacmlJsonResponse { Response = [new XacmlJsonResult { Decision = answer }] },
        };
        Mock<IPDP> pdp = new();
        pdp.Setup(m =>
                m.GetDecisionForRequest(
                    It.IsAny<XacmlJsonRequestRoot>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(response);
        _httpContext.User = CreateUserWithScope("altinn:some.other.scope");
        AuthorizationService sut = AuthorizationServiceFactory.Create(
            pdp,
            _instanceRepository,
            _httpContext
        );
        InstanceInternal instance = CreateDomainInstance();

        // Act
        ProblemDetails first = await sut.AuthorizeInstanceRequest(instance, "read");
        ProblemDetails second = await sut.AuthorizeInstanceRequest(instance, "read");

        // Assert
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, first?.Status);
        Assert.Equal("authorization_unavailable", first?.Type);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, second?.Status);
        pdp.VerifyRequests(Times.Exactly(2));
    }

    [Fact]
    public async Task AuthorizeInstanceRequest_NoDecision_LogsWithoutTheCallersIdentifiers()
    {
        Mock<IPDP> pdp = new();
        pdp.Setup(m =>
                m.GetDecisionForRequest(
                    It.IsAny<XacmlJsonRequestRoot>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync((XacmlJsonResponse)null);
        ClaimsPrincipal user = CreateUserWithScope("altinn:some.other.scope");
        ((ClaimsIdentity)user.Identity).AddClaim(
            new Claim(AltinnCoreClaimTypes.UserId, "987654", ClaimValueTypes.String, "altinn")
        );
        _httpContext.User = user;
        List<string> messages = [];
        Mock<ILogger<AuthorizationService>> logger = new();
        logger
            .Setup(l =>
                l.Log(
                    It.IsAny<LogLevel>(),
                    It.IsAny<EventId>(),
                    It.IsAny<It.IsAnyType>(),
                    It.IsAny<Exception>(),
                    It.IsAny<Func<It.IsAnyType, Exception, string>>()
                )
            )
            .Callback(
                new InvocationAction(invocation => messages.Add(invocation.Arguments[2].ToString()))
            );
        AuthorizationService sut = AuthorizationServiceFactory.Create(
            pdp,
            _instanceRepository,
            _httpContext,
            logger: logger.Object
        );

        await sut.AuthorizeInstanceRequest(CreateDomainInstance(), "read");

        string message = Assert.Single(messages);
        Assert.Contains("read", message);
        Assert.Contains($"{Org}/{App}", message);
        Assert.DoesNotContain("987654", message);
    }

    [Fact]
    public async Task AuthorizeInstanceRequest_PdpTimesOut_ReturnsUnavailableAndIsNotCached()
    {
        Mock<IPDP> pdp = new();
        pdp.Setup(m =>
                m.GetDecisionForRequest(
                    It.IsAny<XacmlJsonRequestRoot>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new TaskCanceledException("timeout", new TimeoutException()));
        _httpContext.User = CreateUserWithScope("altinn:some.other.scope");
        AuthorizationService sut = AuthorizationServiceFactory.Create(
            pdp,
            _instanceRepository,
            _httpContext
        );
        InstanceInternal instance = CreateDomainInstance();

        ProblemDetails first = await sut.AuthorizeInstanceRequest(instance, "read");
        ProblemDetails second = await sut.AuthorizeInstanceRequest(instance, "read");

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, first?.Status);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, second?.Status);
        pdp.VerifyRequests(Times.Exactly(2));
    }

    [Fact]
    public async Task AuthorizeInstanceAction_PdpTimesOut_ReturnsUnavailable()
    {
        Mock<IPDP> pdp = new();
        pdp.Setup(m =>
                m.GetDecisionForRequest(
                    It.IsAny<XacmlJsonRequestRoot>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new TaskCanceledException("timeout", new TimeoutException()));
        _httpContext.User = CreateUserWithScope("altinn:some.other.scope");
        AuthorizationService sut = AuthorizationServiceFactory.Create(
            pdp,
            _instanceRepository,
            _httpContext
        );

        ProblemDetails problem = await sut.AuthorizeInstanceAction(CreateDomainInstance(), "write");

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, problem?.Status);
    }

    [Fact]
    public async Task AuthorizeInstanceRequest_RequestCancelled_PassesCancellationOn()
    {
        // The HTTP client reports a timeout also when the caller cancelled while it waited.
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        Mock<IPDP> pdp = new();
        pdp.Setup(m =>
                m.GetDecisionForRequest(It.IsAny<XacmlJsonRequestRoot>(), cancellation.Token)
            )
            .ThrowsAsync(new TaskCanceledException("timeout", new TimeoutException()));
        _httpContext.User = CreateUserWithScope("altinn:some.other.scope");
        AuthorizationService sut = AuthorizationServiceFactory.Create(
            pdp,
            _instanceRepository,
            _httpContext
        );

        await Assert.ThrowsAsync<TaskCanceledException>(() =>
            sut.AuthorizeInstanceRequest(
                CreateDomainInstance(),
                "read",
                cancellationToken: cancellation.Token
            )
        );
    }

    [Fact]
    public async Task GetAuthorizedInstance_PassesCancellationTokenToPdp()
    {
        InstanceInternal instance = CreateDomainInstance();
        Mock<IInstanceRepository> instanceRepository = new();
        instanceRepository
            .Setup(r => r.GetOne(instance.Id, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(instance);
        Mock<IPDP> pdp = new();
        pdp.SetupDecision(PdpMockExtensions.Permit);
        _httpContext.User = CreateUserWithScope("altinn:some.other.scope");
        AuthorizationService sut = AuthorizationServiceFactory.Create(
            pdp,
            instanceRepository,
            _httpContext
        );
        using CancellationTokenSource cancellation = new();

        await sut.GetAuthorizedInstance(
            int.Parse(instance.InstanceOwner.PartyId),
            instance.Id,
            "read",
            includeElements: false,
            cancellation.Token
        );

        pdp.Verify(
            m => m.GetDecisionForRequest(It.IsAny<XacmlJsonRequestRoot>(), cancellation.Token),
            Times.Once
        );
    }

    [Fact]
    public async Task GetAuthorizedInstance_InstanceExistsAndPdpPermits_ReturnsInstance()
    {
        // Arrange
        Guid instanceGuid = Guid.NewGuid();
        InstanceInternal instance = CreateDomainInstance(instanceGuid);
        Mock<IInstanceRepository> instanceRepository = new();
        instanceRepository
            .Setup(r => r.GetOne(instanceGuid, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(instance);
        Mock<IPDP> pdp = new();
        pdp.SetupDecision(PdpMockExtensions.Permit);
        _httpContext.User = CreateUserWithScope("altinn:some.other.scope");
        AuthorizationService sut = AuthorizationServiceFactory.Create(
            pdp,
            instanceRepository,
            _httpContext
        );

        // Act
        (InstanceInternal result, ProblemDetails problem) = await sut.GetAuthorizedInstance(
            1000,
            instanceGuid,
            "read",
            true,
            CancellationToken.None
        );

        // Assert
        Assert.Null(problem);
        Assert.Same(instance, result);
        pdp.VerifyRequests(Times.Once());
    }

    [Fact]
    public async Task GetAuthorizedInstance_PdpDenies_WithholdsInstance()
    {
        // Arrange - a denied caller must not receive the instance even though it exists.
        Guid instanceGuid = Guid.NewGuid();
        Mock<IInstanceRepository> instanceRepository = new();
        instanceRepository
            .Setup(r => r.GetOne(instanceGuid, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateDomainInstance(instanceGuid));
        Mock<IPDP> pdp = new();
        pdp.SetupDecision(PdpMockExtensions.Deny);
        _httpContext.User = CreateUserWithScope("altinn:some.other.scope");
        AuthorizationService sut = AuthorizationServiceFactory.Create(
            pdp,
            instanceRepository,
            _httpContext
        );

        // Act
        (InstanceInternal result, ProblemDetails problem) = await sut.GetAuthorizedInstance(
            1000,
            instanceGuid,
            "write",
            includeElements: false,
            CancellationToken.None
        );

        // Assert
        Assert.Equal(StatusCodes.Status403Forbidden, problem?.Status);
        Assert.Null(result);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetAuthorizedInstance_MissingInstanceSyncAdapterScope_NotFoundWithoutPdp(
        bool syncAdapterBypass
    )
    {
        // Arrange
        Guid instanceGuid = Guid.NewGuid();
        Mock<IInstanceRepository> instanceRepository = new();
        instanceRepository
            .Setup(r => r.GetOne(instanceGuid, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync((InstanceInternal)null);
        Mock<IPDP> pdp = new();
        _httpContext.User = CreateUserWithScope("altinn:storage/instances.syncadapter");
        AuthorizationService sut = AuthorizationServiceFactory.Create(
            pdp,
            instanceRepository,
            _httpContext
        );

        // Act
        (InstanceInternal result, ProblemDetails problem) = await sut.GetAuthorizedInstance(
            1000,
            instanceGuid,
            "read",
            includeElements: false,
            CancellationToken.None,
            syncAdapterBypass: syncAdapterBypass
        );

        // Assert - the sync adapter may read every instance, so it is told that the instance is missing
        Assert.Equal(StatusCodes.Status404NotFound, problem?.Status);
        Assert.Null(result);
        pdp.VerifyNotAsked();
    }

    private static ClaimsPrincipal CreateUserWithScope(string scope)
    {
        ClaimsIdentity identity = new("AuthenticationTypes.Federation");
        identity.AddClaim(
            new Claim("urn:altinn:scope", scope, ClaimValueTypes.String, "maskinporten")
        );
        identity.AddClaim(new Claim(UrnAuthLv, "3", ClaimValueTypes.Integer32, "maskinporten"));
        return new ClaimsPrincipal(identity);
    }

    private static XacmlJsonResponse CreatePdpResponse(string decision)
    {
        return new XacmlJsonResponse
        {
            Response = new List<XacmlJsonResult> { new() { Decision = decision } },
        };
    }

    private AuthorizationService CreateRequestCapturingService(
        List<XacmlJsonRequestRoot> requests,
        Mock<IPDP> pdp = null,
        IMemoryCache memoryCache = null,
        XacmlJsonResponse response = null
    )
    {
        pdp ??= new Mock<IPDP>();
        pdp.Setup(instance =>
                instance.GetDecisionForRequest(
                    It.IsAny<XacmlJsonRequestRoot>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<XacmlJsonRequestRoot, CancellationToken>(
                (request, _) => requests.Add(request)
            )
            .ReturnsAsync(
                response ?? new XacmlJsonResponse { Response = [new() { Decision = "Deny" }] }
            );
        _httpContext.User = CreateUserClaims(1);

        return AuthorizationServiceFactory.Create(
            pdp,
            _instanceRepository,
            _httpContext,
            memoryCache: memoryCache
        );
    }

    private static InstanceInternal CreateDomainInstance(Guid? instanceGuid = null)
    {
        return new InstanceInternal
        {
            Id = instanceGuid ?? Guid.NewGuid(),
            InstanceOwner = new InstanceOwner { PartyId = "1000" },
            AppId = $"{Org}/{App}",
            Org = Org,
            Process = new ProcessState
            {
                CurrentTask = new ProcessElementInfo { ElementId = "Task_1" },
            },
            DataValues = new Dictionary<string, string> { ["case"] = "value" },
        };
    }

    private static InstanceInternal CreateMessageBoxDomainInstance(Guid instanceGuid)
    {
        InstanceInternal instance = CreateDomainInstance(instanceGuid);
        instance.Status = new InstanceStatus();
        instance.Created = new DateTime(2026, 7, 11, 10, 0, 0, DateTimeKind.Utc);
        instance.LastChanged = instance.Created;
        instance.LastChangedBy = "1000";
        instance.Data = [];
        return instance;
    }

    private static XacmlJsonResult CreateInstanceDecision(
        string instanceId,
        string decision,
        string action = null
    )
    {
        List<XacmlJsonCategory> categories =
        [
            new XacmlJsonCategory
            {
                Attribute =
                [
                    new XacmlJsonAttribute
                    {
                        AttributeId = "urn:altinn:instance-id",
                        Value = instanceId,
                    },
                ],
            },
        ];
        if (action is not null)
        {
            categories.Add(
                new XacmlJsonCategory
                {
                    Attribute =
                    [
                        new XacmlJsonAttribute
                        {
                            AttributeId = "urn:oasis:names:tc:xacml:1.0:action:action-id",
                            Value = action,
                        },
                    ],
                }
            );
        }

        return new XacmlJsonResult { Decision = decision, Category = categories };
    }

    private static ClaimsPrincipal CreateUserClaims(int userId)
    {
        // Create the user
        List<Claim> claims = new()
        {
            // type, value, valuetype, issuer
            new Claim(UrnName, "Ola", "string", "org"),
            new Claim(UrnAuthLv, "2", "string", "org"),
            new Claim(UrnUserId, $"{userId}", "string", "org"),
        };

        ClaimsPrincipal user = new ClaimsPrincipal(new ClaimsIdentity(claims));

        return user;
    }

    private static List<InstanceInternal> CreateInstances()
    {
        List<InstanceInternal> instances =
        [
            new()
            {
                Id = Guid.NewGuid(),
                Process = new ProcessState
                {
                    CurrentTask = new ProcessElementInfo { Name = "test_task" },
                },
                InstanceOwner = new InstanceOwner { PartyId = "1000" },
                AppId = Org + "/" + App,
                Org = Org,
                Created = DateTime.UtcNow,
            },
            new()
            {
                Id = Guid.NewGuid(),
                InstanceOwner = new InstanceOwner { PartyId = "1002" },
                AppId = Org + "/" + App,
                Org = Org,
                Created = DateTime.UtcNow,
            },
            new()
            {
                Id = Guid.NewGuid(),
                InstanceOwner = new InstanceOwner { PartyId = "1000" },
                AppId = Org + "/" + App,
                Org = Org,
                Created = DateTime.UtcNow,
            },
        ];

        return instances;
    }
}
