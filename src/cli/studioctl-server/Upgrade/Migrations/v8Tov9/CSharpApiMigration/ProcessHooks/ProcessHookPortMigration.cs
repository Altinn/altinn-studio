using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration.ProcessHooks;

/// <summary>
/// Moves the app's v8 process hooks to the v9 handlers: <c>IProcessTaskStart</c>, <c>IProcessTaskEnd</c>,
/// <c>IProcessTaskAbandon</c> and <c>IProcessEnd</c> implementations to <c>IOnTaskStartingHandler</c>,
/// <c>IOnTaskEndingHandler</c>, <c>IOnTaskAbandoningHandler</c> and <c>IOnProcessEndedHandler</c>, with a task filter
/// and their registrations in place.
/// </summary>
/// <remarks>
/// v9 rejects direct writes to Storage during a process transition. Leave hooks that reach Storage for a
/// separate migration to the instance data mutator. The removed-API check reports the remaining v8 hooks.
///
/// Plan all edits against the v8 compilation before changing any files.
/// </remarks>
internal sealed class ProcessHookPortMigration(CSharpSourceScanner scanner)
{
    public MigrationResult Migrate(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Snapshot: Update replaces list entries, which would invalidate a live enumerator.
        var files = scanner.Files.ToArray();
        if (
            files.Select(static file => file.SemanticModel).OfType<SemanticModel>().FirstOrDefault() is not { } anyModel
        )
        {
            return new MigrationResult();
        }

        var compilation = anyModel.Compilation;
        var reach = new StorageCallReach(compilation);
        var calls = AppCalls(files);
        var edits = new PortEdits();
        var reports = new List<PortReport>();
        var registrations = HookRegistrations.Find(files, HookFamily.RemovedHooks);
        var candidates = TaskHookPort
            .Find(files, reach, calls)
            .Concat(ProcessEndedPort.Find(files, reach, calls))
            .ToList();
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var candidate in candidates)
        {
            if (candidate.BlockedBy is { } reason)
            {
                reports.Add(
                    PortReport.Located(
                        candidate.Hook.File,
                        candidate.Hook.TypeDeclaration,
                        UpgradeFindingKind.Manual,
                        NotPorted(candidate.Hook, reason)
                    )
                );
            }
        }

        var ported = candidates.Where(static candidate => candidate.IsPortable).ToList();
        foreach (var candidate in ported)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PlanPort(
                candidate,
                registrations,
                // A class that implements more than one task hook needs a filter per interface.
                ported.Count(other =>
                    other.Hook.Family.FiltersTasks
                    && SymbolEqualityComparer.Default.Equals(other.Hook.Type, candidate.Hook.Type)
                ) > 1,
                edits,
                reports
            );
        }

        edits.Apply(scanner);
        return new MigrationResult([
            .. reports
                .OrderBy(static report => report.Path, StringComparer.Ordinal)
                .ThenBy(static report => report.Line)
                .Select(static report => report.Finding),
        ]);
    }

    private static void PlanPort(
        HookCandidate candidate,
        IReadOnlyList<HookRegistration> registrations,
        bool explicitFilter,
        PortEdits edits,
        List<PortReport> reports
    )
    {
        var hook = candidate.Hook;
        if (hook.Declaration is not { } method || hook.V8BaseType is not { } baseType)
        {
            throw new InvalidOperationException("A portable hook is declared in the app and names the interface.");
        }

        var family = hook.Family;
        var file = edits.For(hook.File);
        var ported = HookMethodPort.Rewrite(
            hook,
            candidate.Tasks,
            explicitFilter,
            SyntaxEditing.LineEnding(hook.File.Root)
        );
        if (ported.ShouldRunForTask is { } filter)
        {
            file.InsertBefore(method, filter);
        }

        file.Replace(method, ported.Rewritten);
        const string retryWarning =
            "A retry runs the whole hook again. All handlers in the step share the same StepId. "
            + "Build each outbound call's idempotency key from StepId and a stable name unique across handlers.";
        var guidance =
            family == HookFamily.ProcessEnded
                ? "The process has already ended when this hook runs. A failure cannot prevent it from ending. "
                    + "Validate user input before the final transition is accepted. "
                    + retryWarning
                : retryWarning;
        file.Replace(
            baseType,
            SyntaxFactory
                .SimpleBaseType(GeneratedTypeReferenceFinalizer.Reference(family.V9Interface))
                .WithTriviaFrom(baseType)
        );
        foreach (var category in hook.LoggerCategories())
        {
            file.Replace(
                category,
                GeneratedTypeReferenceFinalizer.Reference(family.V9Interface).WithTriviaFrom(category)
            );
        }
        reports.Add(
            PortReport.Located(
                hook.File,
                hook.TypeDeclaration,
                UpgradeFindingKind.Warning,
                $"{hook.Type.Name} now implements {family.V9InterfaceName}. {guidance}"
            )
        );
        foreach (var thrown in HookMethodPort.Throws(method))
        {
            reports.Add(
                PortReport.Located(
                    hook.File,
                    thrown,
                    UpgradeFindingKind.Warning,
                    $"{hook.Type.Name} throws here. "
                        + "If the exception escapes, v9 discards the step's pending changes and may retry it. "
                        + "Use a task validator to reject invalid input before the transition is accepted. "
                        + "Reserve HandlerResult.FailedPermanent(message) for permanent technical failures."
                )
            );
        }

        var registered = false;
        var registeredTypes = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var registration in registrations.Where(hook.IsRegisteredBy))
        {
            registered = true;
            // Replace the service types, not the entire invocation. Chained registrations share syntax nodes.
            foreach (var serviceType in registration.ServiceTypes)
            {
                edits
                    .For(registration.File)
                    .Replace(
                        serviceType,
                        GeneratedTypeReferenceFinalizer.Reference(family.V9Interface).WithTriviaFrom(serviceType)
                    );
            }

            if (registration.RegistersByType && registration.Implementation is { } type && !registeredTypes.Add(type))
            {
                reports.Add(
                    PortReport.Located(
                        registration.File,
                        registration.Invocation,
                        UpgradeFindingKind.Manual,
                        $"check the registrations of {type.Name} as {family.V9InterfaceName}. "
                            + "v9 cannot start if the same class is registered by type more than once for this hook."
                    )
                );
            }
            else
            {
                reports.Add(
                    PortReport.Located(
                        registration.File,
                        registration.Invocation,
                        UpgradeFindingKind.Warning,
                        $"registered {registration.Implementation?.Name} as {family.V9InterfaceName}."
                    )
                );
            }
        }

        if (!registered)
        {
            reports.Add(
                PortReport.Located(
                    hook.File,
                    hook.TypeDeclaration,
                    UpgradeFindingKind.Info,
                    $"No registration of {hook.Type.Name} was found."
                )
            );
        }
    }

    private static string NotPorted(HookImplementation hook, string reason)
    {
        var family = hook.Family;
        var members = family.FiltersTasks ? "ShouldRunForTask(taskId) and Execute(context)" : "Execute(context)";
        return $"{hook.Type.Name} implements {family.V8InterfaceName}, which v9 removed, and was not ported: {reason}. "
            + $"Move the code to {family.V9InterfaceName}: {members}, with instance data from "
            + "context.InstanceDataMutator.";
    }

    /// <summary>Where the app calls each of its own methods, the first call of each.</summary>
    private static Dictionary<IMethodSymbol, string> AppCalls(IReadOnlyList<ScannedCSharpFile> files)
    {
        var calls = new Dictionary<IMethodSymbol, string>(SymbolEqualityComparer.Default);
        foreach (var file in files)
        {
            if (file.SemanticModel is not { } model)
            {
                continue;
            }

            foreach (var invocation in file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (model.GetSymbolInfo(invocation).Symbol is IMethodSymbol method)
                {
                    calls.TryAdd(
                        (method.ReducedFrom ?? method).OriginalDefinition,
                        $"{PortReport.DisplayPath(file.RelativePath)}:{file.At(invocation).Line}"
                    );
                }
            }
        }

        return calls;
    }
}

/// <summary>
/// A v8 hook the app implements, and whether the port moves it: not when something blocks it
/// (<see cref="BlockedBy"/>, which is reported), nor when its code calls Storage, which the rewrite of Storage calls
/// takes on.
/// </summary>
/// <param name="Tasks">The tasks the hook does anything for, for a family with a task filter.</param>
internal sealed record HookCandidate(HookImplementation Hook, string? BlockedBy, bool CallsStorage, TaskIds Tasks)
{
    public bool IsPortable => BlockedBy is null && !CallsStorage;

    public static HookCandidate Blocked(HookImplementation hook, string reason) =>
        new(hook, reason, false, TaskIds.Every);

    /// <summary>Why the hook cannot be moved, the base list entry it needs included; <c>null</c> when it can.</summary>
    public static string? BlockingReason(HookImplementation hook, IReadOnlyDictionary<IMethodSymbol, string> calls)
    {
        var reason = HookMethodPort.BlockingReason(hook, calls);
        if (reason is not null || hook.V8BaseType is not null)
        {
            return reason;
        }

        return hook.TypeDeclaration.Modifiers.Any(SyntaxKind.PartialKeyword)
            ? "the hook interface is not on the same partial declaration as the method"
            : $"it gets {hook.Family.V8InterfaceName} from another type, which must change with it";
    }
}

/// <summary>A message of the port, with the place it is about, by which the messages are sorted.</summary>
internal sealed record PortReport(string Path, int Line, UpgradeFinding Finding)
{
    public static PortReport Located(ScannedCSharpFile file, SyntaxNode node, UpgradeFindingKind kind, string text)
    {
        var location = file.At(node);
        return Anchored(file, node, kind, $"{DisplayPath(location.RelativePath)}:{location.Line}: {text}");
    }

    public static PortReport Anchored(ScannedCSharpFile file, SyntaxNode node, UpgradeFindingKind kind, string text)
    {
        var location = file.At(node);
        return new(
            DisplayPath(location.RelativePath),
            location.Line,
            new UpgradeFinding("csharp.processHooks", kind, text, [location.Evidence()])
        );
    }

    /// <summary>A relative path as the reports show it, with <c>/</c> between folders on every OS.</summary>
    public static string DisplayPath(string relativePath) => relativePath.Replace('\\', '/');
}

/// <summary>The port's edits of every file, applied once everything is planned.</summary>
internal sealed class PortEdits
{
    private readonly Dictionary<ScannedCSharpFile, FileEdits> _files = [];

    public FileEdits For(ScannedCSharpFile file)
    {
        if (!_files.TryGetValue(file, out var edits))
        {
            _files[file] = edits = new FileEdits();
        }

        return edits;
    }

    public void Apply(CSharpSourceScanner scanner)
    {
        foreach (var (file, edits) in _files)
        {
            scanner.Update(file, edits.Apply(file.Root));
        }
    }
}

/// <summary>
/// The edits of one file, made on the nodes of its tree as it was when they were planned: insertions, then
/// replacements from the innermost out (a replacement that takes the current node sees what is inside it already
/// edited), then removals of whole lines.
/// </summary>
internal sealed class FileEdits
{
    private readonly List<(SyntaxNode Target, Func<SyntaxNode, SyntaxNode> Replace)> _replacements = [];
    private readonly List<(SyntaxNode Target, SyntaxNode Node)> _before = [];
    private readonly List<SyntaxNode> _removals = [];

    public void Replace(SyntaxNode target, SyntaxNode replacement) => _replacements.Add((target, _ => replacement));

    public void Replace(SyntaxNode target, Func<SyntaxNode, SyntaxNode> replace) =>
        _replacements.Add((target, replace));

    public void InsertBefore(SyntaxNode target, SyntaxNode node) => _before.Add((target, node));

    public void RemoveLine(SyntaxNode target) => _removals.Add(target);

    public CompilationUnitSyntax Apply(CompilationUnitSyntax root)
    {
        var targets = _replacements
            .Select(static edit => edit.Target)
            .Concat(_before.Select(static edit => edit.Target))
            .Concat(_removals)
            .Distinct()
            .ToList();
        root = root.TrackNodes(targets);
        foreach (var (target, node) in _before)
        {
            root = root.InsertNodesBefore(Current(root, target), [node]);
        }

        foreach (
            var (target, replace) in _replacements.OrderByDescending(static edit => edit.Target.Ancestors().Count())
        )
        {
            var current = Current(root, target);
            root = root.ReplaceNode(current, replace(current));
        }

        return _removals.Count == 0
            ? root
            : SyntaxEditing.RemoveLines(root, [.. _removals.Select(target => Current(root, target))]);
    }

    private static SyntaxNode Current(CompilationUnitSyntax root, SyntaxNode target) =>
        root.GetCurrentNode(target) ?? throw new InvalidOperationException("Lost track of a node to edit.");
}
