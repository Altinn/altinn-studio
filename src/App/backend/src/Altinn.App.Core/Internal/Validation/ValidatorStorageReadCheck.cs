using System.Collections.Concurrent;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Instances;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Altinn.App.Core.Internal.Validation;

/// <summary>
/// Notices a validator that reads the instance it validates through <see cref="IDataClient"/> or
/// <see cref="IInstanceClient"/>. Storage may not have the data being validated yet, such as the changes
/// <c>process/next</c> validates before it commits them, so a validator reads through the
/// <see cref="IInstanceDataAccessor"/> it receives. The accessor reads through the clients' internal interfaces,
/// which are not checked.
/// </summary>
internal sealed class ValidatorStorageReadCheck(
    IHostEnvironment hostEnvironment,
    ILogger<ValidatorStorageReadCheck> logger,
    Telemetry? telemetry = null
)
{
    private static readonly AsyncLocal<ValidatorRun?> _current = new();

    private readonly ConcurrentDictionary<string, byte> _warnedValidators = new(StringComparer.Ordinal);

    /// <summary>
    /// Marks <paramref name="instance"/> as validated by <paramref name="validator"/> until the result is disposed, in
    /// the rest of the calling async method and the work it starts. Returns null for an instance without an ID, which
    /// no client read can name.
    /// </summary>
    internal IDisposable? Enter(Instance instance, IValidator validator)
    {
        if (instance.Id?.Split('/') is not [_, var guidPart] || !Guid.TryParse(guidPart, out Guid instanceGuid))
        {
            return null;
        }

        ValidatorRun run = new(this, instanceGuid, validator);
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
        string validatorSource = run.Validator.ValidationSource;
        if (hostEnvironment.IsDevelopment())
        {
            throw new InvalidOperationException(
                $"Validator {validatorSource} read instance {run.InstanceGuid}, which it validates, through "
                    + $"{call}. Storage may not have the data being validated yet, such as the changes process/next "
                    + "validates before it saves them. Read the instance and its data through the "
                    + "IInstanceDataAccessor the validator receives."
            );
        }

        telemetry?.ValidatorReadStorageDirectly();
        if (_warnedValidators.TryAdd(validatorSource, 0))
        {
            logger.LogWarning(
                "Validator {ValidatorSource} read instance {InstanceGuid}, which it validates, through {StorageCall}. "
                    + "Storage may not have the data being validated yet. Read it through the IInstanceDataAccessor "
                    + "the validator receives. This is logged once per validator.",
                validatorSource,
                run.InstanceGuid,
                call
            );
        }
    }

    /// <summary>
    /// One validator's run. Disposing it ends it, also for work the validator left running, which still carries it in
    /// its async flow.
    /// </summary>
    private sealed class ValidatorRun(
        ValidatorStorageReadCheck check,
        Guid instanceGuid,
        /* altinn:injection:ignore */
        IValidator validator
    ) : IDisposable
    {
        private int _ended;

        public ValidatorStorageReadCheck Check => check;

        public Guid InstanceGuid => instanceGuid;

        public IValidator Validator => validator;

        public bool IsEnded => Volatile.Read(ref _ended) == 1;

        public void Dispose() => Volatile.Write(ref _ended, 1);
    }
}
