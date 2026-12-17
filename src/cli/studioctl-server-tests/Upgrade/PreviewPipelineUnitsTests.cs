using System.Text.RegularExpressions;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Studioctl.Tests.Upgrade;

/// <summary>Unit tests for the standalone preview pipeline rewrite units and public API constants.</summary>
public sealed partial class PreviewPipelineUnitsTests
{
    private static CSharpFile Parse(string path, string code) =>
        new(
            AppPath.Parse(path),
            V8Code.Files,
            CSharpDocument.Read(System.Text.Encoding.UTF8.GetBytes(code)),
            CSharpSyntaxTree
                .ParseText(code, cancellationToken: TestContext.Current.CancellationToken)
                .GetCompilationUnitRoot(TestContext.Current.CancellationToken),
            null
        );

    /// <summary>
    /// The names the upgrade writes are in the App library's public API, and the previews' names it renames or reports
    /// are not, as the library's public API snapshot lists them.
    /// </summary>
    [Fact]
    public void PipelineNames_TheUpgradeWritesAndReplaces_MatchTheAppLibrarysPublicApi()
    {
        var snapshot = Path.Combine(AppContext.BaseDirectory, "Upgrade", "TestData", "AppCorePublicApi.txt");
        Assert.True(
            File.Exists(snapshot),
            "The App library's public API snapshot is copied next to the tests from src/App/backend/test, which this "
                + "checkout does not have."
        );
        var types = PublicTypes(File.ReadAllText(snapshot));
        var process = PipelineApiNames.Namespace + ".";
        IReadOnlyList<string> Members(string type) =>
            types.TryGetValue(process + type, out var members) ? members : throw new KeyNotFoundException(type);
        bool HasMember(string type, string member) => Members(type).Any(line => MemberName(line) == member);
        string Declaration(string type, string member) => Members(type).Single(line => MemberName(line) == member);

        var serviceTask = PipelineApiNames.ServiceTaskBuilder;
        var lifecycle = PipelineApiNames.LifecycleBuilder;
        Assert.True(HasMember(serviceTask, PipelineApiNames.Stage));
        Assert.True(HasMember(lifecycle, PipelineApiNames.Stage));
        var externalStage = Declaration(serviceTask, PipelineApiNames.ExternalStage);
        Assert.All(
            [PipelineApiNames.Timeout, PipelineApiNames.OnTimeout, PipelineApiNames.Options],
            parameter => Assert.Contains($" {parameter} = ", externalStage, StringComparison.Ordinal)
        );
        Assert.Contains(
            $"{PipelineApiNames.DefineExecute}({process}{serviceTask} ",
            Declaration("IServiceTask", PipelineApiNames.DefineExecute),
            StringComparison.Ordinal
        );
        Assert.All(
            [PipelineApiNames.StageResult, PipelineApiNames.ServiceTaskResult, PipelineApiNames.ServiceTaskReplyResult],
            type => Assert.True(types.ContainsKey(process + type), type)
        );

        foreach (var (removed, now) in PreviewPipelineApi.RemovedBuilderMethods)
        {
            Assert.False(HasMember(PipelineApiNames.Builder, removed) || HasMember(serviceTask, removed), removed);
            Assert.False(HasMember(lifecycle, removed), removed);
            Assert.True(now is null || HasMember(serviceTask, now), now);
        }

        foreach (var removed in PreviewPipelineApi.RemovedTypes.Keys)
            Assert.False(types.ContainsKey(process + removed), removed);

        foreach (var (previewName, name) in PreviewPipelineApi.RenamedTypes)
        {
            Assert.False(types.ContainsKey(process + previewName), previewName);
            Assert.True(types.ContainsKey(process + name), name);
        }

        foreach (var (type, member, renamed, _, _) in PreviewPipelineApi.RenamedMembers)
        {
            Assert.False(HasMember(type, member), $"{type}.{member}");
            Assert.True(HasMember(type, renamed), $"{type}.{renamed}");
        }

        foreach (var (type, method, parameter, renamed) in PreviewPipelineApi.RenamedParameters)
        {
            var declaration = Declaration(type, method);
            Assert.Contains($" {renamed},", declaration, StringComparison.Ordinal);
            Assert.DoesNotContain($" {parameter}", declaration, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void HelperResolver_DecidesVariantsThroughExtensionsAndStaticHelpers()
    {
        var file = Parse(
            "App/logic/Task.cs",
            """
            public static class Ext
            {
                public static PipelineBuilder WithArchive(this PipelineBuilder p) => p.Stage(Archive);
                public static PipelineBuilder WithAudit(PipelineBuilder p) => p.Stage(Audit);
            }

            public class MyTask
            {
                public ServiceTaskPipeline DefineExecute(PipelineBuilder p) => p.WithArchive().Finally(Done);
                public ProcessTaskPipeline DefineEnd(PipelineBuilder p) => Ext.WithAudit(p).Build();
            }
            """
        );

        var methods = file
            .Root.DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Where(PipelinePlanner.TakesOrReturnsBuilder)
            .Select(m => new PipelineMethod(file, m, PipelinePlanner.RoleOf(m)))
            .ToList();
        var resolver = new PipelineHelperResolver([file], methods);
        foreach (var method in methods)
            resolver.CollectBuilders(method);
        resolver.DecideVariants(methods);

        var archive = methods.Single(m => m.Method.Identifier.ValueText == "WithArchive");
        var audit = methods.Single(m => m.Method.Identifier.ValueText == "WithAudit");
        Assert.Equal([PipelineApiNames.ServiceTaskVariant], archive.Variants);
        Assert.Equal([PipelineApiNames.LifecycleVariant], audit.Variants);
    }

    [Fact]
    public void ExternalStages_ExtractsTimeoutFromExplicitAndTargetTypedMailboxOptions()
    {
        var explicitExpr = SyntaxFactory.ParseExpression("new MailboxOptions { Timeout = TimeSpan.FromHours(2) }");
        var implicitExpr = SyntaxFactory.ParseExpression("new() { Timeout = TimeSpan.FromMinutes(5) }");
        var variableExpr = SyntaxFactory.ParseExpression("_mailbox");

        Assert.Equal("TimeSpan.FromHours(2)", PipelineExternalStages.TimeoutInPlace(explicitExpr)?.ToString());
        Assert.Equal("TimeSpan.FromMinutes(5)", PipelineExternalStages.TimeoutInPlace(implicitExpr)?.ToString());
        Assert.Null(PipelineExternalStages.TimeoutInPlace(variableExpr));
    }

    [Fact]
    public void StepRewriter_UnwrapsConcludeAndDropsUnusedReasonParameter()
    {
        var file = Parse(
            "App/logic/Steps.cs",
            """
            public class Steps
            {
                private Task<ServiceTaskOpeningStageResult> Send(StageContext ctx, ServiceTaskMailbox mb) =>
                    Task.FromResult(ServiceTaskOpeningStageResult.Conclude(ServiceTaskResult.Success("ok")));

                private Task<StageResult> OnClosed(StageContext ctx, MailboxClosedReason reason) =>
                    Task.FromResult(StageResult.Completed());
            }
            """
        );
        var names = new PipelineTypeNames([file.Root]);
        var send = file
            .Root.DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Single(m => m.Identifier.ValueText == "Send");
        var onClosed = file
            .Root.DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Single(m => m.Identifier.ValueText == "OnClosed");

        var rewrittenSend = new PipelineStepRewriter(PipelineStepRole.Send, names).Rewrite(send).ToFullString();
        var rewrittenTimeout = new PipelineStepRewriter(PipelineStepRole.CarryOnTimeout, names)
            .Rewrite(onClosed)
            .ToFullString();

        Assert.Contains("Task<ServiceTaskResult> Send(", rewrittenSend, StringComparison.Ordinal);
        Assert.Contains("Task.FromResult(ServiceTaskResult.Success(\"ok\"))", rewrittenSend, StringComparison.Ordinal);
        Assert.Contains(
            "Task<ServiceTaskResult> OnClosed(StageContext ctx)",
            rewrittenTimeout,
            StringComparison.Ordinal
        );
        Assert.Contains("ServiceTaskResult.Completed()", rewrittenTimeout, StringComparison.Ordinal);
    }

    [Fact]
    public void Renames_RenamesTypesMembersParametersAndLeavesHeldResults()
    {
        var file = Parse(
            "App/logic/Relay.cs",
            """
            public sealed class Relay(IServiceTaskReplyForwarder forwarder)
            {
                public Task Forward(ServiceTaskMailbox mailbox) =>
                    forwarder.ForwardReply(mailboxId: mailbox.Id, "t", "{}", "k");

                public ServiceTaskResult Done()
                {
                    var held = ServiceTaskResult.Success("reject");
                    return ServiceTaskResult.Success("accept");
                }
            }
            """
        );
        var names = new PipelineTypeNames([file.Root]);
        var findings = new List<Finding>();

        PreviewPipelineRenames.MarkHeldResults([file], names);
        PreviewPipelineRenames.RenameEverywhere(file, names, findings);

        var text = file.Root.ToFullString();
        Assert.Contains("ReplyAddress mailbox", text, StringComparison.Ordinal);
        Assert.Contains("replyAddressId: mailbox.Id", text, StringComparison.Ordinal);
        Assert.Contains("var held = ServiceTaskResult.Success(\"reject\");", text, StringComparison.Ordinal);
        Assert.Contains("return ServiceTaskResult.EndTask(\"accept\");", text, StringComparison.Ordinal);
        Assert.Contains(findings, f => f.Code == "csharp.rewrite.preview.heldResult" && f.Kind == FindingKind.Manual);
        Assert.Contains(findings, f => f.Code == "csharp.rewrite.preview.rename" && f.Kind == FindingKind.Changed);
    }

    private static Dictionary<string, List<string>> PublicTypes(string snapshot)
    {
        var types = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var nesting = new List<string>();
        var namespaceName = "";
        foreach (var line in snapshot.ReplaceLineEndings("\n").Split('\n'))
        {
            if (line.StartsWith("namespace ", StringComparison.Ordinal))
            {
                namespaceName = line["namespace ".Length..];
                nesting.Clear();
                continue;
            }

            var depth = (line.Length - line.TrimStart().Length) / 4;
            if (depth == 0 || line.Trim() is "{" or "}" || line.TrimStart().StartsWith('['))
                continue;

            if (TypeDeclaration().Match(line) is { Success: true } type)
            {
                nesting.RemoveRange(depth - 1, nesting.Count - depth + 1);
                nesting.Add(type.Groups["name"].Value);
                types[$"{namespaceName}.{string.Join('.', nesting)}"] = [];
            }
            else if (depth > 1 && depth - 1 <= nesting.Count)
            {
                types[$"{namespaceName}.{string.Join('.', nesting.Take(depth - 1))}"].Add(line.Trim());
            }
        }

        return types;
    }

    private static string? MemberName(string line) =>
        MemberDeclaration().Match(line) is { Success: true } member ? member.Groups["name"].Value : null;

    [GeneratedRegex(@"^\s*public (?:\w+ )*(?:class|interface|enum|struct) (?<name>\w+)", RegexOptions.CultureInvariant)]
    private static partial Regex TypeDeclaration();

    [GeneratedRegex(
        @"(?<name>\w+)(?:<[^()]*>)?\(|(?<name>\w+) \{ (?:get|set|init)|^(?<name>\w+) = ",
        RegexOptions.CultureInvariant
    )]
    private static partial Regex MemberDeclaration();
}
