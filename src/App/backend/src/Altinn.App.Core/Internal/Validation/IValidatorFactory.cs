using Altinn.App.Core.Configuration;
using Altinn.App.Core.Extensions;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Validation.Default;
using Altinn.App.Core.Features.Validation.Wrappers;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Models.Immutable;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Altinn.App.Core.Internal.Validation;

/// <summary>
/// Interface for a factory that can provide validators for a given task or data element.
/// </summary>
public interface IValidatorFactory
{
    /// <summary>
    /// Gets all task validators for a given task.
    /// </summary>
    public IEnumerable<IValidator> GetValidators(string taskId);
}

/// <summary>
/// Implementation of <see cref="IValidatorFactory"/> that takes IEnumerable of validators in constructor from the service provider.
/// </summary>
internal sealed class ValidatorFactory : IValidatorFactory
{
    private readonly IOptions<GeneralSettings> _generalSettings;
    private readonly IAppFiles _appFiles;
    private readonly AppImplementationFactory _appImplementationFactory;
    private readonly IDataElementAccessChecker _dataElementAccessChecker;
    private readonly IHostEnvironment _hostEnvironment;

    /// <summary>
    /// Initializes a new instance of the <see cref="ValidatorFactory"/> class.
    /// </summary>
    public ValidatorFactory(
        IOptions<GeneralSettings> generalSettings,
        IAppFiles appFiles,
        IServiceProvider serviceProvider,
        IHostEnvironment hostEnvironment
    )
    {
        _generalSettings = generalSettings;
        _appFiles = appFiles;
        _appImplementationFactory = serviceProvider.GetRequiredService<AppImplementationFactory>();
        _dataElementAccessChecker = serviceProvider.GetRequiredService<IDataElementAccessChecker>();
        _hostEnvironment = hostEnvironment;
    }

    private IEnumerable<IValidator> GetIValidators(string taskId)
    {
        var validators = _appImplementationFactory.GetAll<IValidator>();
        return validators.Where(v => v.ShouldRunForTask(taskId));
    }

    private IEnumerable<ITaskValidator> GetTaskValidators(string taskId)
    {
        var validators = _appImplementationFactory.GetAll<ITaskValidator>();
        return validators.Where(tv => tv.TaskId == "*" || tv.TaskId == taskId);
    }

    private IEnumerable<IDataElementValidator> GetDataElementValidators(
        string taskId,
        ImmutableOrderedDictionary<string, DataType> dataTypes
    )
    {
        var validators = _appImplementationFactory.GetAll<IDataElementValidator>();
        foreach (var dataElementValidator in validators)
        {
            if (dataElementValidator.DataType == "*")
            {
                yield return dataElementValidator;
            }
            else
            {
                var dataType = dataTypes.GetValueOrDefault(dataElementValidator.DataType);
                if (dataType is null)
                {
                    throw new InvalidOperationException(
                        $"DataType {dataElementValidator.DataType} from {dataElementValidator.ValidationSource} not found in dataTypes from applicationmetadata"
                    );
                }
                if (dataType.IsBoundToTask(taskId))
                {
                    yield return dataElementValidator;
                }
            }
        }
    }

    private IEnumerable<IFormDataValidator> GetFormDataValidators(
        string taskId,
        ImmutableOrderedDictionary<string, DataType> dataTypes
    )
    {
        var validators = _appImplementationFactory.GetAll<IFormDataValidator>();
        foreach (var formDataValidator in validators)
        {
            if (formDataValidator.DataType == "*")
            {
                yield return formDataValidator;
            }
            else
            {
                var dataType = dataTypes.GetValueOrDefault(formDataValidator.DataType);
                if (dataType is null)
                {
                    throw new InvalidOperationException(
                        $"DataType {formDataValidator.DataType} from {formDataValidator.ValidationSource} not found in dataTypes from applicationmetadata"
                    );
                }
                if (dataType.IsBoundToTask(taskId))
                {
                    yield return formDataValidator;
                }
            }
        }
    }

    /// <summary>
    /// Get all validators for a given task. Wrap <see cref="ITaskValidator"/>, <see cref="IDataElementValidator"/> and <see cref="IFormDataValidator"/>
    /// so that they behave as <see cref="IValidator"/>.
    /// </summary>
    public IEnumerable<IValidator> GetValidators(string taskId)
    {
        var validators = new List<IValidator>();
        // add new style validators
        validators.AddRange(GetIValidators(taskId));
        // add legacy task validators, data element validators and form data validators
        validators.AddRange(GetTaskValidators(taskId).Select(tv => new TaskValidatorWrapper(tv)));
        var dataTypes = _appFiles.ApplicationMetadata.DataTypes;

        validators.AddRange(
            GetDataElementValidators(taskId, dataTypes)
                .Select(dev => new DataElementValidatorWrapper(dev, taskId, _dataElementAccessChecker))
        );
        validators.AddRange(
            GetFormDataValidators(taskId, dataTypes)
                .Select(fdv => new FormDataValidatorWrapper(fdv, taskId, _dataElementAccessChecker))
        );

        // add legacy instance validators wrapped in IValidator wrappers
#pragma warning disable CS0618 // Type or member is obsolete
        var instanceValidators = _appImplementationFactory.GetAll<IInstanceValidator>();
#pragma warning restore CS0618 // Type or member is obsolete
        foreach (var instanceValidator in instanceValidators)
        {
            validators.Add(new LegacyIInstanceValidatorTaskValidator(_generalSettings, instanceValidator));
            validators.Add(new LegacyIInstanceValidatorFormDataValidator(_generalSettings, instanceValidator));
        }

        ThrowIfDuplicateValidators(validators, taskId);

        return validators;
    }

    private void ThrowIfDuplicateValidators(List<IValidator> validators, string taskId)
    {
        // Only run verification in development
        if (!_hostEnvironment.IsDevelopment())
        {
            return;
        }

        HashSet<string> uniqueSources = new(StringComparer.OrdinalIgnoreCase);
        if (validators.All(v => uniqueSources.Add(v.ValidationSource)))
        {
            return;
        }

        var duplicates = validators
            .GroupBy(v => v.ValidationSource, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key);

        var sources = string.Join('\n', validators.Select(v => $"{v.ValidationSource} {v.GetType().FullName}"));
        throw new InvalidOperationException(
            $"Duplicate validators found for task {taskId}. Ensure that each validator has a unique ValidationSource.\n\nDuplicates: {string.Join(", ", duplicates)}\n\nAll sources:\n{sources}"
        );
    }
}
