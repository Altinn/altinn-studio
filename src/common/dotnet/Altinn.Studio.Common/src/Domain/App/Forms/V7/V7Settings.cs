namespace Altinn.Studio.Common.Domain.App;

/// <summary>Settings read by v7 of the app library.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
static class V7Settings
{
    /// <summary>v7 enabled hidden data removal and required validation together.</summary>
    public static AppSetting<bool> RemoveHiddenDataPreview { get; } =
        AppSetting.Flag("AppSettings:RemoveHiddenDataPreview");
}
