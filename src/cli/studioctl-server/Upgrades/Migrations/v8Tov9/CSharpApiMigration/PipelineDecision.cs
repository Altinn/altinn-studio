using Altinn.Studio.Common.Domain;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

internal enum PipelineRole
{
    Execute,
    Phase,
    Helper,
}

internal sealed record PipelineEdit(
    CSharpLocation Location,
    string Symbol,
    PipelineRole Role,
    string Variant,
    bool RenamedFinally,
    bool MergedExternalStages
) : CSharpSite(Location, Symbol);

internal sealed record PipelineStub(CSharpLocation Location, string Symbol, string Phase, string? CallName = null)
    : CSharpSite(Location, Symbol);

/// <summary>All blockers for a composition travel together because the method is rewritten as a unit.</summary>
internal sealed record BlockedPipeline(CSharpSite Method, string Variant, ValueList<PipelineProblem> Problems)
    : UpgradeDetail
{
    internal UpgradeFinding Manual() =>
        UpgradeFinding.Manual(
            "csharp.rewrite.preview.blockedComposition",
            this,
            Method.Symbol,
            [.. Evidence().Distinct()]
        );

    private IEnumerable<UpgradeEvidence> Evidence()
    {
        yield return Method.Location.Evidence(Method.Symbol);
        foreach (var problem in Problems)
        {
            yield return problem.Site.Evidence(problem.Symbol);
            if (problem.Related is { } other)
                yield return other.Evidence();
        }
    }

    internal BlockedPipeline MapLocations(Func<CSharpLocation, CSharpLocation> map) =>
        this with
        {
            Method = Method with { Location = map(Method.Location) },
            Problems =
            [
                .. Problems.Select(problem =>
                    problem with
                    {
                        Site = map(problem.Site),
                        Related = problem.Related is { } other ? map(other) : null,
                    }
                ),
            ],
        };
}

/// <summary>A constraint on the composition, optionally involving a second site such as a send and a reply.
/// An app expression can be shown locally but never becomes an evidence symbol.</summary>
internal sealed record PipelineProblem(
    PipelineConstraint Constraint,
    CSharpLocation Site,
    string Symbol = "",
    CSharpLocation? Related = null,
    string? Expression = null
);

internal enum PipelineConstraint
{
    Build,
    LifecycleCall,
    ReturnedBuild,
    UnknownReceiver,
    MethodGroup,
    Variant,
    PipelineType,
    DisabledCode,
    ExpressionBody,
    ExpressionDirectives,
    ReturnValue,
    EarlyReturn,
    ReturnDirectives,
    UsesClosedReason,
    NonLocalHandle,
    UnmatchedHandler,
    AssignedHandle,
    DiscardedHandle,
    NoReplyHandler,
    HandleInLambda,
    HandleArgument,
    StoredHandle,
    DelayedHandler,
    MailboxOptions,
    DifferentOptions,
    MissingArguments,
    DroppedTrivia,
}

internal enum PipelineStepKind
{
    Stage,
    Send,
    Reply,
    Timeout,
}

internal sealed record PipelineStep(
    CSharpLocation Location,
    string Symbol,
    PipelineStepKind Kind,
    string Result,
    bool DropsReason
) : CSharpSite(Location, Symbol);

internal sealed record HeldPipelineResult(
    CSharpLocation Location,
    string Type,
    string Member,
    string Replacement,
    string ReturnType
) : CSharpSite(Location, $"{Type}.{Member}");

internal sealed record PipelineTypeChange(
    CSharpLocation Location,
    string Symbol,
    PipelineReplacement Replacement,
    bool FactoryOnly = false
) : CSharpSite(Location, Symbol);

internal sealed record PipelineMember(CSharpLocation Location, PreviewPipelineMigration.MemberRename Rename)
    : CSharpSite(Location, $"{Rename.Type}.{Rename.Member}");

internal sealed record PipelineParameter(CSharpLocation Location, PreviewPipelineMigration.ParameterRename Rename)
    : CSharpSite(Location, $"{Rename.Type}.{Rename.Method}");

internal enum PipelineReplacement
{
    ComposeExternalStage,
    UseTimeout,
    UseStageContext,
    ReturnReplyResult,
    ReturnServiceTaskResult,
    ComposeServiceTask,
    ComposeLifecycle,
    CreateEndTask,
    AwaitNextReply,
    CreateFailedServiceTask,
    DeferServiceTask,
    CreateSuccessfulHandler,
    CreateFailedHandler,
}
