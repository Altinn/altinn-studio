using Altinn.Studio.Common.Domain;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.FiksArkivSettingsMigration;

internal enum FiksSetting
{
    MoveToNextTask,
    MarkInstanceComplete,
}

// Handler retains its spelling in the app. The setting itself is a known key.
internal sealed record FiksFlag(string Handler, FiksSetting Setting, bool Enabled, int Line) : UpgradeDetail
{
    internal UpgradeEvidence Site(string file) => UpgradeEvidence.InApp(file, Line, $"{Handler}:{Setting}");
}

internal sealed record FiksInlineSetting(FiksSetting Setting) : UpgradeDetail;

internal sealed record FiksInvalidRemoval(ValueList<FiksFlag> Flags, ProcessReadFailure Error) : UpgradeDetail;

internal sealed record FiksRouteTarget(string Id, string? Element);

internal sealed record FiksTaskRoute(ValueList<FiksRouteTarget> Targets) : UpgradeDetail;

internal sealed record FiksGatewayRoute(string GatewayId, ValueList<string> Exits) : UpgradeDetail;
