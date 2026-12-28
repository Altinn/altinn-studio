using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Authorization.ABAC.Xacml.JsonProfile;
using Altinn.Common.PEP.Constants;
using Altinn.Common.PEP.Interfaces;
using Moq;

namespace Altinn.Platform.Storage.UnitTest.Mocks;

/// <summary>
/// One question a XACML request asks Altinn Authorization: may the subject perform
/// <paramref name="Action"/> on the instance <paramref name="InstanceId"/> in <paramref name="Task"/>.
/// </summary>
/// <param name="Action">The action, such as <c>read</c> or <c>write</c>.</param>
/// <param name="InstanceId">The instance id as <c>{partyId}/{instanceGuid}</c>, or null for an app.</param>
/// <param name="Task">The task the request names, or null.</param>
internal sealed record PdpQuestion(string Action, string? InstanceId, string? Task)
{
    /// <summary>
    /// The instance guid of <see cref="InstanceId"/>, or null when the question is not about an instance.
    /// </summary>
    public Guid? InstanceGuid =>
        InstanceId?.Split('/') is [_, var guid] && Guid.TryParse(guid, out Guid instanceGuid)
            ? instanceGuid
            : null;
}

/// <summary>
/// Helpers for a <see cref="Mock{IPDP}"/> that answers the requests the real
/// <see cref="Storage.Authorization.AuthorizationService"/> sends, one decision per question.
/// </summary>
internal static class PdpMockExtensions
{
    public const string Permit = "Permit";
    public const string Deny = "Deny";
    public const string Indeterminate = "Indeterminate";

    private const string ActionIdUrn = "urn:oasis:names:tc:xacml:1.0:action:action-id";
    private const string TaskUrn = "urn:altinn:task";

    /// <summary>
    /// Answers every question with the decision <paramref name="decide"/> gives for it. A request with
    /// several questions gets one result per question, carrying the question's action and instance as
    /// Altinn Authorization does.
    /// </summary>
    public static Mock<IPDP> SetupDecisions(this Mock<IPDP> pdp, Func<PdpQuestion, string> decide)
    {
        pdp.Setup(p =>
                p.GetDecisionForRequest(
                    It.IsAny<XacmlJsonRequestRoot>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                (XacmlJsonRequestRoot request, CancellationToken _) => Answer(request, decide)
            );
        return pdp;
    }

    /// <summary>
    /// Answers every question with <paramref name="decision"/>.
    /// </summary>
    public static Mock<IPDP> SetupDecision(this Mock<IPDP> pdp, string decision) =>
        pdp.SetupDecisions(_ => decision);

    /// <summary>
    /// Permits every question when <paramref name="permitted"/> is true, and denies every question
    /// otherwise.
    /// </summary>
    public static Mock<IPDP> SetupPermit(this Mock<IPDP> pdp, bool permitted = true) =>
        pdp.SetupDecision(permitted ? Permit : Deny);

    /// <summary>
    /// Permits <paramref name="action"/> when <paramref name="permitted"/> is true and denies it
    /// otherwise, and permits every other action.
    /// </summary>
    public static Mock<IPDP> SetupPermitAction(
        this Mock<IPDP> pdp,
        string action,
        bool permitted
    ) => pdp.SetupDecisions(question => question.Action != action || permitted ? Permit : Deny);

    /// <summary>
    /// Verifies how many requests asked about <paramref name="action"/>.
    /// </summary>
    public static void VerifyAsked(this Mock<IPDP> pdp, string action, Times times) =>
        pdp.VerifyAsked(question => question.Action == action, times);

    /// <summary>
    /// Verifies how many requests asked a question that matches <paramref name="match"/>.
    /// </summary>
    public static void VerifyAsked(
        this Mock<IPDP> pdp,
        Func<PdpQuestion, bool> match,
        Times times
    ) =>
        pdp.Verify(
            p =>
                p.GetDecisionForRequest(
                    It.Is<XacmlJsonRequestRoot>(request => GetQuestions(request).Any(match)),
                    It.IsAny<CancellationToken>()
                ),
            times
        );

    /// <summary>
    /// Verifies how many requests Altinn Authorization got, whatever they asked.
    /// </summary>
    public static void VerifyRequests(this Mock<IPDP> pdp, Times times) =>
        pdp.Verify(
            p =>
                p.GetDecisionForRequest(
                    It.IsAny<XacmlJsonRequestRoot>(),
                    It.IsAny<CancellationToken>()
                ),
            times
        );

    /// <summary>
    /// Verifies that Altinn Authorization was not asked at all.
    /// </summary>
    public static void VerifyNotAsked(this Mock<IPDP> pdp) =>
        pdp.Verify(
            p =>
                p.GetDecisionForRequest(
                    It.IsAny<XacmlJsonRequestRoot>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );

    /// <summary>
    /// The questions a request asks, one per combination of action and resource.
    /// </summary>
    private static List<PdpQuestion> GetQuestions(XacmlJsonRequestRoot request) =>
        GetQuestionCategories(request)
            .Select(categories => ToQuestion(categories.Action, categories.Resource))
            .ToList();

    private static XacmlJsonResponse Answer(
        XacmlJsonRequestRoot request,
        Func<PdpQuestion, string> decide
    ) =>
        new()
        {
            Response = GetQuestionCategories(request)
                .Select(categories => new XacmlJsonResult
                {
                    Decision = decide(ToQuestion(categories.Action, categories.Resource)),
                    Category = [categories.Action, categories.Resource],
                })
                .ToList(),
        };

    private static IEnumerable<(
        XacmlJsonCategory Action,
        XacmlJsonCategory Resource
    )> GetQuestionCategories(XacmlJsonRequestRoot request)
    {
        XacmlJsonRequest xacml = request.Request;
        if (xacml.MultiRequests?.RequestReference is not { Count: > 0 } references)
        {
            yield return (xacml.Action.Single(), xacml.Resource.Single());
            yield break;
        }

        foreach (XacmlJsonRequestReference reference in references)
        {
            yield return (
                xacml.Action.Single(action => reference.ReferenceId.Contains(action.Id)),
                xacml.Resource.Single(resource => reference.ReferenceId.Contains(resource.Id))
            );
        }
    }

    private static PdpQuestion ToQuestion(XacmlJsonCategory action, XacmlJsonCategory resource) =>
        new(
            GetAttribute(action, ActionIdUrn)
                ?? throw new InvalidOperationException("The request has no action."),
            GetAttribute(resource, AltinnXacmlUrns.InstanceId),
            GetAttribute(resource, TaskUrn)
        );

    private static string? GetAttribute(XacmlJsonCategory category, string attributeId) =>
        category
            .Attribute?.FirstOrDefault(attribute => attribute.AttributeId == attributeId)
            ?.Value;
}
