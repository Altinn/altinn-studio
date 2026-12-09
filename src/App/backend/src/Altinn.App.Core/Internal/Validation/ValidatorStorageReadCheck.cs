using System.Collections.Concurrent;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Instances;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Altinn.App.Core.Internal.Validation;

/// <summary>
/// Notices a validator that reads the instance it validates through <see cref="IDataClient"/> or
/// <see cref="IInstanceClient"/>. Storage may not have the data being validated yet, such as the changes
/// <c>process/next</c> validates before it commits them, so a validator reads through the
/// <see cref="IInstanceDataAccessor"/> that <see cref="IValidator.Validate"/> receives. The accessor reads through the
/// clients' internal interfaces, which are not checked.
/// </summary>
internal sealed class ValidatorStorageReadCheck(
    IHostEnvironment hostEnvironment,
    ILogger<ValidatorStorageReadCheck> logger,
    Telemetry? telemetry = null
)
{
    private const string Advice =
        "Read the instance and its data through the IInstanceDataAccessor that IValidator.Validate receives, and make a "
        + "validator of another kind that needs them an IValidator.";

    private static readonly AsyncLocal<ValidatorRun?> _current = new();

    private readonly ConcurrentDictionary<string, byte> _warnedValidators = new(StringComparer.Ordinal);

    /// <summary>
    /// Marks <paramref name="instance"/> as validated by <paramref name="validator"/> until the result is disposed, in
    /// the rest of the calling async method and the work it starts. Returns null for an instance without an ID, which
    /// no client read can name.
    /// </summary>
    internal IDisposable? Enter(Instance instance, IValidator validator)
    {
        if (string.IsNullOrEmpty(instance.Id))
        {
            return null;
        }

        ValidatorRun run = new(this, new InstanceIdentifier(instance).InstanceGuid, validator.ValidationSource);
        _current.Value = run;
        return run;
    }

    /// <summary>
    /// Called by a public read of <see cref="IDataClient"/> or <see cref="IInstanceClient"/> before it reads
    /// <paramref name="instanceGuid"/>. Throws in Development when a validator in the current async flow validates that
    /// instance; elsewhere logs a warning once per validator and counts the read.
    /// </summary>
    internal static void NoticeRead(Guid instanceGuid, string call)
    {
        if (_current.Value is { IsEnded: false } run && run.InstanceGuid == instanceGuid)
        {
            run.Check.Report(run, call);
        }
    }

    private void Report(ValidatorRun run, string call)
    {
        if (hostEnvironment.IsDevelopment())
        {
            throw new InvalidOperationException(
                $"Validator {run.ValidatorSource} read instance {run.InstanceGuid}, which it validates, through "
                    + $"{call}. Storage may not have the data being validated yet, such as the changes process/next "
                    + $"validates before it commits them. {Advice}"
            );
        }

        telemetry?.ValidatorReadStorageDirectly();
        if (_warnedValidators.TryAdd(run.ValidatorSource, 0))
        {
            logger.LogWarning(
                "Validator {ValidatorSource} read instance {InstanceGuid}, which it validates, through {StorageCall}. "
                    + "Storage may not have the data being validated yet. "
                    + Advice
                    + " This is logged once per validator.",
                run.ValidatorSource,
                run.InstanceGuid,
                call
            );
        }
    }

    /// <summary>
    /// One validator's run. Disposing it ends it, also for work the validator left running, which still carries it in
    /// its async flow.
    /// </summary>
    private sealed class ValidatorRun(ValidatorStorageReadCheck check, Guid instanceGuid, string validatorSource)
        : IDisposable
    {
        private int _ended;

        public ValidatorStorageReadCheck Check => check;

        public Guid InstanceGuid => instanceGuid;

        public string ValidatorSource => validatorSource;

        public bool IsEnded => Volatile.Read(ref _ended) == 1;

        public void Dispose() => Volatile.Write(ref _ended, 1);
    }
}
