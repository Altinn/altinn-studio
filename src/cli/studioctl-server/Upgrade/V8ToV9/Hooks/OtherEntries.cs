using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9.Hooks;

internal static partial class Diagnostics
{
    private static void OtherEntries(
        Transition graph,
        IReadOnlyDictionary<IMethodSymbol, MethodPlan> plans,
        Changes changes
    )
    {
        var distant = new HashSet<SyntaxNode>();
        foreach (var edge in graph.Distant)
        {
            if (!graph.Bodies.TryGetValue(edge.To, out var body))
                continue;
            foreach (var call in body.Calls.Where(c => distant.Add(c.Node)))
                changes.Report(
                    body.File,
                    call.Node,
                    FindingKind.Warning,
                    $"{call.Member} is reachable from {graph.Routes[edge.From.Method][0].Start.Body.Name} through {edge.From.Name} but was not followed (more than {Transition.Limit} calls deep). If it runs during the transition it fails in v9; use the mutator there."
                );
        }
        foreach (var (method, routes) in graph.Routes)
        {
            if (
                plans.ContainsKey(method)
                || routes.FirstOrDefault(r => r.Start.Creation) is not { } route
                || !graph.Bodies.TryGetValue(method, out var body)
            )
                continue;
            var creation = new MethodPlan(body, [route], changes);
            Callback(creation, graph, null, false);
            creation.Report();
            if (!route.Start.Callback)
                continue;
            foreach (var call in body.Calls.Where(c => c.Writes))
                changes.Report(
                    body.File,
                    call.Node,
                    FindingKind.Manual,
                    $"{call.Member} writes to Storage in {route.Start.Body.Name}, which v9 also runs in the process transition when a task with an autoCreate data type starts. {CreationAdvice(call)}"
                );
        }
        var validators = new HashSet<SyntaxNode>();
        var unmoved = new HashSet<SyntaxNode>();
        foreach (var (contract, implementations) in graph.Dispatch)
        {
            if (!AppLibrary.Declares(contract))
                continue;
            string name = contract.ContainingType.Name + "." + contract.Name;
            const string features = "Altinn.App.Core.Features.";
            var type = contract.ContainingType.ToDisplayString();
            bool validator =
                type
                is features + "Validation.IInstanceValidator"
                    or features + "IInstanceValidator"
                    or features + "ITaskValidator"
                    or features + "IDataElementValidator"
                    or features + "IFormDataValidator"
                    or features + "IValidator"
                    or features + "IProcessExclusiveGateway";
            bool pdf = type == "Altinn.App.Core.Internal.Pdf.IPdfService" && contract.Name == "GenerateAndStorePdf";
            bool processor = type == features + "IDataProcessor" && contract.Name == "ProcessDataRead";
            bool forwarding =
                type
                is "Altinn.App.Core.EFormidling.Interface.IEFormidlingMetadata"
                    or "Altinn.App.Core.EFormidling.Interface.IEFormidlingReceivers";
            if (!validator && !pdf && !processor && !forwarding)
                continue;
            foreach (var method in implementations)
            {
                if (!graph.Bodies.TryGetValue(method, out var entry))
                    continue;
                if (pdf)
                    changes.Report(
                        entry.File,
                        entry.Declaration,
                        FindingKind.Manual,
                        $"{entry.Name} replaces the PDF step with IPdfService.GenerateAndStorePdf, which v9 removed. {Guidance.PdfGuidance}"
                    );
                var queue = new Queue<(Body Body, int Depth)>();
                queue.Enqueue((entry, 0));
                var visited = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
                while (queue.TryDequeue(out var item))
                {
                    var (body, depth) = item;
                    if (!visited.Add(body.Method))
                        continue;
                    if (depth < Transition.Limit)
                        foreach (var edge in graph.Calls(body.Method))
                            if (graph.Bodies.TryGetValue(edge.To, out var next))
                                queue.Enqueue((next, depth + 1));
                    if (!validator && plans.ContainsKey(body.Method))
                        continue;
                    foreach (var call in body.Calls)
                    {
                        if (
                            validator && !call.Writes
                            || processor && call.Name != "UpdatePresentationTexts"
                            || !(validator ? validators : unmoved).Add(call.Node)
                        )
                            continue;
                        var kind = FindingKind.Manual;
                        string message;
                        if (validator)
                        {
                            if (call.Values)
                                kind = FindingKind.Warning;
                            message = Validation(call, name);
                        }
                        else if (pdf)
                            message =
                                $"{call.Member} runs in {entry.Name}, which v9 does not call (see {entry.File.Path.Value[4..]}:{CSharpFile.Line(entry.Declaration)}).";
                        else if (processor)
                            message =
                                $"{call.Member} in ProcessDataRead can fail when a PDF step reads the form during a transition. Derive the presentation texts from form fields or set them when the form is written.";
                        else if (call.Writes)
                            message =
                                $"{call.Member} still writes to Storage directly in {entry.Name}, which v9 refuses while the process is transitioning: {name} runs inside it, and only reads are expected there.";
                        else
                        {
                            message =
                                $"{call.Member} reads Storage directly in {entry.Name}; read through dataAccessor instead.";
                            kind = FindingKind.Warning;
                        }
                        changes.Report(body.File, call.Node, kind, message);
                    }
                }
            }
        }
    }

    private static string CreationAdvice(Storage call)
    {
        const string overload = "DataCreation(IInstanceDataMutator, object, Dictionary<string, string>?)";
        if (call.Values)
            return $"A direct write saves data values separately, even if the step later fails. Implement {overload} and set the values on dataMutator.Instance.DataValues so they are saved with the step.";
        const string refused = "Storage refuses this direct write during the transition";
        return call.Name switch
        {
            "Update" => refused + ", and " + Guidance.MetadataUpdate + ".",
            "UpdateSubstatus" => refused + ", and " + Guidance.SubstatusUpdate + ".",
            "AddCompleteConfirmation" => refused + ". Instead, " + Guidance.Confirmation + ".",
            _ =>
                $"Storage refuses direct writes to the instance there. Implement {overload}, the overload v9 calls there, and make the change through the mutator.",
        };
    }

    private static string Validation(Storage call, string contract)
    {
        if (call.Values)
            return $"{call.Member} writes data values while process/next validates ({contract}). This does not stop the transition (data values do not change the instance's version), but it runs on every validation and outside the transition's checks; set them on dataMutator.Instance.DataValues in the task's IOnTaskEndingHandler.";
        const string pending =
            Guidance.PlannedSupport + ". Wait for support, then use the mutator in the task's IOnTaskEndingHandler.";
        var advice = call.Name switch
        {
            "Update" => "Updating data element metadata or tags " + pending,
            "UpdateSubstatus" => "Setting the instance substatus " + pending,
            "UpdateBinaryData" => $"In the task's IOnTaskEndingHandler, {Guidance.BinaryUpdate}.",
            "AddCompleteConfirmation" => $"Instead, {Guidance.Confirmation}.",
            _ => "Move it to the task's IOnTaskEndingHandler (through the mutator) or to a data processor.",
        };
        var frequency = call
            .Node.Ancestors()
            .Any(n =>
                n is IfStatementSyntax or ConditionalExpressionSyntax or CatchClauseSyntax or SwitchStatementSyntax
            )
            ? ""
            : " every time";
        return $"{call.Member} writes to Storage while process/next validates ({contract}). In v9 that write changes the instance after process/next read it, so the transition answers 409 instanceChanged{frequency}. {advice}";
    }
}
