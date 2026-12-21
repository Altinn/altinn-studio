using System.Text.Json;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Features.Maskinporten.Models;
using Altinn.App.Core.Models;

namespace Altinn.App.Core.Tests.Features.Maskinporten.Models;

public class MaskinportenTokenResponseTest
{
    [Fact]
    public void ShouldDeserializeFromJsonCorrectly()
    {
        // Arrange
        var encodedToken = TestHelpers.GetEncodedAccessToken();
        var json = $$"""
            {
                "access_token": "{{encodedToken.AccessToken}}",
                "token_type": "{{AuthorizationSchemes.Bearer}}",
                "expires_in": 120,
                "scope": "anything"
            }
            """;

        // Act
        var tokenResponse = JsonSerializer.Deserialize<MaskinportenTokenResponse>(json);

        // Assert
        Assert.NotNull(tokenResponse);
        Assert.Equal(JwtToken.Parse(encodedToken.AccessToken), tokenResponse.AccessToken);
        Assert.Equal(AuthorizationSchemes.Bearer, tokenResponse.TokenType);
        Assert.Equal("anything", tokenResponse.Scope);
        Assert.Equal(120, tokenResponse.ExpiresIn);
    }

    [Fact]
    public void ToString_ShouldMaskAccessToken()
    {
        // Arrange
        var encodedToken = TestHelpers.GetEncodedAccessToken();

        // Act
        var tokenResponse = new MaskinportenTokenResponse
        {
            AccessToken = JwtToken.Parse(encodedToken.AccessToken),
            Scope = "yep",
            TokenType = AuthorizationSchemes.Bearer,
            ExpiresIn = 120,
        };

        // Assert
        Assert.Equal(encodedToken.AccessToken, tokenResponse.AccessToken.ToStringUnmasked());
        Assert.DoesNotContain(encodedToken.Components.Signature, tokenResponse.ToString());
        Assert.DoesNotContain(encodedToken.Components.Signature, $"{tokenResponse}");
    }
}
