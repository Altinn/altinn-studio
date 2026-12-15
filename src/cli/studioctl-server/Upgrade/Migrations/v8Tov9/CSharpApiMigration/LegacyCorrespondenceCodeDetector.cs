namespace Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

/// <summary>
/// Warn-only detector for the deprecated Correspondence surfaces removed in v9. Three groups, each
/// with its own migration guidance: the legacy authorisation model (superseded by
/// <c>CorrespondenceAuthenticationMethod</c>), fields the Correspondence API dropped (which the client
/// already silently discarded), and the legacy notification recipient-override API (superseded by the
/// singular <c>CustomRecipient</c>).
/// </summary>
/// <remarks>
/// Deliberate gaps, because there is no semantic model to resolve a receiver's type: reads of
/// <c>Sender</c>, <c>IsReserved</c>, <c>RequestedSendTime</c> and <c>DataLocationType</c> through a
/// variable (e.g. <c>request.Sender</c>) are not reported - those names are also carried by types that
/// survive v9 (<c>GetCorrespondenceStatusResponse.Sender</c>,
/// <c>CorrespondenceNotificationRecipientResponse.IsReserved</c>, the Notifications feature's own
/// <c>RequestedSendTime</c>, <c>CorrespondenceAttachmentResponse.DataLocationType</c>), so matching them
/// bare would report far more correct code than broken code. They are instead matched precisely where
/// they are assigned in an object initializer of a known type, including a target-typed
/// <c>T x = new() { .. }</c> whose type comes from the declaration.
/// <p>The sharpest edge of that trade: <c>CorrespondenceNotificationOrderResponse.RequestedSendTime</c>
/// and <c>GetCorrespondenceStatusResponse.AllowSystemDeleteAfter</c> are also removed in v9, and an app
/// that <em>reads</em> them is only warned about the latter, whose name is distinctive enough to match
/// bare. A read of the former surfaces as a compiler error with no guidance.</p>
/// Likewise, a removed <c>Func&lt;Task&lt;JwtToken&gt;&gt;</c> payload constructor is only reported when the
/// token factory is passed as a lambda - a variable or method group is indistinguishable from a
/// <c>CorrespondenceAuthenticationMethod</c> without binding, and reporting it would flag already-migrated
/// call sites. Anything missed still fails the app build with a compiler error naming the member.
/// </remarks>
internal sealed class LegacyCorrespondenceCodeDetector
{
    private static readonly IReadOnlySet<string> _removedAuthorisationTypes = new HashSet<string>(
        StringComparer.Ordinal
    )
    {
        "CorrespondenceAuthorisation",
    };

    private const string AuthenticationMethodType = "CorrespondenceAuthenticationMethod";

    private static readonly IReadOnlySet<string> _payloadTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "SendCorrespondencePayload",
        "GetCorrespondenceStatusPayload",
    };

    /// <summary>Index of the authentication argument on both payload constructors.</summary>
    private const int PayloadAuthenticationArgumentIndex = 1;

    private static readonly IReadOnlySet<string> _removedNoOpMethods = new HashSet<string>(StringComparer.Ordinal)
    {
        "WithSender",
        "WithAllowSystemDeleteAfter",
        "WithRequestedSendTime",
        "WithDataLocationType",
    };

    // Distinctive enough to match anywhere they are read or assigned. `AllowSystemDeleteAfter` and
    // `CustomNotificationRecipients` exist nowhere else in the app API surface.
    private static readonly IReadOnlySet<string> _removedDistinctiveMembers = new HashSet<string>(
        StringComparer.Ordinal
    )
    {
        "AllowSystemDeleteAfter",
    };

    private static readonly IReadOnlySet<string> _droppedFieldOwners = new HashSet<string>(StringComparer.Ordinal)
    {
        "CorrespondenceRequest",
        "CorrespondenceNotification",
        "CorrespondenceAttachment",
    };

    private static readonly IReadOnlySet<string> _droppedFieldMembers = new HashSet<string>(StringComparer.Ordinal)
    {
        "Sender",
        "AllowSystemDeleteAfter",
        "RequestedSendTime",
        "DataLocationType",
    };

    // Named alongside the data-location enum because both are removed types whose migration guidance is
    // the same "delete it" as the dropped fields. `ICorrespondenceRequestBuilderSender` existed only to
    // host WithSender, so `WithResourceId` now returns `ICorrespondenceRequestBuilderSendersReference`.
    private static readonly IReadOnlySet<string> _removedDroppedFieldTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "CorrespondenceDataLocationType",
        "ICorrespondenceRequestBuilderSender",
    };

    private static readonly IReadOnlySet<string> _removedOverrideTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "CorrespondenceNotificationRecipientWrapper",
    };

    private static readonly IReadOnlySet<string> _removedOverrideMethods = new HashSet<string>(StringComparer.Ordinal)
    {
        "WithRecipientToOverride",
        "WithCorrespondenceNotificationRecipients",
    };

    private static readonly IReadOnlySet<string> _removedOverrideMemberOwners = new HashSet<string>(
        StringComparer.Ordinal
    )
    {
        "CorrespondenceNotification",
        "CorrespondenceNotificationRecipient",
    };

    private static readonly IReadOnlySet<string> _removedOverrideMembers = new HashSet<string>(StringComparer.Ordinal)
    {
        "CustomNotificationRecipients",
        // Singular, and never obsolete in v8 - v9 replaces it with the plural `CustomRecipients` list.
        // Matched exactly, so the surviving `CustomRecipients` does not hit this.
        "CustomRecipient",
        "IsReserved",
    };

    // Matched anywhere they are read or assigned. Neither name survives v9, and the exact-match keeps the
    // surviving plural `CustomRecipients` from colliding with the removed singular `CustomRecipient`.
    private static readonly IReadOnlySet<string> _removedOverrideDistinctiveMembers = new HashSet<string>(
        StringComparer.Ordinal
    )
    {
        "CustomNotificationRecipients",
        "CustomRecipient",
    };

    private readonly CSharpSourceScanner _scanner;

    public LegacyCorrespondenceCodeDetector(CSharpSourceScanner scanner)
    {
        _scanner = scanner;
    }

    public MigrationResult Detect()
    {
        var authorisationMatches = _scanner.Files.SelectMany(file =>
            CSharpSyntaxQueries
                .TypesImplementing(file, _removedAuthorisationTypes)
                .Concat(CSharpSyntaxQueries.TypeReferences(file, _removedAuthorisationTypes))
                .Concat(
                    CSharpSyntaxQueries.ObjectCreationsWithLambdaArgument(
                        file,
                        _payloadTypes,
                        PayloadAuthenticationArgumentIndex
                    )
                )
                // A token factory held in a field or property is indistinguishable from an already-migrated
                // CorrespondenceAuthenticationMethod without binding. Reported anyway: a needless warning
                // costs seconds, whereas staying silent here can hide the whole authorisation break from an
                // app that never writes the enum inline.
                .Concat(
                    CSharpSyntaxQueries.ObjectCreationsWithoutExpectedTypeInArgument(
                        file,
                        _payloadTypes,
                        PayloadAuthenticationArgumentIndex,
                        AuthenticationMethodType
                    )
                )
        );

        var droppedFieldMatches = _scanner.Files.SelectMany(file =>
            CSharpSyntaxQueries
                .InvokedMethods(file, _removedNoOpMethods)
                .Concat(CSharpSyntaxQueries.MemberReferences(file, _removedDistinctiveMembers))
                .Concat(CSharpSyntaxQueries.ObjectInitializerMembers(file, _droppedFieldOwners, _droppedFieldMembers))
                .Concat(CSharpSyntaxQueries.TypesImplementing(file, _removedDroppedFieldTypes))
                .Concat(CSharpSyntaxQueries.TypeReferences(file, _removedDroppedFieldTypes))
        );

        var recipientOverrideMatches = _scanner.Files.SelectMany(file =>
            CSharpSyntaxQueries
                .TypesImplementing(file, _removedOverrideTypes)
                .Concat(CSharpSyntaxQueries.TypeReferences(file, _removedOverrideTypes))
                .Concat(CSharpSyntaxQueries.InvokedMethods(file, _removedOverrideMethods))
                .Concat(CSharpSyntaxQueries.MemberReferences(file, _removedOverrideDistinctiveMembers))
                .Concat(
                    CSharpSyntaxQueries.ObjectInitializerMembers(
                        file,
                        _removedOverrideMemberOwners,
                        _removedOverrideMembers
                    )
                )
        );

        return WarnOnlyDetector.Combine(
            WarnOnlyDetector.Report(ApiAction.ReplaceAuthorisation, authorisationMatches),
            WarnOnlyDetector.Report(ApiAction.RemoveFields, droppedFieldMatches),
            WarnOnlyDetector.Report(ApiAction.UpdateRecipients, recipientOverrideMatches)
        );
    }
}
