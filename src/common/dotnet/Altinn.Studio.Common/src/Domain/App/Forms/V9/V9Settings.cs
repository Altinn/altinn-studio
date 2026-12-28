namespace Altinn.Studio.Common.Domain.App;

/// <summary>Settings that v9 of the app library reads.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
static class V9Settings
{
    /// <summary>
    /// Whether the app removes data bound only to hidden components when a task ends. v9 turns it on by default,
    /// where v8 left it off.
    /// </summary>
    public static AppSetting<bool> RemoveHiddenData { get; } = AppSetting.Flag("AppSettings:RemoveHiddenData");
}
