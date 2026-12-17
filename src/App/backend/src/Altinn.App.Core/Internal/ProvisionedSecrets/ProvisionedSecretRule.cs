using Microsoft.Extensions.Options;

namespace Altinn.App.Core.Internal.ProvisionedSecrets;

/// <summary>
/// <para>The rule the contents of a file the libraries host have to meet before the app can use them: the validators
/// of the options the file binds to. They run whenever the options are read, so the startup check that reads them and
/// <see cref="ProvisionedSecretsWait"/> hold the file to one rule.</para>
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
/// <para>The rule of a file whose contents bind to <typeparamref name="TOptions"/>.</para>
/// <para>It reads the options the app holds, which reload when the file changes, rather than the file. The options
/// keep a failed read until the file changes, and a read that passed is validated again, so a rule that depends on
/// the time, such as a code that expires, holds now and not only when the file was read.</para>
/// </summary>
/// <typeparam name="TOptions">The options type the file's contents bind to.</typeparam>
/// <param name="file">The file the options are bound to.</param>
/// <param name="options">The monitor the options are bound through.</param>
/// <param name="validators">The validators of the options, which also run when they are read.</param>
internal sealed class ProvisionedOptionsRule<TOptions>(
    ProvisionedSecretFile file,
    IOptionsMonitor<TOptions> options,
    IEnumerable<IValidateOptions<TOptions>> validators
) : IProvisionedSecretRule
    where TOptions : class
{
    private readonly IValidateOptions<TOptions>[] _validators = [.. validators];

    public ProvisionedSecretFile File => file;

    public IReadOnlyList<string> Failures()
    {
        TOptions value;
        try
        {
            value = options.CurrentValue;
        }
        catch (OptionsValidationException exception)
        {
            return [.. exception.Failures];
        }

        return
        [
            .. _validators
                .Select(validator => validator.Validate(Options.DefaultName, value))
                .Where(result => result.Failed)
                .SelectMany(result => result.Failures ?? [result.FailureMessage ?? "The options are not valid."]),
        ];
    }
}
