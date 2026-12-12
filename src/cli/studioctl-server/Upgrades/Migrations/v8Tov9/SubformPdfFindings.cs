namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

internal sealed record SubformDeclarations(int ComponentIds, int DataTypeIds, bool HasUiFolder, string? ComponentId)
    : UpgradeDetail;

internal sealed record SubformCopies(string ComponentId, int Count) : UpgradeDetail;

internal sealed record SubformFolder(string? Folder, string ComponentId) : UpgradeDetail;

internal sealed record SubformDataType(string Folder, string? Previous, string? Default) : UpgradeDetail;

internal readonly record struct SubformSettingsChange(bool AddedType, string? AddedDefaultDataType);

internal sealed record SubformTaskChange(
    string Folder,
    string ComponentId,
    SubformSettingsChange Settings,
    int CopiesRemoved
) : UpgradeDetail;
