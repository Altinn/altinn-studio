using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Cli.Upgrade.V8ToV9.Hooks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

internal sealed class ProcessHooks : IMigration
{
    private static readonly HashSet<string> _diRegistrationMethods = new(StringComparer.Ordinal)
    {
        "AddTransient",
        "AddScoped",
        "AddSingleton",
        "TryAddTransient",
        "TryAddScoped",
        "TryAddSingleton",
    };

    public string Id => "csharp.processHooks";
    public string Name => "Process hooks and Storage calls";
    public string CleanMessage => "No v8 process hooks or Storage calls to port";

    public void Define(MigrationBuilder migration)
    {
        var code = migration.Edits(V8Code.Files);
        var metadata = migration.Reads(FormsAppFiles.Metadata);
        var process = migration.Reads(FormsAppFiles.Process);
        var projects = migration.ReadsSource(
            new AppFileSet<Altinn.Studio.Common.Domain.App.ProjectFileDocument>(
                "App/*.csproj",
                Altinn.Studio.Common.Domain.App.ProjectFileDocument.TryParse
            )
        );
        migration.Runs(run =>
        {
            var files = run.Open(code).Where(f => f.Semantics != null).ToArray();
            if (files.Length == 0)
            {
                run.Report(
                    Finding.Unchanged(
                        "csharp.rewrite.hooksNotPorted",
                        "Not ported without the app's v8 compilation. The removed APIs are listed below."
                    )
                );
                return;
            }
            var changes = new Changes(files);
            var rawHooks = Hook.Find(files).ToList();
            var hookMethods =
                rawHooks.Count > 0 ? rawHooks.Select(h => h.Method.Name).ToHashSet(StringComparer.Ordinal) : null;
            var registrations = new List<Registration>();
            var calls = new Dictionary<IMethodSymbol, string>(SymbolEqualityComparer.Default);
            foreach (var file in files)
            {
                run.Token.ThrowIfCancellationRequested();
                var index = CSharpFileIndex.Of(file.Root);
                var hasDi = index.HasAnyIdentifier(_diRegistrationMethods);
                var hasHookCall = hookMethods is not null && index.HasAnyIdentifier(hookMethods);
                if (!hasDi && !hasHookCall)
                    continue;
                foreach (var call in file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
                {
                    // A parenthesized method group has no simple name here. Let the compiler resolve it.
                    var name = ApiUses.Method(call)?.Identifier.ValueText;
                    var checkDi = hasDi && (name is null || _diRegistrationMethods.Contains(name));
                    var checkCall = hasHookCall && (name is null || hookMethods?.Contains(name) == true);
                    if (!checkDi && !checkCall)
                        continue;
                    if (file.Semantics?.GetSymbolInfo(call).Symbol is not IMethodSymbol method)
                        continue;
                    if (checkCall)
                        calls.TryAdd(
                            (method.ReducedFrom ?? method).OriginalDefinition,
                            $"{file.Path.Value[4..]}:{CSharpFile.Line(call)}"
                        );
                    if (
                        checkDi
                        && method.ContainingNamespace?.Name is "DependencyInjection" or "Extensions"
                        && Registration.From(file, call) is { } registration
                    )
                        registrations.Add(registration);
                }
            }
            var hooks = new List<Hook>();
            foreach (var hook in rawHooks)
            {
                if (hook.Obstacle(calls) is not { } reason)
                {
                    hooks.Add(hook);
                    continue;
                }
                var members = hook.Contract.Task ? "ShouldRunForTask(taskId) and Execute(context)" : "Execute(context)";
                changes.Report(
                    hook.Source,
                    hook.Owner,
                    FindingKind.Manual,
                    $"{hook.Type.Name} implements {hook.Contract.Old}, which v9 removed, and was not ported: {reason}. "
                        + $"Move the code to {hook.Contract.Handler}: {members}, with instance data from context.InstanceDataMutator."
                );
            }
            var config = new Configuration(
                run.Read(metadata)?.Document,
                run.Read(process)?.Document,
                run.Read(projects).Select(f => f.Document)
            );
            var graph = new Transition(files, hooks, config, run.Token);
            var packages = new Packages(config, changes);
            packages.Check(files, registrations);
            foreach (var (symbol, routes) in graph.Routes)
                if (graph.Bodies.TryGetValue(symbol, out var body) && routes.Any(r => r.Start.Callback))
                    packages.Inspect(body, routes[0].Start);
            var identity = new Identity(graph);
            var mutator = new Mutator(graph, identity, changes, files);
            mutator.Prepare();
            var bindings = new Bindings(config, graph);
            foreach (var plan in mutator.Plans.Values)
            {
                run.Token.ThrowIfCancellationRequested();
                new Operations(plan, graph, identity, bindings, config, mutator.Plans).Convert();
                bool available = mutator.CheckThreading(plan);
                Diagnostics.Callback(plan, graph, identity, available);
            }
            Diagnostics.Check(graph, mutator.Plans, changes);
            mutator.Apply();
            foreach (var group in hooks.GroupBy(h => h.Type, SymbolEqualityComparer.Default))
            {
                bool multiple = group.Count(h => h.Contract.Task) > 1;
                foreach (var hook in group)
                {
                    run.Token.ThrowIfCancellationRequested();
                    Handler.Convert(changes, hook, multiple, mutator.Plans.GetValueOrDefault(hook.Method));
                    Register(changes, hook, registrations);
                }
            }
            changes.Apply(run);
        });
    }

    private static void Register(Changes changes, Hook hook, List<Registration> registrations)
    {
        var handler = hook.Contract.Handler;
        var guidance = hook.Contract.Task
            ? ""
            : "The process has already ended when this hook runs. A failure cannot prevent it from ending. Validate user input before the final transition is accepted. ";
        changes.Report(
            hook.Source,
            hook.Owner,
            FindingKind.Warning,
            $"{hook.Type.Name} now implements {handler}. {guidance}"
                + "A retry runs the whole hook again. All handlers in the step share the same StepId. "
                + "Build each outbound call's idempotency key from StepId and a stable name unique across handlers."
        );
        var seen = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        bool found = false;
        foreach (
            var registration in registrations.Where(r =>
                r.Contract == hook.Contract && RemovableHook.Same(r.Method, hook.Method)
            )
        )
        {
            found = true;
            foreach (var reference in registration.References)
                changes.Retarget(registration.File, reference, handler);
            var type = registration.Implementation ?? throw new InvalidOperationException();
            if (registration.ByType && !seen.Add(type))
                changes.Report(
                    registration.File,
                    registration.Invocation,
                    FindingKind.Manual,
                    $"check the registrations of {type.Name} as {handler}. v9 cannot start if the same class is registered by type more than once for this hook."
                );
            else
                changes.Report(
                    registration.File,
                    registration.Invocation,
                    FindingKind.Warning,
                    $"registered {type.Name} as {handler}."
                );
        }
        if (!found)
            changes.Report(
                hook.Source,
                hook.Owner,
                FindingKind.Info,
                $"No registration of {hook.Type.Name} was found."
            );
    }
}
