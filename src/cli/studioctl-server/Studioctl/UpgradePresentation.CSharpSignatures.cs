using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal static partial class UpgradePresentation
{
    private static string SignatureText(string code, SignatureDecision decision)
    {
        var target = decision.Target;
        var location = target.Location is { } at ? $"{Location(at)}: {target.Member}" : target.Member;
        if (code.StartsWith("csharp.rewrite.hook.", StringComparison.Ordinal))
            return HookText(code, location, target.Interface);
        if (code.StartsWith("csharp.rewrite.gateway.", StringComparison.Ordinal))
            return GatewayText(code, decision, location);
        if (code.StartsWith("csharp.rewrite.lifecycle.", StringComparison.Ordinal))
            return LifecycleText(code, decision, location);
        return CancellationText(code, decision, location);
    }

    private static string CancellationText(string code, SignatureDecision decision, string location)
    {
        const string ParameterName = CancellationTokenParameterMigration.ParameterName;
        const string ParameterTypeName = CancellationTokenParameterMigration.ParameterTypeName;
        var interfaceName = decision.Target.Interface;
        return (code, decision.Context) switch
        {
            ("csharp.rewrite.cancellation.nameConflict", _) =>
                $"{location} already uses the name '{ParameterName}', so the "
                    + $"'{ParameterTypeName} {ParameterName}' parameter the v9 {interfaceName} requires was not "
                    + "added. Add it by hand, renaming the existing symbol or choosing another parameter name.",
            ("csharp.rewrite.cancellation.addParameter", _) =>
                $"{location}: added the '{ParameterName}' parameter to satisfy the v9 {interfaceName}. "
                    + "Forward it to the cancellable calls the implementation makes, such as HTTP requests or data lookups.",
            ("csharp.rewrite.cancellation.methodGroup", SignatureContext.Uses { Locations: [var use] }) =>
                $"{location} is used as a method group at {Location(use)}; adding the "
                    + $"'{ParameterTypeName} {ParameterName}' parameter the v9 {interfaceName} requires would "
                    + "break the delegate conversion. Update the signature, its overrides, and the delegate usage by hand.",
            ("csharp.rewrite.cancellation.sharedMember", SignatureContext.RelatedMember shared) =>
                $"{location} also implements {shared.Name}, which this "
                    + $"upgrade does not change, so adding the '{ParameterTypeName} {ParameterName}' parameter "
                    + $"the v9 {interfaceName} requires would break that interface. Add it by hand, to both "
                    + "interfaces or through a separate method.",
            ("csharp.rewrite.cancellation.partial", _) =>
                $"{location} is a partial method; add the '{ParameterTypeName} {ParameterName}' parameter the "
                    + $"v9 {interfaceName} requires to both of its declarations by hand.",
            ("csharp.rewrite.cancellation.external", SignatureContext.RelatedMember outside) =>
                $"{location} implements the v9 {interfaceName} through "
                    + $"{outside.Name}, which is outside the app's source and could "
                    + $"not be updated; the app needs its own implementation with the '{ParameterTypeName} "
                    + $"{ParameterName}' parameter.",
            ("csharp.rewrite.cancellation.familyNameConflict", SignatureContext.NameConflict conflict) =>
                CancellationConflict(location, interfaceName, conflict),
            ("csharp.rewrite.cancellation.ambiguous", _) =>
                $"{location} may implement the v9 {interfaceName} or the app's own interface of that name, "
                    + "which cannot be told apart without a compilation of the app. If it implements the "
                    + $"Altinn one, add the '{ParameterTypeName} {ParameterName}' parameter by hand.",
            ("csharp.rewrite.cancellation.possibleMethodGroup", _) =>
                $"{location} may be used as a method group; without a compilation, that usage cannot be "
                    + $"bound to a particular overload. Add the '{ParameterTypeName} {ParameterName}' parameter "
                    + $"the v9 {interfaceName} requires and update any affected delegate conversions by hand.",
            ("csharp.rewrite.cancellation.overrides", _) =>
                $"{location} can be overridden, and every override needs the "
                    + $"'{ParameterTypeName} {ParameterName}' parameter as well; overrides cannot be found "
                    + "without a compilation of the app, so add it to them by hand.",
            _ => throw new InvalidDataException($"Unknown cancellation token change {code}."),
        };
    }

    private static string CancellationConflict(
        string location,
        string interfaceName,
        SignatureContext.NameConflict conflict
    )
    {
        const string ParameterName = CancellationTokenParameterMigration.ParameterName;
        const string ParameterTypeName = CancellationTokenParameterMigration.ParameterTypeName;
        var inMember = conflict.ConflictingOverride is { } member ? $" in {member}" : "";
        var andOverrides = conflict.HasOverrides ? " or to the rest of its override family" : "";
        return $"{location} already uses the name '{ParameterName}'{inMember}, so the "
            + $"'{ParameterTypeName} {ParameterName}' parameter the v9 {interfaceName} requires was not "
            + $"added{andOverrides}. Add it by hand to every declaration, renaming the existing symbol or "
            + "choosing another parameter name.";
    }

    private static string RegistrationText(string code, string methodName)
    {
        const string DefaultReceiversTypeName = EFormidlingRegistrationMigration.DefaultReceiversTypeName;
        return code switch
        {
            "csharp.rewrite.registration.unexpectedCall" => $"found '{methodName}' in a call shape this upgrade does "
                + $"not rewrite (it expects services.{methodName}<..>(configuration)). Replace it by "
                + "hand with services.AddEFormidling().WithMetadata<T>().",
            "csharp.rewrite.registration.unexpectedArity" => $"found '{methodName}' with an unexpected number of type "
                + "arguments and left it alone. Replace it by hand with "
                + "services.AddEFormidling().WithMetadata<T>().",
            "csharp.rewrite.registration.useBuilder" => $"rewrote '{methodName}' to "
                + "AddEFormidling().WithMetadata<T>(). The IConfiguration argument was dropped — "
                + "eFormidling now binds its 'EFormidlingClientSettings' section from the app's "
                + "configuration directly. Use WithConfig(...) if the app needs a different source.",
            "csharp.rewrite.registration.dropDefaultReceivers" =>
                $"dropped the '{DefaultReceiversTypeName}' type argument, "
                    + "which AddEFormidling() now registers on its own. Add "
                    + $".WithReceivers<{DefaultReceiversTypeName}>() back if that named a type other than "
                    + "the one in Altinn.App.Core.",
            "csharp.rewrite.registration.reviewConfiguration" => $"the dropped argument was not a plain configuration "
                + "variable. Check whether the app was binding eFormidling settings from "
                + "somewhere other than the host configuration, and restore it with WithConfig(...).",
            _ => throw new InvalidDataException($"Unknown eFormidling registration change {code}."),
        };
    }

    private static string HookText(string code, string location, string interfaceName)
    {
        const string AccessorTypeName = EFormidlingHookSignatureMigration.AccessorTypeName;
        const string AccessorParameterName = EFormidlingHookSignatureMigration.AccessorParameterName;
        const string ReceiverParameterName = EFormidlingHookSignatureMigration.ReceiverParameterName;

        string ManualFix(string reason) =>
            $"{location} {reason}, so it was not rewritten. Change its first parameter to "
            + $"'{AccessorTypeName} {AccessorParameterName}' by hand, as the v9 {interfaceName} requires, and read the "
            + $"instance from {AccessorParameterName}.Instance.";

        const string instanceNote =
            $"The method reads the instance from {AccessorParameterName}.Instance, so the rest of its body is unchanged.";

        return code switch
        {
            "csharp.rewrite.hook.external" => $"{location} implements the v9 {interfaceName} "
                + "outside the app's source and could not be updated; the app needs its own implementation "
                + $"that takes '{AccessorTypeName} {AccessorParameterName}'.",
            "csharp.rewrite.hook.ambiguous" =>
                $"{location} may implement the v9 {interfaceName} or the app's own interface of "
                    + "that name, which cannot be told apart without a compilation of the app. If it implements "
                    + $"the Altinn one, change its first parameter to '{AccessorTypeName} {AccessorParameterName}' "
                    + "by hand.",
            "csharp.rewrite.hook.partial" => ManualFix("is a partial method, and both of its declarations must change"),
            "csharp.rewrite.hook.overrides" => ManualFix(
                "is virtual, abstract or an override, and the methods it overrides or is overridden by must change with it"
            ),
            "csharp.rewrite.hook.nameConflict" => ManualFix($"already uses the name '{AccessorParameterName}'"),
            "csharp.rewrite.hook.call" =>
                $"{location} takes '{AccessorTypeName}' instead of an instance in the v9 {interfaceName}. Update this call by hand.",
            "csharp.rewrite.hook.addReceiver" =>
                $"{location}: changed the parameters to '{AccessorTypeName} {AccessorParameterName}, string? "
                    + $"{ReceiverParameterName}' for the v9 {interfaceName}. {instanceNote} Review whether the "
                    + $"implementation should use {ReceiverParameterName} (the receiver org number configured on the "
                    + "eFormidling service task) instead of ignoring it.",
            "csharp.rewrite.hook.useAccessor" =>
                $"{location}: changed the first parameter to '{AccessorTypeName} {AccessorParameterName}' for the v9 "
                    + $"{interfaceName}. {instanceNote}",
            "csharp.rewrite.hook.unusedOverload" => $"{location}: the v9 {interfaceName} only has the overload with "
                + $"'{ReceiverParameterName}', which was migrated instead, so this one is no longer called by the library. "
                + "Remove it unless the app calls it itself.",
            _ => throw new InvalidDataException($"Unknown eFormidling hook change {code}."),
        };
    }

    private static string GatewayText(string code, SignatureDecision decision, string location)
    {
        const string ParameterName = ExclusiveGatewaySignatureMigration.ParameterName;
        const string ParameterTypeName = ExclusiveGatewaySignatureMigration.ParameterTypeName;
        var interfaceName = decision.Target.Interface;
        return (code, decision.Context) switch
        {
            ("csharp.rewrite.gateway.removedCall", _) when decision.Target.Location is { } call =>
                $"{Location(call)}: calls the removed three-parameter {interfaceName}.{decision.Target.Member}; call the one with the "
                    + $"'{ParameterTypeName} {ParameterName}' parameter instead.",
            ("csharp.rewrite.gateway.external", SignatureContext.Inherited inherited) =>
                $"{location} implements the three-parameter {interfaceName}.{inherited.Method} through "
                    + $"{inherited.Type}.{inherited.Method}, which is outside the app's source. v9 has no "
                    + $"such member: the app needs its own {inherited.Method} with the '{ParameterTypeName} "
                    + $"{ParameterName}' parameter.",
            ("csharp.rewrite.gateway.ambiguous", _) =>
                $"{location} may implement the v9 {interfaceName} or the app's own interface of that name, "
                    + "which cannot be told apart without a compilation of the app. If it implements the "
                    + $"Altinn one, add the '{ParameterTypeName} {ParameterName}' parameter by hand.",
            ("csharp.rewrite.gateway.keepOverload", SignatureContext.Uses uses) =>
                $"{location} is no longer part of {interfaceName}; the app libraries call the one with the "
                    + $"'{ParameterTypeName} {ParameterName}' parameter. It stays as the app's own method, since the app "
                    + $"calls it at {string.Join(", ", uses.Locations.Select(Location))}.",
            ("csharp.rewrite.gateway.removeOverload", SignatureContext.RelatedMember removed) =>
                $"{location}: removed. v9 {interfaceName} has no three-parameter {removed.Name}; the "
                    + $"app libraries call the one with the '{ParameterTypeName} {ParameterName}' parameter.",
            ("csharp.rewrite.gateway.overrides", _) =>
                $"{location} is part of an override family; add the '{ParameterTypeName} {ParameterName}' parameter "
                    + $"the v9 {interfaceName} requires to every declaration in it by hand.",
            ("csharp.rewrite.gateway.partial", _) =>
                $"{location} is a partial method; add the '{ParameterTypeName} {ParameterName}' parameter the v9 "
                    + $"{interfaceName} requires to both of its declarations by hand.",
            ("csharp.rewrite.gateway.nameConflict", _) =>
                $"{location} already uses the name '{ParameterName}', so the '{ParameterTypeName} {ParameterName}' "
                    + $"parameter the v9 {interfaceName} requires was not added. Add it by hand, renaming the existing "
                    + "symbol or choosing another parameter name.",
            ("csharp.rewrite.gateway.addArgument", _) when decision.Target.Location is { } call =>
                $"{Location(call)}: calls {decision.Target.Member} with three arguments; pass an {ParameterTypeName} as the third.",
            ("csharp.rewrite.gateway.addParameter", _) =>
                $"{location}: added the '{ParameterName}' parameter the v9 {interfaceName} requires. Read instance data "
                    + "through it instead of IDataClient.",
            _ => throw new InvalidDataException($"Unknown exclusive gateway change {code}."),
        };
    }

    private static string LifecycleText(string code, SignatureDecision decision, string location)
    {
        var interfaceName = decision.Target.Interface;
        var phase = (decision.Context as SignatureContext.Lifecycle)?.Phase;
        var definitionName = "Define" + phase;
        return (code, decision.Context) switch
        {
            ("csharp.rewrite.lifecycle.ambiguous", null) => $"{location} may implement the v9 {interfaceName} or the "
                + "app's own interface of that name, which cannot be told apart without a compilation of the "
                + "app. If it implements the Altinn one, compose its Start, End and Abandon work with "
                + "DefineStart, DefineEnd and DefineAbandon by hand.",
            ("csharp.rewrite.lifecycle.external", SignatureContext.Inherited inherited) =>
                $"{location} implements {interfaceName}.{inherited.Method} through "
                    + $"{inherited.Type}.{inherited.Method}, which is outside the app's source. v9 has no "
                    + $"such member: give {decision.Target.Member} a Define{inherited.Method} that runs that work as stages.",
            ("csharp.rewrite.lifecycle.mayInherit", null) =>
                $"{location} lists {interfaceName} but declares none of Start, End "
                    + "and Abandon, so a base class may hold them, which cannot be followed without a compilation of "
                    + "the app. If it does, give the task a DefineStart, DefineEnd or DefineAbandon that runs that work "
                    + "as stages.",
            ("csharp.rewrite.lifecycle.removeEmpty", SignatureContext.Lifecycle) =>
                $"{location}(string taskId, Instance instance) did nothing and is no longer part of "
                    + $"{interfaceName}, so it was removed.",
            ("csharp.rewrite.lifecycle.keepEmpty", SignatureContext.Lifecycle) =>
                $"{location}(string taskId, Instance instance) is no longer part of {interfaceName}, and v9 does not "
                    + "call it. It does nothing, so no work is lost. It was kept because the app may call or override "
                    + "it. Remove it when nothing does.",
            ("csharp.rewrite.lifecycle.nameConflict", SignatureContext.Lifecycle { PrivateName: { } callName }) =>
                $"{location}(string taskId, Instance instance) is an explicit implementation of a member v9 "
                    + $"{interfaceName} does not have, beside a method of the same signature, and the name "
                    + $"{callName} is taken too. Fold the two together by hand and compose the work with "
                    + $"{definitionName}.",
            ("csharp.rewrite.lifecycle.keepMethod", SignatureContext.Lifecycle method) =>
                $"{location}(string taskId, Instance instance) is no longer part of {interfaceName}, and the app "
                    + $"libraries do not call it: the task composes {definitionName}, which runs instead."
                    + (method.PrivateName is { } callName ? $" It stays as the type's own private {callName}." : ""),
            ("csharp.rewrite.lifecycle.portToStages", SignatureContext.Lifecycle method) =>
                $"{location}(string taskId, Instance instance) is no longer part of {interfaceName}, and v9 does not call "
                    + "it."
                    + (method.InheritedBy is { } derived ? $" {derived} implements {interfaceName} through it." : "")
                    + (
                        method.PendingPort
                            ? $" {definitionName} still throws. Port the work to stages and remove the generated stub. "
                            : $" Added a {definitionName} that stops the build until the work is ported to stages. "
                    )
                    + "Its comment says how: one stage per call to another service, instance data read and changed "
                    + "through context.InstanceDataMutator, and every stage safe to retry."
                    + (
                        method.PrivateName is { } callName
                            ? $" The v8 code stays as the type's own private {callName} to port from."
                            : ""
                    ),
            ("csharp.rewrite.lifecycle.blocked", SignatureContext.Lifecycle) =>
                $"{location}(string taskId, Instance instance) is no longer part of "
                    + $"{interfaceName}, and the type's Define{phase}({PipelineApi.LifecycleBuilder}) cannot take its place: v9 "
                    + "calls only a public void instance method of that signature, or an explicit implementation. Make it one, and "
                    + $"run the {phase} work from it.",
            _ => throw new InvalidDataException($"Unknown task lifecycle change {code}."),
        };
    }
}
