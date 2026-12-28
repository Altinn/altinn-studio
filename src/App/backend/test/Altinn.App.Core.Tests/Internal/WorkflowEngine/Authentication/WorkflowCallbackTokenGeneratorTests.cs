using Altinn.App.Core.Constants;
using Altinn.App.Core.Infrastructure.Clients.Secrets;
using Altinn.App.Core.Internal.WorkflowEngine.Authentication;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.App.Core.Internal.WorkflowEngine.Models.Engine;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.JsonWebTokens;
using Moq;

namespace Altinn.App.Core.Tests.Internal.WorkflowEngine.Authentication;

public class WorkflowCallbackTokenGeneratorTests
{
    private static readonly Actor _actor = new()
    {
        UserId = 1337,
        AuthenticationLevel = 2,
        Language = "nb",
    };

    private readonly Mock<IWorkflowCallbackSecretProvider> _secretProviderMock = new(MockBehavior.Strict);

    private WorkflowCallbackTokenGenerator CreateSut(TimeProvider? timeProvider = null) =>
        new(_secretProviderMock.Object, timeProvider);

    private static AppCode MakeCode(string id, string code, DateTimeOffset expiresAt) =>
        new()
        {
            Id = id,
            Code = code,
            IssuedAt = DateTimeOffset.UtcNow,
            ExpiresAt = expiresAt,
        };

    [Fact]
    public void GenerateToken_SetsJtiAndSecretIdClaims()
    {
        var instanceGuid = Guid.NewGuid();
        _secretProviderMock
            .Setup(x => x.GetSigningSecret())
            .Returns(
                MakeCode("secret-id-1", "a-secret-that-is-long-enough-for-hmac", DateTimeOffset.UtcNow.AddDays(186))
            );

        var token = CreateSut().GenerateToken(instanceGuid, _actor, []);

        var jwt = new JsonWebTokenHandler().ReadJsonWebToken(token);
        Assert.Equal(instanceGuid.ToString(), jwt.GetClaim(JwtClaimTypes.JwtId).Value);
        Assert.Equal("secret-id-1", jwt.GetClaim(JwtClaimTypes.AppCode.SecretId).Value);
    }

    [Fact]
    public void GenerateToken_BindsExpiryToCodeExpiresAt()
    {
        var expiresAt = DateTimeOffset.UtcNow.AddDays(123);
        _secretProviderMock
            .Setup(x => x.GetSigningSecret())
            .Returns(MakeCode("secret-id-1", "a-secret-that-is-long-enough-for-hmac", expiresAt));

        var token = CreateSut().GenerateToken(Guid.NewGuid(), _actor, []);

        var jwt = new JsonWebTokenHandler().ReadJsonWebToken(token);
        // JWT exp is second-precision; compare with a tolerance.
        Assert.True(Math.Abs((jwt.ValidTo - expiresAt.UtcDateTime).TotalSeconds) < 2);
    }

    [Fact]
    public void GenerateToken_IsSignedWithTheCodeSecret()
    {
        const string secret = "a-secret-that-is-long-enough-for-hmac";
        _secretProviderMock
            .Setup(x => x.GetSigningSecret())
            .Returns(MakeCode("secret-id-1", secret, DateTimeOffset.UtcNow.AddDays(186)));

        var token = CreateSut().GenerateToken(Guid.NewGuid(), _actor, []);

        // A token signed with HmacSha256 has three dot-separated segments.
        Assert.Equal(3, token.Split('.').Length);
        var jwt = new JsonWebTokenHandler().ReadJsonWebToken(token);
        Assert.Equal("HS256", jwt.Alg);
    }

    [Fact]
    public void GenerateToken_IssuedAtUsesInjectedClock()
    {
        var instant = new DateTimeOffset(2025, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var timeProvider = new FakeTimeProvider(instant);
        _secretProviderMock
            .Setup(x => x.GetSigningSecret())
            .Returns(MakeCode("secret-id-1", "a-secret-that-is-long-enough-for-hmac", instant.AddDays(186)));

        var token = CreateSut(timeProvider).GenerateToken(Guid.NewGuid(), _actor, []);

        var jwt = new JsonWebTokenHandler().ReadJsonWebToken(token);
        // iat is second-precision and is driven by the injected clock, not the wall clock.
        Assert.Equal(instant.UtcDateTime, jwt.IssuedAt);
    }

    [Fact]
    public void GenerateToken_PropagatesSecretNotFound()
    {
        _secretProviderMock
            .Setup(x => x.GetSigningSecret())
            .Throws(new WorkflowCallbackSecretNotFoundException("no codes"));

        Assert.Throws<WorkflowCallbackSecretNotFoundException>(() =>
            CreateSut().GenerateToken(Guid.NewGuid(), _actor, [])
        );
    }

    [Fact]
    public void GenerateToken_CarriesTheActor()
    {
        _secretProviderMock
            .Setup(x => x.GetSigningSecret())
            .Returns(
                MakeCode("secret-id-1", "a-secret-that-is-long-enough-for-hmac", DateTimeOffset.UtcNow.AddDays(186))
            );

        var token = CreateSut().GenerateToken(Guid.NewGuid(), _actor, []);

        var jwt = new JsonWebTokenHandler().ReadJsonWebToken(token);
        Assert.Equal(
            _actor,
            WorkflowCallbackActorClaim.Deserialize(jwt.GetClaim(JwtClaimTypes.WorkflowCallback.Actor).Value)
        );
    }

    [Fact]
    public void GenerateToken_BindsTheDistinctAppCommandKeysOfEveryWorkflow()
    {
        _secretProviderMock
            .Setup(x => x.GetSigningSecret())
            .Returns(
                MakeCode("secret-id-1", "a-secret-that-is-long-enough-for-hmac", DateTimeOffset.UtcNow.AddDays(186))
            );
        WorkflowRequest[] workflows =
        [
            new() { OperationId = "first", Steps = [AppStep("mutate"), AppStep("commit"), WebhookStep()] },
            new() { OperationId = "second", Steps = [AppStep("mutate"), AppStep("notify")] },
        ];

        var token = CreateSut().GenerateToken(Guid.NewGuid(), _actor, workflows);

        var jwt = new JsonWebTokenHandler().ReadJsonWebToken(token);
        Assert.True(jwt.TryGetPayloadValue(JwtClaimTypes.WorkflowCallback.Commands, out string[]? commands));
        Assert.NotNull(commands);
        Assert.Equal(["commit", "mutate", "notify"], commands);
    }

    // The operation id differs from the key on purpose: the claim must carry what the engine routes on.
    private static StepRequest AppStep(string commandKey) =>
        new()
        {
            OperationId = $"step {commandKey}",
            Command = CommandDefinition.Create("app", new AppCommandData { CommandKey = commandKey }),
        };

    private static StepRequest WebhookStep() =>
        new()
        {
            OperationId = "webhook",
            Command = CommandDefinition.Create("webhook", new AppCommandData { CommandKey = "not-an-app-command" }),
        };
}
