using Altinn.App.Core.Configuration;
using Altinn.App.Core.Infrastructure.Clients.Secrets;
using Altinn.App.Core.Internal.WorkflowEngine;
using Altinn.App.Core.Internal.WorkflowEngine.Authentication;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Moq;

namespace Altinn.App.Core.Tests.Internal.WorkflowEngine;

/// <summary>
/// Builds a <see cref="WorkflowDataEncryptor"/> over an in-memory app-code. Off by default, as in localtest; reading
/// accepts encrypted values either way.
/// </summary>
internal static class TestWorkflowDataEncryptor
{
    internal static WorkflowDataEncryptor Create(
        bool encrypt = false,
        string secretId = TestMailboxDeliveryEnvelope.DefaultSecretId,
        string code = TestMailboxDeliveryEnvelope.DefaultCode
    )
    {
        AppCode appCode = new()
        {
            Id = secretId,
            Code = code,
            IssuedAt = DateTimeOffset.UtcNow.AddDays(-1),
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(30),
        };

        var secretProvider = new Mock<IWorkflowCallbackSecretProvider>();
        secretProvider.Setup(x => x.GetSigningSecret()).Returns(appCode);
        secretProvider.Setup(x => x.GetValidationSecrets()).Returns([appCode]);

        return new WorkflowDataEncryptor(
            secretProvider.Object,
            Options.Create(new AppSettings { EncryptWorkflowEngineData = encrypt }),
            Mock.Of<IHostEnvironment>(x => x.EnvironmentName == Environments.Development)
        );
    }
}
