using System.Threading.Tasks;

namespace Altinn.Studio.Designer.Services.Interfaces;

/// <summary>
/// Whether the current user may see the platform-wide admin pages.
/// </summary>
public interface IStudioPlatformAccessService
{
    /// <summary>
    /// Whether the logged-in user is a member of the team that grants platform access.
    /// </summary>
    Task<bool> HasPlatformAccess();
}
