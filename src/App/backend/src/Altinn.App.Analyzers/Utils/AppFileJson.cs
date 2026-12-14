using Altinn.Studio.Common.Serialization;

namespace Altinn.App.Analyzers.Utils;

/// <summary>
/// The JSON grammar the app reads its configuration files with (<c>AppFileJson</c> in Altinn.App.Core), so that
/// the analyzers read a file as the app will. The app takes the last of two properties with the same name.
/// </summary>
internal static class AppFileJson
{
    internal static NanoJsonReader CreateReader() =>
        new(allowTrailingCommas: true, allowComments: true, allowDuplicateKeys: true);
}
