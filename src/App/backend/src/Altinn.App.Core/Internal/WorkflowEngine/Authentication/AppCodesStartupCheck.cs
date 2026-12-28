using Altinn.App.Core.Infrastructure.Clients.Secrets;
using Altinn.App.Core.Internal.ProvisionedSecrets;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Altinn.App.Core.Internal.WorkflowEngine.Authentication;

/// <summary>
/// <para>Reads the app's callback verification codes at host startup, so that codes
/// <see cref="WorkflowCallbackAppCodesValidator"/> refuses, or codes that have all expired, stop the host rather than
/// the first callback.</para>
/// <para>A deployed app whose codes the platform has not written yet starts without them and is not ready until they
/// are there and the validator accepts them (see <see cref="ProvisionedSecretsWait"/>). Readiness leaves out expiry:
/// codes that expire while the app runs fail the workflow engine's callbacks, and taking every pod out of traffic for
/// them would stop the whole app. A local run gets its codes from studioctl, and does not start without them.</para>
/// </summary>
/// <param name="options">The monitor the codes are bound through.</param>
/// <param name="wait">Whether the app waits for the platform to provision the codes.</param>
/// <param name="logger">Logger interface.</param>
internal sealed class AppCodesStartupCheck(
    IOptionsMonitor<AppCodesSettings> options,
    ProvisionedSecretsWait wait,
    ILogger<AppCodesStartupCheck> logger
) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (wait.WaitsFor(ProvisionedSecretFiles.AppCodes))
        {
            logger.LogInformation(
                "The app waits for the platform to provision {altinn.provisioned_secret.file} into "
                    + "{altinn.provisioned_secret.directory}, and is not ready until it has.",
                ProvisionedSecretFiles.AppCodes.FileName,
                wait.Directory
            );
            return Task.CompletedTask;
        }

        // The validator's failure is what stops the host, and its message says what is wrong with the codes.
        AppCodesSettings codes = options.CurrentValue;
        ValidateOptionsResult expiry = WorkflowCallbackAppCodesValidator.ValidateNotAllExpired(
            codes,
            DateTimeOffset.UtcNow
        );
        if (expiry.Failed)
        {
            throw new OptionsValidationException(Options.DefaultName, typeof(AppCodesSettings), expiry.Failures);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
