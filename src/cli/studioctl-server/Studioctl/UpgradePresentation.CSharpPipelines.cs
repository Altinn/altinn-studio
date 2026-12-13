using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal static partial class UpgradePresentation
{
    private static IEnumerable<UpgradeMessage> PreviewMessages(UpgradeFinding finding)
    {
        var status = Status(finding);
        if (finding.Detail is BlockedPipeline blocked)
        {
            yield return new UpgradeMessage(BlockedComposition(blocked), status);
            yield break;
        }

        if (finding.Detail is not CSharpSites { Items: var sites })
            throw new InvalidDataException($"Missing C# sites for {finding.Code}.");
        if (finding.Code == "csharp.rewrite.preview.references")
        {
            // Keep the existing line and local text ordering at the command boundary.
            foreach (
                var entry in sites
                    .Select(site => (site.Location, Text: PipelineReferenceText(site)))
                    .OrderBy(entry => entry.Location.Line)
                    .ThenBy(entry => entry.Text, StringComparer.CurrentCulture)
            )
                yield return new UpgradeMessage($"{Location(entry.Location)}: {entry.Text}", status);
            yield break;
        }

        var site = sites[0];
        var location = $"{Location(site.Location)}: {site.Symbol}";
        var text = finding.Code switch
        {
            "csharp.rewrite.preview.rename" =>
                $"{site.Location.RelativePath}: {string.Join(", ", sites.Select(PipelineRenameText).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))}, as the current API names them.",
            "csharp.rewrite.preview.heldResult" when site is HeldPipelineResult held =>
                $"{Location(held.Location)}: {held.Type}.{held.Member} returned the {held.ReturnType} this code holds, so it was left as "
                    + $"it is. {held.Type}.{held.Replacement} returns a {held.Type}: keep what you read "
                    + "from the result in a variable of its own.",
            "csharp.rewrite.preview.docReferences" =>
                $"{site.Location.RelativePath}: doc comments name the previews' pipeline API, which the current one does not have, "
                    + "in code spans instead of references, with Finally as Stage and HandleReplies and ConcludeOnReplies "
                    + "as ExternalStage.",
            "csharp.rewrite.preview.appBuilder" =>
                $"{site.Location.RelativePath}: the app declares its own {PipelineApi.Builder}, which cannot be told apart "
                    + "from the Altinn one without a compilation of the app. If this file composes Altinn pipelines, "
                    + $"make {PipelineApi.DefineExecute} a void method that takes a {PipelineApi.ServiceTaskBuilder} "
                    + "and composes Stage and ExternalStage, and DefineStart, DefineEnd and DefineAbandon void "
                    + $"methods that take a {PipelineApi.LifecycleBuilder}, without Build().",
            "csharp.rewrite.preview.unknownVariant" or "csharp.rewrite.preview.bothVariants" =>
                $"{location} takes or returns a {PipelineApi.Builder}, and "
                    + (
                        finding.Code == "csharp.rewrite.preview.unknownVariant"
                            ? "nothing shows whether it composes a service task or a lifecycle phase"
                            : "it composes both a service task and a lifecycle phase"
                    )
                    + $". Give it {PipelineApi.ServiceTaskBuilder} for {PipelineApi.DefineExecute} or "
                    + $"{PipelineApi.LifecycleBuilder} for DefineStart, DefineEnd and DefineAbandon, one copy for "
                    + "each when both use it, and compose a service task's with Stage and ExternalStage.",
            "csharp.rewrite.preview.strayBuilder" =>
                $"{Location(site.Location)}: this {PipelineApi.Builder} is not a parameter or local of a "
                    + "method that composes a pipeline, so it cannot be given a variant. "
                    + $"Use {PipelineApi.ServiceTaskBuilder} for a service task's or {PipelineApi.LifecycleBuilder} for "
                    + "DefineStart, DefineEnd and DefineAbandon.",
            "csharp.rewrite.preview.emptyPhase" when site is PipelineStub stub =>
                $"{location} has no statements, so it returns no pipeline. Make it public void "
                    + $"Define{stub.Phase}({PipelineApi.LifecycleBuilder} pipeline) and compose its stages on pipeline.",
            "csharp.rewrite.preview.updateStub" when site is PipelineStub stub =>
                $"{location} was a port stub from an earlier upgrade. It takes a {PipelineApi.LifecycleBuilder} now, "
                    + $"and still stops the build until {stub.CallName} is ported to stages.",
            "csharp.rewrite.preview.compose" when site is PipelineEdit edit => PipelineEditText(location, edit),
            _ when site is PipelineStep step => PipelineStepText(
                finding.Code,
                step,
                sites.Count == 2 ? sites[1] : null
            ),
            _ => throw new InvalidDataException($"Unknown preview pipeline action {finding.Code}."),
        };
        yield return new UpgradeMessage(text, status);
    }

    private static string PipelineEditText(string location, PipelineEdit edit)
    {
        var renamed = edit.RenamedFinally ? ", with Finally as Stage" : "";
        var merged = edit.MergedExternalStages ? ", with each send and its reply handler as one ExternalStage" : "";
        return edit.Role switch
        {
            PipelineRole.Execute =>
                $"{location} takes a {PipelineApi.ServiceTaskBuilder} and returns nothing{renamed}{merged}.",
            PipelineRole.Phase => $"{location} takes a {PipelineApi.LifecycleBuilder} and returns nothing.",
            _ => $"{location} takes a {PipelineApi.Builder}.{edit.Variant}, as the pipelines it is part of"
                + $"{renamed}{merged}.",
        };
    }

    private static string BlockedComposition(BlockedPipeline blocked)
    {
        var location = $"{Location(blocked.Method.Location)}: {blocked.Method.Symbol}";
        return $"{location} has {string.Join("; ", blocked.Problems.Select(PipelineReason))}, so it was left as it is. "
            + (
                blocked.Variant == PipelineApi.LifecycleVariant
                    ? $"Make it take a {PipelineApi.LifecycleBuilder} and compose its stages with Stage, "
                        + "returning nothing, as in public void DefineEnd(PipelineBuilder.Lifecycle pipeline) "
                        + "=> pipeline.Stage(First).Stage(Second);"
                    : $"Make it take a {PipelineApi.ServiceTaskBuilder} and compose a stage with Stage and "
                        + "a send with its reply handler with ExternalStage, as in public void "
                        + "DefineExecute(PipelineBuilder.ServiceTask pipeline) => pipeline.ExternalStage(Send, "
                        + "OnReply, timeout: TimeSpan.FromDays(7), onTimeout: OnTimeout).Stage(Archive);"
            );
    }

    private static string PipelineReason(PipelineProblem problem)
    {
        var line = problem.Site.Line;
        var symbol = problem.Symbol;
        return problem.Constraint switch
        {
            PipelineConstraint.Build => $"Build() at line {line}",
            PipelineConstraint.LifecycleCall => $"{symbol} at line {line}",
            PipelineConstraint.ReturnedBuild => "Build(), which its callers return",
            PipelineConstraint.UnknownReceiver =>
                $"{symbol} at line {line} on something it cannot tell apart from the builder",
            PipelineConstraint.MethodGroup => $"{symbol} at line {line} as a method group",
            PipelineConstraint.Variant => $"a {PipelineApi.Builder} it cannot give a variant at line {line}",
            PipelineConstraint.PipelineType => $"a {symbol} at line {line}",
            PipelineConstraint.DisabledCode =>
                $"code disabled by a preprocessor directive at line {line} that names the previews' pipeline API",
            PipelineConstraint.ExpressionBody => "an expression body that is not a composed pipeline",
            PipelineConstraint.ExpressionDirectives =>
                "preprocessor directives in an expression body that is only Build()",
            PipelineConstraint.ReturnValue => $"a return at line {line} that is not a composed pipeline",
            PipelineConstraint.EarlyReturn => $"an early return at line {line} outside a block",
            PipelineConstraint.ReturnDirectives => $"preprocessor directives in the return at line {line}",
            PipelineConstraint.UsesClosedReason =>
                $"an onClosed at line {line} that uses its MailboxClosedReason, which onTimeout is not given",
            PipelineConstraint.NonLocalHandle =>
                $"{symbol} at line {line}, whose MailboxHandle is not the local a send declares",
            PipelineConstraint.UnmatchedHandler =>
                $"{symbol} at line {line}, whose MailboxHandle does not come from a send in this method",
            PipelineConstraint.AssignedHandle =>
                $"the send at line {line}, whose MailboxHandle goes to a variable declared elsewhere",
            PipelineConstraint.DiscardedHandle =>
                $"the send at line {line}, whose MailboxHandle is discarded, so that nothing handles its replies",
            PipelineConstraint.NoReplyHandler =>
                $"the send at line {line}, whose replies nothing in this method handles",
            PipelineConstraint.HandleInLambda => $"the MailboxHandle {symbol} used in a lambda at line {line}",
            PipelineConstraint.HandleArgument =>
                $"the MailboxHandle {symbol} passed to {problem.Expression} at line {line}",
            PipelineConstraint.StoredHandle => $"the MailboxHandle {symbol} stored at line {line}",
            PipelineConstraint.DelayedHandler when problem.Related is { } send =>
                $"{symbol} at line {line}, not directly after its send at line {send.Line}, where one ExternalStage would change when the send goes out",
            PipelineConstraint.MailboxOptions =>
                $"the MailboxOptions of the send at line {line}, whose timeout is not written in the call as "
                    + "new MailboxOptions { Timeout = ... }",
            PipelineConstraint.DifferentOptions when problem.Related is { } handler =>
                $"options at lines {line} and {handler.Line} that differ, where ExternalStage takes one for the send and each reply",
            PipelineConstraint.MissingArguments =>
                $"the send at line {line} and its {symbol}, whose arguments it cannot place",
            PipelineConstraint.DroppedTrivia when problem.Related is { } stage =>
                $"a comment or preprocessor directive at line {line} between the send at line {stage.Line} and its {symbol}, which one ExternalStage has no place for",
            _ => throw new InvalidDataException($"Unknown pipeline constraint {problem.Constraint}."),
        };
    }

    private static string PipelineStepText(string code, PipelineStep step, CSharpSite? related)
    {
        static string Description(PipelineStep target) =>
            target.Kind switch
            {
                PipelineStepKind.Stage => "stage",
                PipelineStepKind.Send => "send",
                PipelineStepKind.Reply => "reply handler",
                PipelineStepKind.Timeout => PipelineApi.OnTimeout,
                _ => throw new InvalidDataException($"Unknown step kind {target.Kind}."),
            };
        static string WithArticle(PipelineStep target) =>
            (target.Kind == PipelineStepKind.Timeout ? "an " : "a ") + Description(target);
        static string Shape(PipelineStep target) =>
            $"returns {target.Result}" + (target.DropsReason ? " and takes only the StageContext" : "");

        var at = Location(step.Location);
        var location = $"{at}: {step.Symbol}";
        var role = Description(step);
        var article = WithArticle(step);
        var shape = Shape(step);
        string Blocked(string reason, string instead) =>
            $"{location} {reason}, so its result type and parameters were not rewritten. {instead}.";
        string Shared(string member) =>
            Blocked(
                $"shares its signature with {member}",
                $"Make it, and each method that shares its signature, a method that {shape}"
            );

        return code switch
        {
            "csharp.rewrite.preview.step.update" => $"{location} {shape}, as {article} does now.",
            "csharp.rewrite.preview.step.unknown" =>
                $"{at}: the {role} passed here is not a lambda or a method the upgrade can find in the app, so it was not changed. "
                    + $"{char.ToUpperInvariant(article[0])}{article[1..]} {shape}.",
            "csharp.rewrite.preview.step.multipleRoles" when related is PipelineStep other => Blocked(
                $"is both {article} and {WithArticle(other)}, which return different results",
                $"Give each its own method: {article} {shape}, and {WithArticle(other)} {Shape(other)}"
            ),
            "csharp.rewrite.preview.step.otherUse" when related is not null => Blocked(
                $"is {article} and is also used at {Location(related.Location)}, where the upgrade cannot follow it",
                $"Give the {role} a method of its own that {shape}"
            ),
            "csharp.rewrite.preview.step.usesReason" => Blocked(
                "uses its MailboxClosedReason, which onTimeout is not given",
                $"Make it a method that {shape}: onTimeout runs when the timeout passes"
            ),
            "csharp.rewrite.preview.step.override" => Shared("the method it overrides"),
            "csharp.rewrite.preview.step.abstract" => Shared("its overrides"),
            "csharp.rewrite.preview.step.overridden" when related is not null => Shared(
                $"its override at {Location(related.Location)}"
            ),
            "csharp.rewrite.preview.step.interface" when related is not null => Shared(
                $"{related.Symbol}, which its type implements"
            ),
            _ => throw new InvalidDataException($"Unknown pipeline step {code}."),
        };
    }

    private static string PipelineRenameText(CSharpSite site) =>
        site switch
        {
            RenamedSymbol renamed => $"{renamed.Symbol} is {renamed.Replacement}",
            PipelineParameter { Rename: var argument } =>
                $"{argument.Method}'s {argument.Parameter} is {argument.Renamed}",
            _ => throw new InvalidDataException($"Unknown preview pipeline rename {site.GetType().Name}."),
        };

    private static string PipelineReferenceText(CSharpSite site) =>
        site switch
        {
            PipelineTypeChange { FactoryOnly: true } factory =>
                $"if this creates or holds a {factory.Symbol}, it has no public constructor now. {PipelineReplacementText(factory.Replacement)}.",
            PipelineTypeChange removed =>
                $"{removed.Symbol} was removed. {PipelineReplacementText(removed.Replacement)}.",
            RenamedSymbol renamed =>
                $"{renamed.Symbol} is {renamed.Replacement} now. Rename it in this code, which a preprocessor directive disables.",
            PipelineMember { Rename: var member } =>
                $"if this reads {member.Type}.{member.Member}, it is {member.Renamed} now.",
            PipelineParameter { Rename: var argument } =>
                $"if this calls {argument.Type}.{argument.Method}, its {argument.Parameter}: is {argument.Renamed}: now.",
            _ => throw new InvalidDataException($"Unknown preview pipeline reference {site.GetType().Name}."),
        };

    private static string PipelineReplacementText(PipelineReplacement replacement) =>
        replacement switch
        {
            PipelineReplacement.ComposeExternalStage =>
                "Compose the send and its reply handler as one ExternalStage(send, onReply, timeout: ..., onTimeout: ...)",
            PipelineReplacement.UseTimeout => "Give ExternalStage the timeout as timeout:",
            PipelineReplacement.UseStageContext =>
                "onTimeout takes only the StageContext, and runs when the timeout passes",
            PipelineReplacement.ReturnReplyResult => "A reply handler returns ServiceTaskReplyResult",
            PipelineReplacement.ReturnServiceTaskResult =>
                "A send returns ServiceTaskResult, and returns the result itself where it returned Conclude(result)",
            PipelineReplacement.ComposeServiceTask =>
                "DefineExecute returns nothing, and a method that composes part of it returns PipelineBuilder.ServiceTask",
            PipelineReplacement.ComposeLifecycle =>
                "DefineStart, DefineEnd and DefineAbandon return nothing, and a method that composes part of one "
                    + "returns PipelineBuilder.Lifecycle",
            PipelineReplacement.CreateEndTask =>
                $"Create the result with {PipelineApi.ServiceTaskResult}.{PipelineApi.EndTask}(action), and compare "
                    + $"results by value, as in result == {PipelineApi.ServiceTaskResult}.{PipelineApi.EndTask}(\"reject\")",
            PipelineReplacement.AwaitNextReply =>
                "A reply handler returns ServiceTaskReplyResult.AwaitNextReply(), and results compare by value, as in "
                    + "result == ServiceTaskReplyResult.AwaitNextReply()",
            PipelineReplacement.CreateFailedServiceTask =>
                $"Create it with {PipelineApi.ServiceTaskResult}.FailedPermanent or FailedRetryable, and hold it as "
                    + PipelineApi.ServiceTaskResult,
            PipelineReplacement.DeferServiceTask =>
                $"Create it with {PipelineApi.ServiceTaskResult}.Defer, and hold it as {PipelineApi.ServiceTaskResult}",
            PipelineReplacement.CreateSuccessfulHandler =>
                "Create it with HandlerResult.Success(), and hold it as HandlerResult",
            PipelineReplacement.CreateFailedHandler =>
                "Create it with HandlerResult.FailedPermanent or FailedRetryable, and hold it as HandlerResult",
            _ => throw new InvalidDataException($"Unknown pipeline replacement {replacement}."),
        };
}
