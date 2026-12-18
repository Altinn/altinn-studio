using Altinn.App.Core.Models;
using Altinn.App.Core.Tests.Features.Maskinporten;
using Microsoft.Extensions.Time.Testing;

namespace Altinn.App.Core.Tests.Models;

public class AccessTokenTests
{
    private static readonly string[] _validTokens =
    [
        "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiIxMjM0NTY3ODkwIiwibmFtZSI6IkpvaG4gRG9lIiwiaWF0IjoxNTE2MjM5MDIyfQ.SflKxwRJSMeKKF2QT4fwpMeJf36POk6yJV_adQssw5c",
        "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJuYW1lIjoiSm9obiBEb2UifQ.DjwRE2jZhren2Wt37t5hlVru6Myq4AhpGLiiefF69u8",
    ];
    private static readonly string _invalidToken = "is.not.base64token";

    [Fact]
    public void Parse_ValidToken_ShouldReturnAccessToken()
    {
        // Arrange
        var encodedToken = _validTokens[0];

        // Act
        var accessToken = JwtToken.Parse(encodedToken);

        // Assert
        Assert.Equal(encodedToken, accessToken.Value);
    }

    [Fact]
    public void Parse_InvalidToken_ShouldThrowFormatException()
    {
        Assert.Throws<FormatException>(() => JwtToken.Parse(_invalidToken));
    }

    [Fact]
    public void Equals_SameToken_ShouldReturnTrue()
    {
        // Arrange
        var stringValue = _validTokens[0];
        var token1 = JwtToken.Parse(stringValue);
        var token2 = JwtToken.Parse(stringValue);

        // Act
        bool result1 = token1.Equals(token2);
        bool result2 = token1 == token2;
        bool result3 = token1 != token2;
        bool result4 = token1.Equals(stringValue);
        bool result5 = token1 == stringValue;
        bool result6 = token1 != stringValue;
        bool result7 = stringValue == token1;
        bool result8 = stringValue != token1;

        // Assert
        Assert.True(result1);
        Assert.True(result2);
        Assert.False(result3);
        Assert.True(result4);
        Assert.True(result5);
        Assert.False(result6);
        Assert.True(result7);
        Assert.False(result8);
    }

    [Fact]
    public void Equals_DifferentToken_ShouldReturnFalse()
    {
        // Arrange
        var stringValue1 = _validTokens[0];
        var stringValue2 = _validTokens[1];
        var token1 = JwtToken.Parse(stringValue1);
        var token2 = JwtToken.Parse(stringValue2);

        // Act
        bool result1 = token1.Equals(token2);
        bool result2 = token1 == token2;
        bool result3 = token1 != token2;
        bool result4 = token1.Equals(stringValue2);
        bool result5 = token1 == stringValue2;
        bool result6 = token1 != stringValue2;

        // Assert
        Assert.False(result1);
        Assert.False(result2);
        Assert.True(result3);
        Assert.False(result4);
        Assert.False(result5);
        Assert.True(result6);
    }

    [Fact]
    public void ImplicitConversion_ShouldReturnFullTokenString()
    {
        // Arrange
        var token = JwtToken.Parse(_validTokens[0]);

        // Act
        string tokenString = token;

        // Assert
        Assert.Equal(_validTokens[0], tokenString);
    }

    [Fact]
    public void Value_Property_ShouldReturnFullTokenString()
    {
        // Arrange
        var token = JwtToken.Parse(_validTokens[0]);

        // Act
        string tokenString = token.Value;

        // Assert
        Assert.Equal(_validTokens[0], tokenString);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ShouldIndicateExpiry(bool expired)
    {
        // Arrange
        var encodedToken = TestHelpers.GetEncodedAccessToken();
        var jwtToken = JwtToken.Parse(encodedToken.AccessToken);
        var expiry = jwtToken.ExpiresAt;
        var fakeTimeProvider = new FakeTimeProvider(expiry.AddDays(expired ? 1 : -1));

        // Act
        var isExpired = jwtToken.IsExpired(fakeTimeProvider);

        // Assert
        Assert.Equal(expired, isExpired);
    }

    [Fact]
    public void ShouldIndicateIssuer()
    {
        // Arrange
        var encodedToken = TestHelpers.GetEncodedAccessToken();
        var jwtToken = JwtToken.Parse(encodedToken.AccessToken);

        // Act
        var issuer = jwtToken.Issuer;

        // Assert
        Assert.Equal("https://test.maskinporten.no/", issuer);
    }

    [Fact]
    public void ShouldIndicateScopes()
    {
        // Arrange
        var encodedToken = TestHelpers.GetEncodedAccessToken();
        var jwtToken = JwtToken.Parse(encodedToken.AccessToken);

        // Act
        var scope = jwtToken.Scope;

        // Assert
        Assert.Equal("altinn:serviceowner/instances.read", scope);
    }

    [Fact]
    public void ToString_ShouldMask_AccessToken()
    {
        // Arrange
        var encodedToken = TestHelpers.GetEncodedAccessToken();
        var accessToken = JwtToken.Parse(encodedToken.AccessToken);

        // Act, Assert
        Assert.Equal(
            $"{encodedToken.Components.Header}.{encodedToken.Components.Payload}.<masked>",
            accessToken.ToString()
        );
        Assert.DoesNotContain(encodedToken.Components.Signature, accessToken.ToString());
        Assert.DoesNotContain(encodedToken.Components.Signature, $"{accessToken}");
    }

    [Fact]
    public void ToStringUnmasked_ShouldNotMask_AccessToken()
    {
        // Arrange
        var encodedToken = TestHelpers.GetEncodedAccessToken();
        var accessToken = JwtToken.Parse(encodedToken.AccessToken);

        // Act, Assert
        Assert.Equal(encodedToken.AccessToken, accessToken.ToStringUnmasked());
    }
}
