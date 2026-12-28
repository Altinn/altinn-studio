using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Altinn.App.Api.Tests.Mocks.Authentication;

/// <summary>
/// Represents a stub of <see cref="ConfigurationManager{OpenIdConnectConfiguration}"/> to be used in integration tests.
/// </summary>
public class ConfigurationManagerStub : IConfigurationManager<OpenIdConnectConfiguration>
{
    /// <inheritdoc />
    public Task<OpenIdConnectConfiguration> GetConfigurationAsync(CancellationToken cancel)
    {
        OpenIdConnectConfiguration configuration = new OpenIdConnectConfiguration();

        configuration.SigningKeys.Add(JwtTokenMock.GetPublicKey());

        return Task.FromResult(configuration);
    }

    /// <inheritdoc />
    public void RequestRefresh()
    {
        // No-op: the stub serves a static signing key, so there is nothing to refresh. The runtime authentication handler calls this
        // when validation fails (e.g. a token signed with an unknown key) before re-evaluating; throwing here
        // would surface as an unhandled exception instead of the expected authentication failure.
    }
}
