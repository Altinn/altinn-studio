#nullable enable
using System;
using System.Collections.Generic;
using Altinn.Studio.DataModeling.Converter.Csharp;
using Altinn.Studio.DataModeling.Converter.Json;
using Altinn.Studio.DataModeling.Converter.Metadata;
using Altinn.Studio.DataModeling.Converter.Xml;
using Altinn.Studio.DataModeling.Json.Keywords;

namespace Altinn.Studio.DataModeling.Generation;

/// <summary>
/// A data modeling error as it is reported to the user.
/// </summary>
/// <param name="Code">One of the <see cref="DataModelingErrorCodes"/>.</param>
/// <param name="Message">The message of the exception, without the details.</param>
/// <param name="Details">The messages that say what is wrong in the schema, if the exception has them.</param>
public sealed record DataModelingError(string Code, string Message, IReadOnlyList<string>? Details)
{
    /// <summary>
    /// Gets the error that <paramref name="exception"/> is reported as.
    /// </summary>
    /// <returns>The error, or null if the exception is not a data modeling error.</returns>
    public static DataModelingError? From(Exception exception)
    {
        return exception switch
        {
            CsharpCompilationException e => new(
                DataModelingErrorCodes.CsharpGenerationError,
                e.Summary,
                e.CustomErrorMessages
            ),
            CsharpGenerationException e => new(DataModelingErrorCodes.CsharpGenerationError, e.Message, null),
            XmlSchemaConvertException e => new(DataModelingErrorCodes.XmlSchemaConvertError, e.Message, null),
            JsonSchemaConvertException e => new(DataModelingErrorCodes.JsonSchemaConvertError, e.Message, null),
            MetamodelConvertException e => new(DataModelingErrorCodes.ModelMetadataConvertError, e.Message, null),
            InvalidXmlException e => new(DataModelingErrorCodes.InvalidXmlError, e.Message, e.CustomErrorMessages),
            InvalidJsonSchemaException e => new(
                DataModelingErrorCodes.InvalidJsonSchemaError,
                e.Message,
                e.CustomErrorMessages
            ),
            ModelWithTheSameBaseTypeAlreadyExists e => new(
                DataModelingErrorCodes.ModelWithTheSameTypeNameExists,
                e.Message,
                null
            ),
            DataTypeWithTheSameNameExists e => new(
                DataModelingErrorCodes.DataTypeWithTheSameNameExists,
                e.Message,
                null
            ),
            _ => null,
        };
    }
}
