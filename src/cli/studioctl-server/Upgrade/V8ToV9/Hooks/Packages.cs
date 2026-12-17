using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9.Hooks;

internal sealed class Packages(Configuration config, Changes changes)
{
    private readonly HashSet<string> _reported = new(StringComparer.Ordinal);

    private sealed record Member(
        string Package,
        string Assembly,
        Version From,
        Version To,
        string Type,
        string? Method,
        bool Writes,
        string Does,
        string Change,
        string? Workaround,
        EndWrite? End = null
    );

    private sealed record EndWrite(string Name, string Action, string Solution);

    // Versions refer to the assembly actually bound in the source project. The package reference
    // supplied by the app is only a display label and may not even be present for a transitive dependency.
    private static Version VersionOf(IAssemblySymbol assembly)
    {
        var label =
            assembly
                .GetAttributes()
                .FirstOrDefault(a => a.AttributeClass?.Name == "AssemblyInformationalVersionAttribute")
                ?.ConstructorArguments.FirstOrDefault()
                .Value as string;
        var version = Version.TryParse(label?.Split('+')[0].Split('-')[0], out var parsed)
            ? parsed
            : assembly.Identity.Version;
        return new(version.Major, version.Minor, Math.Max(0, version.Build));
    }

    public static Part? PartOf(IMethodSymbol method)
    {
        var type = method.ContainingType.ToDisplayString();
        var assembly = method.ContainingAssembly;
        return (assembly.Name, type, method.Name) switch
        {
            ("Dibk.Ftpb.Common.AltinnClient", "Dibk.Ftpb.Common.AltinnClient.InstanceExtension", "DataElementByType")
                when VersionOf(assembly) is { Major: 1, Minor: 1, Build: 3 or 4 } => Part.Element,
            (AtExtensions, AtExtensions + ".InstanceExtensions", "GetInstanceGuid")
                when VersionOf(assembly) == new Version(4, 3, 0) => Part.Guid,
            (AtExtensions, AtExtensions + ".InstanceExtensions", "GetInstanceOwnerPartyId")
                when VersionOf(assembly) == new Version(4, 3, 0) => Part.Party,
            _ => null,
        };
    }

    private static readonly string[] _excluded = ["System", "Microsoft", "Altinn.App.", "Altinn.Platform."];

    private static bool External(IAssemblySymbol assembly) =>
        assembly is not ISourceAssemblySymbol
        && assembly.Name is not ("mscorlib" or "netstandard" or "Newtonsoft.Json")
        && !_excluded.Any(prefix => assembly.Name.StartsWith(prefix, StringComparison.Ordinal));

    private static Member? Lookup(ITypeSymbol type, string? method = null)
    {
        if (type.ContainingAssembly is not { } assembly)
            return null;
        string name = type.OriginalDefinition.ToDisplayString().Split('<')[0];
        foreach (var item in _catalog)
        {
            if (item.Assembly != assembly.Name || item.Type != name || item.Method != null && item.Method != method)
                continue;
            var version = VersionOf(assembly);
            if (version >= item.From && version <= item.To)
                return item;
        }
        return null;
    }

    private string End(Member? item)
    {
        if (item?.End is not { } write)
            return "";
        var forms = config
            .Forms.Values.Where(f => f.Data.ClassRef != null && f.Tasks.Count > 0)
            .OrderBy(f => f.Data.Id, StringComparer.Ordinal)
            .ToList();
        if (forms.Count == 0)
            return "";
        var ids = Bindings.Join(forms.Select(f => f.Data.Id));
        var tasks = forms.SelectMany(f => f.Tasks).Distinct().ToArray();
        var bound = forms.Count == 1 ? "a type bound" : "types bound";
        return $" {write.Name} {write.Action}; v9 refuses that for {bound} to {Bindings.Join(tasks)}. {write.Solution}"
            .Replace("{forms}", ids, StringComparison.Ordinal)
            .Replace("{tasks}", Bindings.Join(tasks, "or"), StringComparison.Ordinal);
    }

    public void Check(IReadOnlyList<CSharpFile> files, IEnumerable<Registration> registrations)
    {
        foreach (var registration in registrations)
        {
            if (registration.Implementation is not { ContainingAssembly: { } assembly } type || !External(assembly))
                continue;
            var item = Lookup(type);
            changes.Report(
                registration.File,
                registration.Invocation,
                FindingKind.Manual,
                $"{config.Package(item?.Package ?? assembly.Name)} implements {registration.Contract.Old} in {type.Name}, which the app registers here; v9 removed that interface, so the app needs a v9 version of the package. The registration was left unchanged."
                    + End(item)
            );
        }
        var (hookAssemblies, serviceExtensions) = IndexExternalHookAssemblies(files);
        foreach (var file in files)
        {
            if (file.Semantics is not { } model)
                continue;
            foreach (var declaration in file.Root.DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (declaration.BaseList is null || model.GetDeclaredSymbol(declaration) is not { } app)
                    continue;
                for (var parent = app.BaseType; parent != null; parent = parent.BaseType)
                {
                    if (Lookup(parent) is not { } known || !_reported.Add("base:" + app.Name))
                        continue;
                    if (parent.AllInterfaces.Any(i => i.Name.EndsWith("Validator", StringComparison.Ordinal)))
                        Validator(file, declaration, app, parent, known);
                    else
                        changes.Report(
                            file,
                            declaration,
                            FindingKind.Manual,
                            $"{app.Name} derives from {config.Package(known.Package)} {parent.Name}, which {known.Does}, and v9 refuses that while the process is transitioning. The package owner must {known.Change}; until then this class fails in v9."
                                + End(known)
                        );
                    break;
                }
            }
            if (serviceExtensions.Count == 0 || !CSharpFileIndex.Of(file.Root).HasAnyIdentifier(serviceExtensions))
                continue;
            foreach (var call in file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (
                    ApiUses.Method(call)?.Identifier.ValueText is not { } callName
                    || !serviceExtensions.Contains(callName)
                )
                    continue;
                if (
                    model.GetSymbolInfo(call).Symbol is not IMethodSymbol { IsExtensionMethod: true } extension
                    || (extension.ReducedFrom ?? extension)
                        is not { Parameters: [{ Type.Name: "IServiceCollection" }, ..] } method
                    || !hookAssemblies.TryGetValue(method.ContainingAssembly, out var hookTypes)
                    || !_reported.Add("services:" + method.ContainingAssembly.Name)
                )
                    continue;
                foreach (var (type, hook) in hookTypes)
                {
                    var item = Lookup(type);
                    var action = item == null ? "" : $". It {item.Does}";
                    var advice = item == null ? "" : $" The package owner must {item.Change}.";
                    changes.Report(
                        file,
                        call,
                        FindingKind.Manual,
                        $"{config.AppId}: {config.Package(item?.Package ?? type.ContainingAssembly.Name)} contains {type.Name}, which implements {hook.Name}, an interface v9 removed or moved{action}. Check whether the app registers {type.Name}. If it does, use a v9 version of the package.{advice}"
                            + End(item)
                    );
                }
            }
        }
    }

    private static (
        Dictionary<IAssemblySymbol, List<(INamedTypeSymbol Type, INamedTypeSymbol Hook)>> Assemblies,
        HashSet<string> ExtensionNames
    ) IndexExternalHookAssemblies(IReadOnlyList<CSharpFile> files)
    {
        var assemblies = new Dictionary<IAssemblySymbol, List<(INamedTypeSymbol Type, INamedTypeSymbol Hook)>>(
            SymbolEqualityComparer.Default
        );
        var extensions = new HashSet<string>(StringComparer.Ordinal);
        if (files.Select(f => f.Semantics?.Compilation).OfType<Compilation>().FirstOrDefault() is not { } compilation)
            return (assemblies, extensions);

        var referencedByName = new Dictionary<string, IAssemblySymbol>(StringComparer.OrdinalIgnoreCase);
        foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
            referencedByName.TryAdd(assembly.Name, assembly);
        var refsAppLibrary = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
        {
            if (!External(assembly) || !ReferencesAppLibrary(assembly, referencedByName, refsAppLibrary))
                continue;
            List<(INamedTypeSymbol Type, INamedTypeSymbol Hook)>? hookTypes = null;
            List<string>? methodNames = null;
            foreach (var type in Types(assembly.GlobalNamespace))
            {
                if (
                    !type.IsAbstract
                    && type.AllInterfaces.FirstOrDefault(i =>
                        Contract.Of(i) != null
                        || AppLibrary.Declares(i)
                            && i.ToDisplayString()
                                == "Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks.IServiceTask"
                    )
                        is { } hook
                )
                {
                    hookTypes ??= [];
                    hookTypes.Add((type, hook));
                }
                if (type.IsStatic)
                {
                    foreach (var member in type.GetMembers())
                    {
                        if (
                            member is IMethodSymbol
                            {
                                IsExtensionMethod: true,
                                Parameters: [{ Type.Name: "IServiceCollection" }, ..]
                            } ext
                        )
                        {
                            methodNames ??= [];
                            methodNames.Add(ext.Name);
                        }
                    }
                }
            }
            if (hookTypes is not null && methodNames is not null)
            {
                assemblies[assembly] = hookTypes;
                extensions.UnionWith(methodNames);
            }
        }
        return (assemblies, extensions);
    }

    private static bool ReferencesAppLibrary(
        IAssemblySymbol assembly,
        Dictionary<string, IAssemblySymbol> byName,
        Dictionary<string, bool> memo
    )
    {
        if (memo.TryGetValue(assembly.Name, out var cached))
            return cached;
        memo[assembly.Name] = false;
        foreach (var module in assembly.Modules)
        {
            foreach (var reference in module.ReferencedAssemblies)
            {
                if (
                    reference.Name is "Altinn.App.Core" or "Altinn.App.Api"
                    || (
                        byName.TryGetValue(reference.Name, out var target) && ReferencesAppLibrary(target, byName, memo)
                    )
                )
                {
                    memo[assembly.Name] = true;
                    return true;
                }
            }
        }
        return false;
    }

    private static IEnumerable<INamedTypeSymbol> Types(INamespaceSymbol ns) =>
        ns.GetTypeMembers().Concat(ns.GetNamespaceMembers().SelectMany(Types));

    public void Inspect(Body body, Entry entry)
    {
        foreach (var op in body.Operations)
        {
            var target = op switch
            {
                IInvocationOperation call => call.TargetMethod,
                IObjectCreationOperation creation => creation.Constructor,
                _ => null,
            };
            if (target == null || !External(target.ContainingAssembly))
                continue;
            var type = target.ContainingType;
            var location = $"{body.File.Path.Value[4..]}:{CSharpFile.Line(op.Syntax)}";
            if (Lookup(type, target.Name) is { } item)
            {
                if (!_reported.Add($"{item.Package}:{item.Type}:{item.Method}"))
                    continue;
                var name = target.MethodKind == MethodKind.Constructor ? "ctor" : target.Name;
                var detail = item.Writes
                    ? $"which v9 refuses while the process is transitioning. The package owner must {item.Change}. Until then {item.Workaround ?? "this hook fails in v9"}."
                    : $"which works while the process is transitioning but bypasses the step's version checks. The package owner can {item.Change}.";
                changes.Report(
                    body.File,
                    op.Syntax,
                    item.Writes ? FindingKind.Manual : FindingKind.Warning,
                    $"{config.AppId} calls {config.Package(item.Package)} {type.Name}.{name} from {entry.Body.Name} ({location}). It {item.Does}, {detail}",
                    false
                );
            }
            else if (
                target
                    .Parameters.Concat(type.InstanceConstructors.SelectMany(c => c.Parameters))
                    .Select(p => Storage.ClientOf(p.Type))
                    .OfType<string>()
                    .FirstOrDefault()
                    is { } client
                && _reported.Add(type.ToDisplayString())
            )
                changes.Report(
                    body.File,
                    op.Syntax,
                    FindingKind.Warning,
                    $"{config.AppId} calls {config.Package(target.ContainingAssembly.Name)} {type.Name}.{target.Name} from {entry.Body.Name} ({location}). It takes {client} in its constructor or as a parameter; check that it does not write to Storage during the transition.",
                    false
                );
        }
    }

    private void Validator(
        CSharpFile file,
        TypeDeclarationSyntax declaration,
        INamedTypeSymbol app,
        INamedTypeSymbol parent,
        Member item
    )
    {
        var contract = parent.AllInterfaces.First(i => i.Name.EndsWith("Validator", StringComparison.Ordinal));
        var method = contract
            .GetMembers()
            .OfType<IMethodSymbol>()
            .FirstOrDefault(m => m.MethodKind == MethodKind.Ordinary);
        changes.Report(
            file,
            declaration,
            FindingKind.Manual,
            $"{app.Name} derives from {config.Package(item.Package)} {parent.Name}, which {item.Does} while process/next validates ({contract.Name}.{method?.Name}). In v9 that write changes the instance after process/next read it, so the transition answers 409 instanceChanged every time. The package owner must {item.Change}."
        );
    }

    private static Member DeleteElement(string package, string assembly, string ns, Version version) =>
        new(
            package,
            assembly,
            version,
            version,
            ns + ".DataClientExtensions",
            "DeleteElement",
            true,
            "deletes the data element with IDataClient.DeleteData",
            "add an overload that takes IInstanceDataMutator and calls RemoveDataElement",
            "call dataMutator.RemoveDataElement(element) instead"
        );

    private const string Ssb = "StatisticsNorway.Altinn3.App.Metadata";
    private const string Arbeidstilsynet = "Arbeidstilsynet.Common.AltinnApp";
    private const string AtExtensions = "AT.Common.Altinn.Extensions";

    private const string ArbeidstilsynetDoes =
        "reads, adds and deletes data elements and writes data values with IDataClient and IInstanceClient";

    private const string ArbeidstilsynetChange = "port it to the v9 handlers and IInstanceDataMutator";

    private static readonly Member[] _catalog =
    [
        new(
            Ssb,
            "Altinn3.App.Metadata",
            new Version(1, 0, 1),
            new Version(1, 2, 1),
            "StatisticsNorway.Altinn3.App.Metadata.MetadataUtils",
            "AddSkjemaInfo",
            Writes: true,
            "writes data values and presentation texts with IInstanceClient",
            "add an overload that takes IInstanceDataMutator, or return the values",
            "stop calling AddSkjemaInfo from DataCreation: set InternInfo.skjemaVersjon and InternInfo.raNummer in the model "
                + "yourself, as AddSkjemaInfo does, and add dataFields for the 7 InternInfo keys and presentationFields "
                + "periodeFritekst, which derive the same values"
        ),
        new(
            "Ft.Datafangst.Utils",
            "Utils",
            new Version(2, 1, 4),
            new Version(2, 1, 4),
            "Ft.Datafangst.Utils.Application.XsdMetadataGenerator",
            null,
            Writes: true,
            "sets element metadata with IDataClient.Update",
            "wait for mutator support and then set the metadata in a task-ending handler",
            null,
            new EndWrite(
                "XsdMetadataGenerator.End",
                "updates {forms} at process end, when there is no current task",
                $"Updating data element metadata or tags {Guidance.PlannedSupport}. "
                    + "Once supported, use the mutator at the end of {tasks}."
            )
        ),
        new(
            Arbeidstilsynet,
            "AT.Common.AltinnApp.Publish",
            new Version(2, 4, 1),
            new Version(2, 9, 0),
            "Arbeidstilsynet.Common.AltinnApp.Implementation.StructuredDataManager",
            null,
            Writes: true,
            ArbeidstilsynetDoes,
            ArbeidstilsynetChange,
            null,
            new EndWrite(
                "StructuredDataManager.End",
                "deletes {forms} at process end",
                "If your app relies on this deletion, set autoDeleteOnProcessEnd on {forms} and "
                    + "KeepAppDataModelAfterMapping = true so v9 deletes it instead."
            )
        ),
        new(
            Arbeidstilsynet,
            "AT.Common.AltinnApp.Publish",
            new Version(2, 4, 1),
            new Version(2, 9, 0),
            "Arbeidstilsynet.Common.AltinnApp.Abstract.Processing.PreSubmitDataModelProcessor",
            null,
            Writes: true,
            ArbeidstilsynetDoes,
            ArbeidstilsynetChange,
            null
        ),
        new(
            Arbeidstilsynet,
            "AT.Common.AltinnApp.Publish",
            new Version(2, 4, 1),
            new Version(2, 9, 0),
            "Arbeidstilsynet.Common.AltinnApp.Implementation.UpdateDialogTask",
            null,
            Writes: true,
            ArbeidstilsynetDoes,
            ArbeidstilsynetChange,
            null
        ),
        DeleteElement(
            Arbeidstilsynet,
            "AT.Common.AltinnApp.Publish",
            "Arbeidstilsynet.Common.AltinnApp.Extensions",
            new Version(2, 14, 4)
        ),
        DeleteElement(AtExtensions, AtExtensions, AtExtensions, new Version(4, 3, 0)),
        new(
            AtExtensions,
            AtExtensions,
            new Version(4, 3, 0),
            new Version(4, 3, 0),
            "AT.Common.Altinn.Extensions.DataClientExtensions",
            "GetSkjemaData",
            Writes: false,
            "reads the skjema form with IDataClient.GetFormData",
            "add an overload that takes IInstanceDataAccessor and calls GetFormData",
            null
        ),
        new(
            "PsA3Forms",
            "PsA3Forms",
            new Version(6, 5, 0),
            new Version(6, 5, int.MaxValue),
            "PsA3Forms.Clients.AttachmentTagClient",
            "SetTag",
            Writes: true,
            "replaces the element's tags with IDataClient.Update",
            "remove the obsolete member and wait for mutator support to save the tags",
            $"wait because {Guidance.MetadataUpdate}. Once supported, use InstanceExtensions.AddTagToAttachments "
                + "and save the returned elements' tags through the mutator"
        ),
        new(
            "Dibk.Ftpb.Altinn.Pdf",
            "Dibk.Ftpb.Altinn.Pdf",
            new Version(0, 3, 0),
            new Version(0, 3, 0),
            "Dibk.Ftpb.Altinn.Pdf.PdfService",
            "CreatePdfAsync",
            Writes: false,
            "reads the form XML with IDataClient.GetBinaryData",
            "accept the XML bytes, which the app reads with dataMutator.GetBinaryData",
            null
        ),
        new(
            "Dibk.Ftpb.Altinn.Pdf",
            "Dibk.Ftpb.Altinn.Pdf",
            new Version(0, 3, 0),
            new Version(0, 3, 0),
            "Dibk.Ftpb.Altinn.Pdf.IPdfService",
            "CreatePdfAsync",
            Writes: false,
            "reads the form XML with IDataClient.GetBinaryData",
            "accept the XML bytes, which the app reads with dataMutator.GetBinaryData",
            null
        ),
        new(
            "PsA3Forms",
            "PsA3Forms",
            new Version(6, 5, 0),
            new Version(6, 5, int.MaxValue),
            "PsA3Forms.Clients.IAttachmentTagClient",
            "SetTag",
            Writes: true,
            "replaces the element's tags with IDataClient.Update",
            "remove the obsolete member and wait for mutator support to save the tags",
            $"wait because {Guidance.MetadataUpdate}. Once supported, use InstanceExtensions.AddTagToAttachments "
                + "and save the returned elements' tags through the mutator"
        ),
        new(
            "Dibk.Ftpb.Common.AltinnApps",
            "Dibk.Ftpb.Common.AltinnApps",
            new Version(1, 9, 4),
            new Version(1, 9, 4),
            "Dibk.Ftpb.Common.AltinnApps.Services.ITiltakshaverSamtykkeService",
            "AddTiltakshaverFnrToInstance",
            Writes: true,
            "posts a FoedselsnummerTiltakshaver data element directly to the instance",
            "add an overload that creates the element through IInstanceDataMutator",
            null
        ),
        new(
            "Dibk.Ftpb.Common.AltinnApps",
            "Dibk.Ftpb.Common.AltinnApps",
            new Version(1, 2, 0),
            new Version(1, 7, int.MaxValue),
            "Dibk.Ftpb.Common.AltinnApps.Validator.DataElementValidatorBase",
            null,
            Writes: true,
            "stores DiBK's validation report as a data element with IDataClient on every validation",
            "store the report from an IOnTaskEndingHandler through IInstanceDataMutator, or from a data processor",
            null
        ),
    ];
}
