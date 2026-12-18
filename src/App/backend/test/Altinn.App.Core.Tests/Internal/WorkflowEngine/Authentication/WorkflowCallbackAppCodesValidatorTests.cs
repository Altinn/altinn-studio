using System.Text;
using Altinn.App.Core.Infrastructure.Clients.Secrets;
using Altinn.App.Core.Internal.WorkflowEngine.Authentication;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Altinn.App.Core.Tests.Internal.WorkflowEngine.Authentication;

public class WorkflowCallbackAppCodesValidatorTests
{
    private static AppCode MakeCode(
        DateTimeOffset expiresAt,
        string code = "a-code-that-is-long-enough-for-hmac",
        string id = "id"
    ) =>
        new()
        {
            Id = id,
            Code = code,
            IssuedAt = DateTimeOffset.UtcNow.AddDays(-1),
            ExpiresAt = expiresAt,
        };

    [Fact]
    public void Validate_WithNonExpiredCode_Succeeds()
    {
        var settings = new AppCodesSettings { WorkflowEngineCallback = [MakeCode(DateTimeOffset.UtcNow.AddDays(10))] };

        var result = new WorkflowCallbackAppCodesValidator().Validate(null, settings);

        Assert.True(result.Succeeded);
    }

    [Fact]
    public void Validate_EmptyList_Fails()
    {
        var settings = new AppCodesSettings { WorkflowEngineCallback = [] };

        var result = new WorkflowCallbackAppCodesValidator().Validate(null, settings);

        Assert.True(result.Failed);
        Assert.Contains("not configured", result.FailureMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Validate_NullList_Fails()
    {
        var settings = new AppCodesSettings { WorkflowEngineCallback = null! };

        var result = new WorkflowCallbackAppCodesValidator().Validate(null, settings);

        Assert.True(result.Failed);
    }

    /// <summary>
    /// Expiry is not part of the options validator, which readiness runs, but a check of its own that only the startup
    /// check adds.
    /// </summary>
    [Fact]
    public void Validate_OnlyExpiredCodes_Succeeds()
    {
        var settings = new AppCodesSettings { WorkflowEngineCallback = [MakeCode(DateTimeOffset.UtcNow.AddDays(-1))] };

        var result = new WorkflowCallbackAppCodesValidator().Validate(null, settings);

        Assert.True(result.Succeeded);
    }

    [Fact]
    public void ValidateNotAllExpired_OnlyExpiredCodes_Fails()
    {
        var now = DateTimeOffset.UtcNow;
        var settings = new AppCodesSettings
        {
            WorkflowEngineCallback = [MakeCode(now.AddDays(-1), id: "id-1"), MakeCode(now, id: "id-2")],
        };

        var result = WorkflowCallbackAppCodesValidator.ValidateNotAllExpired(settings, now);

        Assert.True(result.Failed);
        Assert.Contains("expired", result.FailureMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ValidateNotAllExpired_FirstCodeExpiredButAnotherValid_Succeeds()
    {
        var now = DateTimeOffset.UtcNow;
        var settings = new AppCodesSettings
        {
            WorkflowEngineCallback = [MakeCode(now.AddDays(-1), id: "id-old"), MakeCode(now.AddDays(10), id: "id-new")],
        };

        var result = WorkflowCallbackAppCodesValidator.ValidateNotAllExpired(settings, now);

        Assert.True(result.Succeeded);
    }

    /// <summary>
    /// A code the validator accepts is one the HS256 signer the callback tokens use accepts: 31 bytes fail both, 32
    /// pass both. The message carries no code.
    /// </summary>
    [Theory]
    [InlineData(16, false)]
    [InlineData(31, false)]
    [InlineData(32, true)]
    public void Validate_AcceptsWhatTheSignerAccepts(int bytes, bool accepted)
    {
        string code = new('k', bytes);
        var settings = new AppCodesSettings
        {
            WorkflowEngineCallback = [MakeCode(DateTimeOffset.UtcNow.AddDays(10), code)],
        };

        var result = new WorkflowCallbackAppCodesValidator().Validate(null, settings);

        Assert.Equal(accepted, result.Succeeded);
        Assert.Equal(accepted, Signs(code));
        if (!accepted)
        {
            Assert.Contains("32 bytes", result.FailureMessage, StringComparison.Ordinal);
            Assert.DoesNotContain(code, result.FailureMessage, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Validate_CountsUtf8Bytes()
    {
        // 16 characters of two bytes each.
        string code = new('æ', 16);
        var settings = new AppCodesSettings
        {
            WorkflowEngineCallback = [MakeCode(DateTimeOffset.UtcNow.AddDays(10), code)],
        };

        Assert.True(new WorkflowCallbackAppCodesValidator().Validate(null, settings).Succeeded);
    }

    private static bool Signs(string code)
    {
        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(code)),
            SecurityAlgorithms.HmacSha256
        );
        try
        {
            _ = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor { SigningCredentials = credentials });
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    [Fact]
    public void Validate_DuplicateCodeIds_Fails()
    {
        var settings = new AppCodesSettings
        {
            WorkflowEngineCallback =
            [
                MakeCode(DateTimeOffset.UtcNow.AddDays(10), id: "duplicate-id"),
                MakeCode(DateTimeOffset.UtcNow.AddDays(20), id: "duplicate-id"),
            ],
        };

        var result = new WorkflowCallbackAppCodesValidator().Validate(null, settings);

        Assert.True(result.Failed);
        Assert.Contains("duplicate-id", result.FailureMessage);
    }

    [Fact]
    public void Validate_DistinctCodeIds_Succeeds()
    {
        var settings = new AppCodesSettings
        {
            WorkflowEngineCallback =
            [
                MakeCode(DateTimeOffset.UtcNow.AddDays(10), id: "id-1"),
                MakeCode(DateTimeOffset.UtcNow.AddDays(20), id: "id-2"),
            ],
        };

        var result = new WorkflowCallbackAppCodesValidator().Validate(null, settings);

        Assert.True(result.Succeeded);
    }
}
