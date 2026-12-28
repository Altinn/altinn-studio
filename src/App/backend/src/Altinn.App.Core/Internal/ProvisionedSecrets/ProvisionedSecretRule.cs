using Microsoft.Extensions.Options;

namespace Altinn.App.Core.Internal.ProvisionedSecrets;

/// <summary>
/// <para>The rule the contents of a file the libraries host have to meet before the app can use them: the validators
/// of the options the file binds to. They run whenever the options are read, so the startup check that reads them and
/// <see cref="ProvisionedSecretsWait"/> hold the file to one rule. A startup check can add to it what should stop the
/// app at startup but not take it out of traffic later, such as app codes that have all expired.</para>
/// </summary>
internal interface IProvisionedSecretRule
{
    /// <summary>
    /// The file the rule is for.
    /// </summary>
    ProvisionedSecretFile File { get; }

    /// <summary>
    /// Why the app cannot use what it holds from <see cref="File"/>, or nothing when it can.
    /// </summary>
    IReadOnlyList<string> Failures();
}

/// <summary>
/// The rule of a file whose contents bind to <typeparamref name="TOptions"/>. It reads the options the app holds, which
/// reload when the file changes and run their validators when they do, rather than the file.
/// </summary>
/// <typeparam name="TOptions">The options type the file's contents bind to.</typeparam>
/// <param name="file">The file the options are bound to.</param>
/// <param name="options">The monitor the options are bound through.</param>
internal sealed class ProvisionedOptionsRule<TOptions>(ProvisionedSecretFile file, IOptionsMonitor<TOptions> options)
    : IProvisionedSecretRule
    where TOptions : class
{
    public ProvisionedSecretFile File => file;

    public IReadOnlyList<string> Failures()
    {
        try
        {
            _ = options.CurrentValue;
            return [];
        }
        catch (OptionsValidationException exception)
        {
            return [.. exception.Failures];
        }
    }
}
