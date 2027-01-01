using Altinn.App.Core.Extensions;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Features.Validation.Default;

/// <summary>
/// Implement the default validation of DataElements based on the metadata in appMetadata
/// </summary>
internal sealed class DefaultTaskValidator : ITaskValidator //TODO: Implement IValidator
{
    private readonly IAppFiles _appFiles;

    /// <summary>
    /// Initializes a new instance of the <see cref="DefaultTaskValidator"/> class.
    /// </summary>
    public DefaultTaskValidator(IAppFiles appFiles)
    {
        _appFiles = appFiles;
    }

    /// <inheritdoc />
    public string TaskId => "*";

    /// <inheritdoc />
    public async Task<List<ValidationIssue>> ValidateTask(Instance instance, string taskId, string? language)
    {
        var messages = new List<ValidationIssue>();
        var application = _appFiles.ApplicationMetadata;

        foreach (var dataType in application.DataTypes)
        {
            string dataTypeId = dataType.Id;
            if (!dataType.IsBoundToTask(taskId))
            {
                continue;
            }

            List<DataElement> elements = instance.Data.Where(d => d.DataType == dataTypeId).ToList();

            if (dataType.MaxCount > 0 && dataType.MaxCount < elements.Count)
            {
                messages.Add(
                    BuiltInValidationIssues.TooManyDataElements(maxCount: dataType.MaxCount, dataType: dataTypeId)
                );
            }

            if (dataType.MinCount > 0 && dataType.MinCount > elements.Count)
            {
                messages.Add(
                    BuiltInValidationIssues.TooFewDataElements(minCount: dataType.MinCount, dataType: dataTypeId)
                );
            }
        }

        return messages;
    }
}
