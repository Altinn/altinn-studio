using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Moves pipeline code written against an earlier v9 preview to the current API. The previews handed every
/// <c>Define</c> method one <c>PipelineBuilder</c>: a service task ended its pipeline with <c>Finally</c> or
/// <c>ConcludeOnReplies</c> and answered each mailbox-opening <c>Stage</c> through a <c>MailboxHandle</c>, and
/// <c>DefineStart</c>, <c>DefineEnd</c> and <c>DefineAbandon</c> returned <c>pipeline.Build()</c>. Now
/// <c>DefineExecute</c> takes <c>PipelineBuilder.ServiceTask</c>, where a send and its reply handler are one
/// <c>ExternalStage</c>, the lifecycle methods take <c>PipelineBuilder.Lifecycle</c>, and all of them return nothing.
/// </summary>
/// <remarks>
/// A port stub written by an earlier studioctl preview, <c>ProcessTaskPipeline DefineStart(PipelineBuilder)</c> with
/// an <c>#error</c> line and no statements, becomes the stub <see cref="ProcessTaskLifecycle"/> writes now. Runs
/// before that migration so that it counts the rewritten <c>Define</c> methods as the task's own.
/// </remarks>
internal sealed class PreviewPipelines : IMigration
{
    private static readonly HashSet<string> _anyTrigger = BuildAnyTriggers();

    private static HashSet<string> BuildAnyTriggers()
    {
        var set = new HashSet<string>(StringComparer.Ordinal) { PipelineApiNames.Builder };
        set.UnionWith(PreviewPipelineApi.RenamedTypes.Keys);
        set.UnionWith(PreviewPipelineApi.RemovedTypes.Keys);
        set.UnionWith(PreviewPipelineApi.CreatedByFactories.Keys);
        set.UnionWith(PreviewPipelineApi.RemovedBuilderMethods.Keys);
        foreach (var member in PreviewPipelineApi.RenamedMembers)
        {
            set.Add(member.Type);
            set.Add(member.Member);
        }
        foreach (var parameter in PreviewPipelineApi.RenamedParameters)
        {
            set.Add(parameter.Type);
            set.Add(parameter.Method);
            set.Add(parameter.Parameter);
        }
        return set;
    }

    public string Id => "csharp.previewPipelines";
    public string Name => "Pipelines from an earlier v9 preview";
    public string CleanMessage => "No pipelines from an earlier v9 preview to update";

    public void Define(MigrationBuilder migration)
    {
        var code = migration.Edits(V8Code.Files);
        migration.Runs(run =>
        {
            var files = run.Open(code);
            if (files.Count == 0)
                return;

            if (
                !files.Any(static file =>
                {
                    var index = CSharpFileIndex.Of(file.Root);
                    return index.HasAnyIdentifier(_anyTrigger) || index.HasDisabledText || index.HasXmlCref;
                })
            )
                return;

            var names = new PipelineTypeNames(files.Select(static file => file.Root));
            var csharpNames = CSharpNames.Of(files.Select(static file => file.Root));
            PreviewPipelineRenames.MarkHeldResults(files, names);

            var plannedFindings = new List<PlannedFinding>();
            var tellsBuildersApart = !names.AppDeclares(PipelineApiNames.Builder);
            var methods = new List<PipelineMethod>();
            var reported = new HashSet<SyntaxNode>();
            var leftAsItIs = new List<(CSharpFile File, SyntaxNode Node)>();

            foreach (var file in files)
            {
                run.Token.ThrowIfCancellationRequested();
                if (!CSharpFileIndex.Of(file.Root).HasIdentifier(PipelineApiNames.Builder))
                    continue;
                var found = file
                    .Root.DescendantNodes()
                    .OfType<MethodDeclarationSyntax>()
                    .Where(PipelinePlanner.TakesOrReturnsBuilder)
                    .ToList();
                if (found.Count > 0 && !tellsBuildersApart)
                {
                    var path = file.Path;
                    plannedFindings.Add(_ =>
                        Finding.Manual(
                            "csharp.rewrite.preview.appBuilder",
                            $"{path}: the app declares its own {PipelineApiNames.Builder}, which cannot be told apart "
                                + "from the Altinn one without a compilation of the app. If this file composes Altinn pipelines, "
                                + $"make {PipelineApiNames.DefineExecute} a void method that takes a {PipelineApiNames.ServiceTaskBuilder} "
                                + "and composes Stage and ExternalStage, and DefineStart, DefineEnd and DefineAbandon void "
                                + $"methods that take a {PipelineApiNames.LifecycleBuilder}, without Build().",
                            [new Evidence(path, 0, PipelineApiNames.Builder)]
                        )
                    );

                    leftAsItIs.AddRange(found.Select(method => (file, (SyntaxNode)method)));
                    continue;
                }

                methods.AddRange(
                    found.Select(method => new PipelineMethod(file, method, PipelinePlanner.RoleOf(method)))
                );
            }

            var rewriters = new Dictionary<PipelineMethod, PipelineMethodRewriter>();
            var stepRewrites = new List<(CSharpFile File, SyntaxNode Node, SyntaxNode Rewritten)>();
            var checkPendingTimeouts =
                methods.Count == 0
                && files.Any(static file => CSharpFileIndex.Of(file.Root).HasIdentifier(PipelineApiNames.ExternalStage))
                && files.Any(static file =>
                    CSharpFileIndex.Of(file.Root).HasIdentifier(PreviewPipelineApi.MailboxClosedReason)
                );
            if (methods.Count > 0 || checkPendingTimeouts)
            {
                var helpers = new PipelineHelperResolver(files, methods);
                foreach (var method in methods)
                    helpers.CollectBuilders(method);
                helpers.DecideVariants(methods);

                var steps = new PipelineStepTies(files, helpers, names);
                foreach (var method in methods)
                {
                    run.Token.ThrowIfCancellationRequested();
                    reported.Add(method.Method);
                    if (
                        PipelinePlanner.PlanMethod(method, helpers, steps, csharpNames, plannedFindings) is { } rewriter
                    )
                        rewriters[method] = rewriter;
                    else
                        leftAsItIs.Add((method.File, method.Method));
                }

                stepRewrites.AddRange(steps.Decide(plannedFindings));
            }

            foreach (var file in tellsBuildersApart ? files : [])
            {
                var index = CSharpFileIndex.Of(file.Root);
                if (index.HasIdentifier(PipelineApiNames.Builder) || index.HasDisabledText)
                    PipelinePlanner.ReportStrayBuilders(file, reported, plannedFindings);
            }

            var replacements = new Dictionary<CSharpFile, Dictionary<SyntaxNode, SyntaxNode>>();

            void Replace(CSharpFile file, SyntaxNode original, SyntaxNode replacement)
            {
                if (!replacements.TryGetValue(file, out var fileReplacements))
                {
                    fileReplacements = [];
                    replacements[file] = fileReplacements;
                }

                fileReplacements[original] = replacement;
            }

            foreach (var (method, rewriter) in rewriters)
            {
                run.Token.ThrowIfCancellationRequested();
                Replace(method.File, method.Method, rewriter.Rewrite(method.Method));
            }

            foreach (var (file, node, rewritten) in stepRewrites)
                Replace(file, node, rewritten);

            foreach (var (file, node) in leftAsItIs)
                Replace(file, node, node.WithAdditionalAnnotations(PipelineSyntax.LeftAsItIs));

            var imports = rewriters
                .GroupBy(pair => pair.Key.File)
                .ToDictionary(group => group.Key, group => group.SelectMany(pair => pair.Value.Imports).ToList());
            var updated = replacements.ToDictionary(
                pair => pair.Key,
                pair =>
                    UsingDirectives.Add(
                        pair.Key.Root.ReplaceNodes(pair.Value.Keys, (original, _) => pair.Value[original]),
                        imports.GetValueOrDefault(pair.Key) ?? []
                    )
            );
            var shift = PipelinePlanner.LocationShifter(
                replacements,
                updated.ToDictionary(
                    pair => pair.Key.Path.Value,
                    pair => pair.Value.Usings.Count - pair.Key.Root.Usings.Count,
                    StringComparer.Ordinal
                )
            );
            var findings = plannedFindings.Select(build => build(shift)).ToList();
            foreach (var (file, root) in updated)
            {
                run.Token.ThrowIfCancellationRequested();
                file.Update(root);
            }

            foreach (var file in tellsBuildersApart ? files : [])
            {
                run.Token.ThrowIfCancellationRequested();
                PreviewPipelineRenames.RewriteDocReferences(file, names, findings);
            }

            foreach (var file in files)
            {
                run.Token.ThrowIfCancellationRequested();
                PreviewPipelineRenames.RenameEverywhere(file, names, findings);
            }

            foreach (var file in files)
            {
                run.Token.ThrowIfCancellationRequested();
                PreviewPipelineRenames.ReportLeftovers(file, names, findings);
            }

            foreach (var finding in findings)
                run.Report(finding);
        });
    }
}
