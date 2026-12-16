using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using static Altinn.Studio.Cli.Upgrade.V8ToV9.Hooks.Elements;
using static Altinn.Studio.Cli.Upgrade.V8ToV9.Hooks.Identity;
using static Altinn.Studio.Cli.Upgrade.V8ToV9.RemovableHook;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9.Hooks;

internal sealed partial class Operations(
    MethodPlan plan,
    Transition graph,
    Identity identity,
    Bindings binding,
    Configuration config,
    IReadOnlyDictionary<IMethodSymbol, MethodPlan> plans
)
{
    private string M => plan.Mutator;
    private string EntryName => plan.Entry.Body.Name;
    private readonly HashSet<Storage> _leave = [];
    private readonly HashSet<Storage> _redundant = [];
    private readonly Dictionary<Storage, string> _refusals = [];

    private static bool ElementWrite(Storage call) =>
        call.FormWrite || call.Delete || call.Name is "UpdateBinaryData" or "Update";

    private bool SameId(Storage a, Storage b) => SameElement(plan.Body, a, b);

    private Storage? Added(Storage call) =>
        call.Element(plan.Body) is ILocalReferenceOperation local
            ? plan.Calls.FirstOrDefault(a => a.Add && Same(a.Target, local.Local))
            : null;

    private static bool Repeats(Storage write, Storage add) =>
        write.Discarded
        && !write.Nested
        && Symbol(add.Value("dataToSerialize")) is ILocalSymbol local
        && Same(local, Symbol(write.Value("dataToSerialize")));

    public void Convert(bool available)
    {
        if (!available)
        {
            foreach (
                var call in plan.Calls.Where(c =>
                    c.Writes && graph.Exclusive.Contains(plan.Method) && identity.Target(c).Kind == Part.Unknown
                )
            )
                Eligible(call);
            return;
        }
        foreach (var call in plan.Calls)
        {
            if (
                call.Client != "IDataClient"
                || !(ElementWrite(call) || call.Add)
                || !call.OwnerToken()
                || identity.Target(call).Kind != Part.Instance
                || NoChange(call)
            )
                continue;
            if (binding.Refusal(plan, call) is { } reason)
                _refusals[call] = reason;
        }
        foreach (var call in plan.Calls.Where(c => c.FormWrite))
            if (
                Added(call) is { } add
                && (
                    _refusals.ContainsKey(call)
                    || !call.OwnerToken()
                    || identity.Target(call).Kind != Part.Instance
                    || !Repeats(call, add)
                )
            )
                _refusals.TryAdd(
                    add,
                    $"{add.Member} returns a DataElement used by {call.Member}. ReplaceFormData cannot target a newly added form. Update the model passed to AddFormDataElement instead."
                );
        foreach (var (call, reason) in _refusals)
        {
            var related = plan
                .Calls.Where(other => ((other.Lock || NoChange(other)) && SameId(call, other)) || Added(other) == call)
                .ToList();
            _leave.UnionWith(related);
            _leave.Add(call);
            var message = reason;
            if (related.Count > 0)
            {
                var lines = Bindings.Join(
                    related.Select(c =>
                        CSharpFile.Line(c.Node).ToString(System.Globalization.CultureInfo.InvariantCulture)
                    )
                );
                bool one = related.Count == 1;
                if (call.Add)
                    message += one
                        ? $" It was left as it is, and so was the client call on the element it adds at line {lines}, which goes with it."
                        : $" It was left as it is, and so were the client calls on the element it adds at lines {lines}, which go with it.";
                else
                    message += one
                        ? $" It was left as it is, and so was the other client call on its element at line {lines}. Remove it with the write: each fix above makes it unnecessary."
                        : $" It was left as it is, and so were the other client calls on its element at lines {lines}. Remove them with the write: each fix above makes them unnecessary.";
            }
            if (call.FormWrite)
                message +=
                    " Removing the write alone is insufficient if the code changes a model read through the mutator. Those changes are saved when the step succeeds and are subject to the same task binding.";
            plan.Manual(call.Node, message);
            plan.Refused.Add(call);
        }
        foreach (var call in plan.Calls)
        {
            if (_leave.Contains(call) || _redundant.Contains(call) || !Eligible(call))
                continue;
            if (
                call.Client == "IDataClient"
                && call.Writes
                && call.Operation.Arguments.Any(a => a.Parameter?.Type.Name == "HttpRequest")
            )
            {
                Leave(call, "a request body has no meaning in a process hook");
                continue;
            }
            switch (call.Name)
            {
                case "UpdateDataValue" or "UpdateDataValues" or "UpdatePresentationTexts":
                    ValuesWrite(call);
                    break;
                case "GetByType" or "GetById" when call.Client == "IDataService":
                    plan.Warn(
                        call.Node,
                        $"{call.Member} still reads Storage directly in {EntryName}: the upgrade has no rewrite of {call.Member}. The read works while the process is transitioning, but it does not see what the step changed before it."
                    );
                    break;
                case "GetInstance":
                    Reload(call);
                    break;
                case "GetFormData":
                    ReadForm(call);
                    break;
                case "GetBinaryDataList":
                    plan.Manual(call.Node, $"Replace {call.Member} by building the list from {M}.Instance.Data.");
                    break;
                case "GetBinaryData" or "GetBinaryDataStream" or "GetDataBytes":
                    ReadBytes(call);
                    break;
                case "InsertBinaryData" or "InsertFormData":
                    Add(call);
                    break;
                case "DeleteBinaryData" or "DeleteData":
                    Delete(call);
                    break;
                case "UpdateFormData" or "UpdateData":
                    WriteForm(call);
                    break;
                case "LockDataElement" or "UnlockDataElement" or "Update":
                    Metadata(call);
                    break;
                case "UpdateBinaryData":
                    Leave(call, Guidance.BinaryUpdate);
                    break;
                case "DeleteInstance":
                    Leave(
                        call,
                        "the mutator does not delete the instance; use autoDeleteOnProcessEnd in applicationmetadata.json"
                    );
                    break;
                default:
                    if (call.Writes)
                        Leave(
                            call,
                            $"the upgrade has no rewrite of {call.Member}, which no app used in a process hook"
                        );
                    break;
            }
        }
    }

    private void Leave(Storage call, string reason)
    {
        var consequence = call.Values
            ? "independently of the step"
            : "which v9 refuses while the process is transitioning";
        plan.Manual(
            call.Node,
            $"{call.Member} still writes to Storage directly in {EntryName}, {consequence}: {reason}."
        );
    }

    private bool Eligible(Storage call)
    {
        var (kind, arg) = identity.Target(call);
        if (call.Name == "GenerateAndStorePdf")
        {
            plan.Manual(call.Node, "IPdfService.GenerateAndStorePdf is removed in v9. " + Guidance.PdfGuidance);
            return false;
        }
        if (call.Name == "UpdateReadStatus")
        {
            plan.Warn(
                call.Node,
                $"{call.Member} works during the transition. Updating read status {Guidance.PlannedSupport}."
            );
            return false;
        }
        if (call.Name is "UpdateProcess" or "UpdateProcessAndEvents")
        {
            plan.Manual(
                call.Node,
                $"{call.Member} moves the process from a process hook; v9 runs hooks inside the transition and refuses this."
            );
            return false;
        }
        if (call.Name == "CreateInstance" || kind == Part.Foreign)
        {
            if (call.Writes)
                plan.Manual(
                    call.Node,
                    $"{call.Member} writes to another instance ({(call.Name == "CreateInstance" ? "a new instance" : arg?.ToString())}) from a process hook. The mutator covers only this instance, and the step may run more than once: make the call idempotent or move it out of the transition."
                );
            return false;
        }
        if (call.Name is "UpdateSubstatus" or "AddCompleteConfirmation")
        {
            Leave(call, call.Name == "UpdateSubstatus" ? Guidance.SubstatusUpdate : Guidance.Confirmation);
            return false;
        }
        if (kind == Part.Instance && call.OwnerToken())
            return true;
        string member = call.Name switch
        {
            "UpdateDataValue" or "UpdateDataValues" => M + ".Instance.DataValues",
            "UpdatePresentationTexts" => M + ".Instance.PresentationTexts",
            "UpdateFormData" or "UpdateData" => M + ".ReplaceFormData",
            "InsertFormData" => M + ".AddFormDataElement",
            "InsertBinaryData" or "InsertJsonObject" => M + ".AddBinaryDataElement",
            "Update" => Guidance.MetadataUpdate,
            "UpdateJsonObject" => M + ".UpdateBinaryDataElement",
            "UpdateBinaryData" => M + ".UpdateBinaryDataElement only for an unchanged filename and content type",
            "LockDataElement" or "UnlockDataElement" =>
                "no lock call (the data type's taskIds decide where its data can change)",
            _ => M + ".RemoveDataElement",
        };
        if (kind == Part.Unknown)
        {
            if (call.Writes)
            {
                var advice = call.Values
                    ? $"use {member} so the values are saved with the step"
                    : $"use {member}, since v9 refuses direct writes to it while the process is transitioning";
                if (call.Name == "Update")
                    advice = "wait to migrate this write because " + member;
                plan.Manual(
                    call.Node,
                    $"{call.Member} still writes to Storage directly in {EntryName}: the upgrade could not tell which instance {arg?.ToString() ?? "it"} refers to. If it is this instance, {advice}; if it is another instance, keep the call out of the transition."
                );
            }
            else
                plan.Warn(
                    call.Node,
                    $"{call.Member} reads Storage directly in {EntryName}; if {arg?.ToString() ?? "the instance it reads"} is this instance, read through dataMutator."
                );
            return false;
        }
        if (!call.Writes)
            plan.Manual(
                call.Node,
                $"{call.Member} uses {call.Arg("authenticationMethod")} to reach Storage; the engine saves as the app; set {M}.OverrideAuthenticationMethod(dataType, …) if this data type needs another token."
            );
        else if (call.Name == "Update")
            Leave(call, member);
        else
            Leave(
                call,
                call.Values
                    ? $"use {member} so the values are saved with the step. The engine saves as the app"
                    : $"use {member}. The engine saves as the app. Use {M}.OverrideAuthenticationMethod(dataType, …) only if this data type needs another token"
            );
        return false;
    }
}
