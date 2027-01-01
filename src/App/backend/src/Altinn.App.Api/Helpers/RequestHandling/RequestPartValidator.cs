using Altinn.App.Core.Models.Immutable;

namespace Altinn.App.Api.Helpers.RequestHandling;

/// <summary>
/// Represents a validator of a single <see cref="RequestPart"/> with the help of app metadata
/// </summary>
internal class RequestPartValidator
{
    private readonly ApplicationMetadata _appInfo;

    /// <summary>
    /// Initializes a new instance of the <see cref="RequestPartValidator"/> class with the given application info.
    /// </summary>
    /// <param name="appInfo">The application metadata to use when validating a <see cref="RequestPart"/>.</param>
    public RequestPartValidator(ApplicationMetadata appInfo)
    {
        _appInfo = appInfo;
    }

    /// <summary>
    /// Operation that can validate a <see cref="RequestPart"/> using the internal <see cref="ApplicationMetadata"/>.
    /// </summary>
    /// <param name="part">The request part to be validated.</param>
    /// <returns>null if no errors where found. Otherwise an error message.</returns>
    public string? ValidatePart(RequestPart part)
    {
        if (part.Name == "instance")
        {
            if (!part.ContentType.StartsWith("application/json", StringComparison.Ordinal))
            {
                return $"Unexpected Content-Type '{part.ContentType}' of embedded instance template. Expecting 'application/json'";
            }

            //// TODO: Validate that the element can be read as an instance?
        }
        else
        {
            DataType? dataType = null;
            if (part.Name is null || !_appInfo.DataTypes.TryGetValue(part.Name, out dataType))
            {
                return $"Multipart section named, '{part.Name}' does not correspond to an element type in application metadata";
            }

            if (part.ContentType == null)
            {
                return $"The multipart section named {part.Name} is missing Content-Type.";
            }
            else
            {
                string contentTypeWithoutEncoding = part.ContentType.Split(";")[0];

                // restrict content type if allowedContentTypes is specified
                if (
                    dataType.AllowedContentTypes is { Length: > 0 } allowedContentTypes
                    && !allowedContentTypes.Contains(contentTypeWithoutEncoding)
                )
                {
                    return $"The multipart section named {part.Name} has a Content-Type '{part.ContentType}' which is invalid for element type '{dataType.Id}'";
                }
            }

            if (part.FileSize == 0)
            {
                return $"The multipart section named {part.Name} has no data. Cannot process empty part.";
            }

            if (dataType.MaxSize is > 0 && part.FileSize > (long)dataType.MaxSize.Value * 1024 * 1024)
            {
                return $"The multipart section named {part.Name} exceeds the size limit of element type '{dataType.Id}'";
            }
        }

        return null;
    }

    /// <summary>
    /// Operation that can validate a list of <see cref="RequestPart"/> elements using the internal <see cref="ApplicationMetadata"/>.
    /// </summary>
    /// <param name="parts">The list of request parts to be validated.</param>
    /// <returns>null if no errors where found. Otherwise an error message.</returns>
    public string? ValidateParts(List<RequestPart> parts)
    {
        foreach (RequestPart part in parts)
        {
            string? partError = ValidatePart(part);
            if (partError != null)
            {
                return partError;
            }
        }

        foreach (var dataType in _appInfo.DataTypes)
        {
            string dataTypeId = dataType.Id;
            if (dataType.MaxCount > 0)
            {
                int partCount = parts.Count(p => p.Name == dataTypeId);
                if (dataType.MaxCount < partCount)
                {
                    return $"The list of parts contains more elements of type '{dataTypeId}' than the element type allows.";
                }
            }
        }

        return null;
    }
}
