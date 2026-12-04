using System;
using System.Linq;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Clients.Interfaces;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Services.Interfaces;

namespace Altinn.Studio.Designer.Services.Implementation;

/// <summary>
/// Grants platform access to members of the Gitea team named in <see cref="StudioPlatformAccessSettings"/>.
/// </summary>
public sealed class StudioPlatformAccessService : IStudioPlatformAccessService
{
    private readonly IGiteaClient _giteaClient;
    private readonly StudioPlatformAccessSettings _settings;

    /// <summary>
    /// Initializes a new instance of the <see cref="StudioPlatformAccessService"/> class.
    /// </summary>
    public StudioPlatformAccessService(IGiteaClient giteaClient, StudioPlatformAccessSettings settings)
    {
        _giteaClient = giteaClient;
        _settings = settings;
    }

    /// <inheritdoc />
    public async Task<bool> HasPlatformAccess()
    {
        var teams = await _giteaClient.GetTeams();
        return teams.Any(team =>
            team.Organization.Username.Equals(_settings.Org, StringComparison.OrdinalIgnoreCase)
            && team.Name.Equals(_settings.Team, StringComparison.OrdinalIgnoreCase)
        );
    }
}
