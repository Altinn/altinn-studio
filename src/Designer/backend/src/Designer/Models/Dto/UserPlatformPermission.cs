namespace Altinn.Studio.Designer.Models.Dto;

/// <summary>
/// Tells the frontend whether to show the platform-wide admin pages. The policy on their endpoints is the real
/// protection.
/// </summary>
public sealed class UserPlatformPermission
{
    /// <summary>
    /// Whether the user may see the platform-wide admin pages.
    /// </summary>
    public required bool HasPlatformAccess { get; init; }
}
