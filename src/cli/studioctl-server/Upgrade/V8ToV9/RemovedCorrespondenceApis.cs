using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Altinn.Studio.Cli.Upgrade.Forms.ApiUses;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// The Correspondence APIs v9 removed, where <see cref="CorrespondenceApis"/> could not change the code. It reads the
/// code as that migration left it, so what the migration changed is gone. A call it could not remove it tells a person
/// about itself, and that call is not found here.
/// </summary>
/// <remarks>
/// A property whose name a type of v9 has too, such as <c>Sender</c> and <c>IsReserved</c>, is found only where an
/// object initializer of a type it was removed from sets it, also of a <c>new()</c> whose type the declaration says.
/// A read of one through a variable is left to the compiler.
/// </remarks>
internal static class RemovedCorrespondenceApis
{
    private static readonly IReadOnlySet<string> _authorisation = Names("CorrespondenceAuthorisation");

    /// <summary>
    /// A payload that is given a function at the place of the authentication is given the token factory of v8. One
    /// given a variable is found too: without the compiler it may hold the authentication method of v9, and a person
    /// who never wrote the enum would otherwise not be told.
    /// </summary>
    public static readonly RemovedApi Authorisation = new(
        "v9.api.replaceAuthorisation",
        "The legacy Correspondence authorisation model is removed in v9. Replace the CorrespondenceAuthorisation "
            + "enum and the SendCorrespondencePayload/GetCorrespondenceStatusPayload overloads taking "
            + "CorrespondenceAuthorisation or Func<Task<JwtToken>> with CorrespondenceAuthenticationMethod: "
            + "CorrespondenceAuthenticationMethod.Default() for a service owner token, or "
            + "CorrespondenceAuthenticationMethod.Custom(factory) to supply your own. Note that Default() requests "
            + "altinn:serviceowner/instances.read and altinn:serviceowner/instances.write in addition to the scopes the "
            + "legacy Maskinporten path requested, so your Maskinporten client must have them. A payload constructed with an "
            + "authentication value held in a variable is listed too, since it cannot be typed without compiling - if it "
            + "is already a CorrespondenceAuthenticationMethod, nothing needs to change. Usages found:",
        file =>
            Types(file.Root, _authorisation)
                .Concat(
                    CreationsWithout(
                        file.Root,
                        CorrespondenceBuilders.Payloads,
                        index: 1,
                        "CorrespondenceAuthenticationMethod"
                    )
                )
    );

    // No type of v9 has a member by this name.
    private static readonly IReadOnlySet<string> _allowSystemDeleteAfter = Names("AllowSystemDeleteAfter");
    private static readonly IReadOnlySet<string> _fieldTypes = Names(
        "CorrespondenceRequest",
        "CorrespondenceNotification",
        "CorrespondenceAttachment"
    );
    private static readonly IReadOnlySet<string> _fieldMembers = Names(
        "Sender",
        "AllowSystemDeleteAfter",
        "RequestedSendTime",
        "DataLocationType"
    );
    private static readonly IReadOnlySet<string> _removedFieldEnums = Names(
        "CorrespondenceDataLocationType",
        "ICorrespondenceRequestBuilderSender"
    );
    private static readonly IReadOnlySet<string> _recipientWrapper = Names(
        "CorrespondenceNotificationRecipientWrapper"
    );
    private static readonly IReadOnlySet<string> _recipientCalls = Names(
        "WithRecipientToOverride",
        "WithCorrespondenceNotificationRecipients"
    );
    private static readonly IReadOnlySet<string> _recipientMembers = Names(
        "CustomNotificationRecipients",
        "CustomRecipient"
    );
    private static readonly IReadOnlySet<string> _recipientInitTypes = Names(
        "CorrespondenceNotification",
        "CorrespondenceNotificationRecipient"
    );
    private static readonly IReadOnlySet<string> _recipientInitMembers = Names(
        "CustomNotificationRecipients",
        "CustomRecipient",
        "IsReserved"
    );

    /// <summary>
    /// What v8 took and did not send. A response that had <c>AllowSystemDeleteAfter</c> has it no longer either.
    /// <c>ICorrespondenceRequestBuilderSender</c> was the step of the builder for the sender.
    /// </summary>
    public static readonly RemovedApi Fields = new(
        "v9.api.removeFields",
        "These Correspondence fields are removed in v9 because the Correspondence API no longer accepts them. The "
            + "removed builder methods were already no-ops that discarded the value, so deleting the calls changes no "
            + "request: drop WithSender (the sender is derived from the Resource Registry via resourceId), "
            + "WithAllowSystemDeleteAfter, WithRequestedSendTime and WithDataLocationType, and stop setting Sender, "
            + "AllowSystemDeleteAfter, RequestedSendTime and DataLocationType. The CorrespondenceDataLocationType enum "
            + "goes with them, as does the ICorrespondenceRequestBuilderSender step interface - WithResourceId now "
            + "returns ICorrespondenceRequestBuilderSendersReference. If you READ one of these instead of setting it, "
            + "the story is different: GetCorrespondenceStatusResponse.AllowSystemDeleteAfter and "
            + "CorrespondenceNotificationOrderResponse.RequestedSendTime are gone from the response with no "
            + "replacement, so that information is no longer available and the feature using it has to go. Usages found:",
        file =>
            IgnoredCalls(file)
                .Concat(MemberReferences(file.Root, _allowSystemDeleteAfter))
                .Concat(InitializerMembers(file.Root, _fieldTypes, _fieldMembers))
                .Concat(Types(file.Root, _removedFieldEnums))
    );

    /// <summary>
    /// A notification has a list of custom recipients in v9, set with <c>WithRecipientOverride</c>. The plural
    /// <c>CustomRecipients</c> of v9 is not the singular that was removed.
    /// </summary>
    public static readonly RemovedApi Recipients = new(
        "v9.api.updateRecipients",
        "The Correspondence notification recipient-override API changed in v9. Notifications now carry a list: "
            + "CorrespondenceNotification.CustomRecipients replaces the singular CustomRecipient, and "
            + "CorrespondenceNotificationRecipientWrapper plus CustomNotificationRecipients are gone (the API honored "
            + "only that list's first entry). Set recipients with WithRecipientOverride(recipient), which now accumulates "
            + "and can be chained, WithRecipientOverrides(recipients) for several at once, or "
            + "WithRecipientOverrideIfConfigured(recipient) to skip a null. Build each recipient with "
            + "WithOrganizationNumber/WithNationalIdentityNumber/WithEmailAddress/WithMobileNumber, or "
            + "WithOrganisationOrPersonIdentifier for a 1:1 swap of the OrganisationOrPersonIdentifier overload. The "
            + "string overload has no direct replacement - it used to parse the value and convert a FormatException into "
            + "CorrespondenceArgumentException, so call OrganisationOrPersonIdentifier.Parse yourself and handle its "
            + "exceptions. The override builder is otherwise unchanged; only WithRecipientToOverride and "
            + "WithCorrespondenceNotificationRecipients were removed from it. Note that these recipients SUPPLEMENT the "
            + "correspondence recipient's registered contact information rather than replacing it, despite the naming - "
            + "set WithOverrideRegisteredContactInformation(true) if you need only them. IsReserved moves to a DIFFERENT "
            + "object: use IgnoreReservation on the correspondence request, not on the notification recipient. "
            + "Usages found:",
        file =>
            Types(file.Root, _recipientWrapper)
                .Concat(Calls(file.Root, _recipientCalls))
                .Concat(MemberReferences(file.Root, _recipientMembers))
                .Concat(InitializerMembers(file.Root, _recipientInitTypes, _recipientInitMembers))
    );

    // The calls of the methods v8 ignored that are not of the library's builder. CorrespondenceApis removed a call of
    // the builder, or told a person to remove it.
    private static IEnumerable<ApiUse> IgnoredCalls(ApiFile file) =>
        !CSharpFileIndex.Of(file.Root).HasAnyIdentifier(CorrespondenceBuilders.IgnoredMethods)
            ? []
            : from call in file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>()
            let method = Method(call)
            where
                method is not null
                && CorrespondenceBuilders.IgnoredMethods.Contains(method.Identifier.Text)
                && !(
                    AppLibrary.Call(call) is var (receiver, _)
                    && CorrespondenceBuilders.Classify(call, receiver, file.Semantics, file.Names).IsBuilder
                )
            select new ApiUse(method, method.Identifier.Text);
}
