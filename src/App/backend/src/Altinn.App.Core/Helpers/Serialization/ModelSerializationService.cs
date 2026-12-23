using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Serialization;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.AppModel;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Models.Result;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Altinn.App.Core.Helpers.Serialization;

/// <summary>
/// DI registered service for centralizing (de)serialization logic for data models
/// </summary>
public sealed class ModelSerializationService
{
    private static readonly JsonSerializerOptions _jsonSerializerOptions = new(JsonSerializerDefaults.Web);
    private static readonly XmlSerializerCache _xmlSerializer = new();

    private readonly Telemetry? _telemetry;
    private readonly IAppModel _appModel;

    /// <summary>
    /// Constructor for the ModelDeserializerService
    /// </summary>
    public ModelSerializationService(IAppModel appModel, Telemetry? telemetry = null)
    {
        _appModel = appModel;
        _telemetry = telemetry;
    }

    /// <summary>
    /// Deserialize binary data from storage to a model of the classRef specified in the dataType
    /// </summary>
    /// <param name="data">The binary data</param>
    /// <param name="dataType">The data type used to get content type and the classRef for the object to be returned</param>
    /// <param name="dataElement"></param>
    /// <returns>The model specified in </returns>
    public object DeserializeFromStorage(ReadOnlySpan<byte> data, DataType dataType, DataElement dataElement)
    {
        var type = GetModelTypeForDataType(dataType);

        return dataElement.ContentType?.ToLowerInvariant() switch
        {
            "application/xml" => DeserializeXml(data, type),
            "application/json" => DeserializeJson(data, type),
            null or "" => throw new InvalidOperationException(
                $"Data element {dataElement.Id} does not have a content type"
            ), // Consider defaulting to xml after initial testing?
            _ => throw new InvalidOperationException(
                $"Unsupported content type {dataElement.ContentType} on data element {dataElement.Id}"
            ),
        };
    }

    /// <summary>
    /// Serialize an object to binary data for storage, respecting classRef and content type in dataType
    /// </summary>
    /// <param name="model">The object to serialize (must match the classRef in DataType)</param>
    /// <param name="dataType">The data type</param>
    /// <param name="dataElement">The existing data element to preserve content type</param>
    /// <returns>the binary data and the content type (application/xml or application/json)</returns>
    /// <exception cref="InvalidOperationException">If the classRef in dataType does not match type of the model</exception>
    /// <exception cref="ArgumentException">If the model is an <see cref="IFormDataWrapper"/></exception>
    public (ReadOnlyMemory<byte> data, string contentType) SerializeToStorage(
        object model,
        DataType dataType,
        DataElement? dataElement
    )
    {
        if (model is IFormDataWrapper)
        {
            throw new ArgumentException(
                $"The model is an {nameof(IFormDataWrapper)}. Use {nameof(SerializeToStorage)}({nameof(IFormDataWrapper)}), which takes the data type and data element from the wrapper.",
                nameof(model)
            );
        }
        return SerializeToStorage(FormDataWrapperFactory.Create(model, dataType, dataElement));
    }

    /// <summary>
    /// Serialize form data to binary data for storage, respecting the classRef and content type of its data type, and
    /// the content type of its data element when it has one
    /// </summary>
    /// <param name="formData">The form data to serialize (its model must match the classRef in its data type)</param>
    /// <returns>the binary data and the content type (application/xml or application/json)</returns>
    /// <exception cref="InvalidOperationException">If the classRef in the data type does not match type of the model</exception>
    public (ReadOnlyMemory<byte> data, string contentType) SerializeToStorage(IFormDataWrapper formData)
    {
        var dataType = formData.DataType;
        var model = formData.BackingData<object>();
        var type = GetModelTypeForDataType(dataType);
        if (type != model.GetType())
        {
            throw new InvalidOperationException(
                $"DataType {dataType.Id} expects {type.FullName}, found {model.GetType().FullName}"
            );
        }

        var contentType = formData.DataElement is { } dataElement
            ? dataElement.ContentType
            : FindFirstContentType(dataType);

        return contentType?.ToLowerInvariant() switch
        {
            "application/json" => (SerializeToJson(model), "application/json"),
            // When the content type is missing, default to xml for backward compatibility
            "application/xml" or "" or null => (SerializeToXml(formData), "application/xml"),
            _ => throw new InvalidOperationException($"Unsupported content type {contentType}"),
        };
    }

    /// <summary>
    /// Serialize form data to xml
    /// </summary>
    /// <remarks>
    /// Changes the data model with <see cref="IFormDataWrapper.PrepareModelForXmlStorage"/> before writing it, so that
    /// it matches what reading the XML back gives.
    /// </remarks>
    /// <param name="formData">The form data to serialize</param>
    /// <returns>The bytes of the serialized xml in UTF8 encoding</returns>
    public ReadOnlyMemory<byte> SerializeToXml(IFormDataWrapper formData)
    {
        formData.PrepareModelForXmlStorage();
        return WriteXml(formData.BackingData<object>());
    }

    /// <summary>
    /// Serialize an object to xml
    /// </summary>
    /// <remarks>
    /// Changes the object with <see cref="IFormDataWrapper.PrepareModelForXmlStorage"/> of the wrapper registered for
    /// its type before writing it, so that it matches what reading the XML back gives.
    /// </remarks>
    /// <param name="model">The object to serialize</param>
    /// <returns>The bytes of the serialized xml in UTF8 encoding</returns>
    /// <exception cref="ArgumentException">If the model is an <see cref="IFormDataWrapper"/></exception>
    public ReadOnlyMemory<byte> SerializeToXml(object model)
    {
        if (model is IFormDataWrapper)
        {
            throw new ArgumentException(
                $"The model is an {nameof(IFormDataWrapper)}. Use {nameof(SerializeToXml)}({nameof(IFormDataWrapper)}).",
                nameof(model)
            );
        }
        return SerializeToXml(
            FormDataWrapperFactory.Create(model, new DataType { Id = model.GetType().Name }, dataElement: null)
        );
    }

    private ReadOnlyMemory<byte> WriteXml(object model)
    {
        var modelType = model.GetType();
        using var activity = _telemetry?.StartSerializeToXmlActivity(modelType);

        XmlWriterSettings xmlWriterSettings = new XmlWriterSettings()
        {
            Encoding = new UTF8Encoding(false),
            NewLineHandling = NewLineHandling.None,
        };
        using var memoryStream = new MemoryStream();
        using XmlWriter xmlWriter = XmlWriter.Create(memoryStream, xmlWriterSettings);

        XmlSerializer serializer = _xmlSerializer.GetSerializer(modelType);
        serializer.Serialize(xmlWriter, model);
        return memoryStream.ToArray().AsMemory().RemoveBom();
    }

    /// <summary>
    /// Serialize an object to json
    /// </summary>
    /// <param name="model">The object to serialize</param>
    /// <returns>the serialized UTF8 encoded bytes</returns>
    public ReadOnlyMemory<byte> SerializeToJson(object model)
    {
        var modelType = model.GetType();
        using var span = _telemetry?.StartSerializeToJsonActivity(modelType);
        var json = JsonSerializer.SerializeToUtf8Bytes(model, modelType, _jsonSerializerOptions);
        return json;
    }

    /// <summary>
    /// Deserialize a single object from a stream
    /// </summary>
    public async Task<ServiceResult<object, ProblemDetails>> DeserializeSingleFromStream(
        Stream body,
        string? contentType,
        DataType dataType
    )
    {
        using var memoryStream = new MemoryStream();
        await body.CopyToAsync(memoryStream);
        if (!memoryStream.TryGetBuffer(out var segment))
        {
            throw new InvalidOperationException("Failed to get buffer from memory stream");
        }

        var modelType = GetModelTypeForDataType(dataType);
        object model;
        if (contentType?.Contains("application/xml", StringComparison.Ordinal) ?? true) // default to xml if no content type is provided
        {
            try
            {
                model = DeserializeXml(segment, modelType);
            }
            catch (Exception e)
            {
                // XML deserialization can throw a variety of exceptions,
                // all of which should result in a 400 response
                var message = e.InnerException is null ? e.Message : $"{e.Message} {e.InnerException.Message}";
                return new ProblemDetails()
                {
                    Title = "Failed to deserialize XML",
                    Detail = message,
                    Status = StatusCodes.Status400BadRequest,
                };
            }
        }
        else if (contentType.Contains("application/json", StringComparison.Ordinal))
        {
            try
            {
                model = DeserializeJson(segment, modelType);
            }
            catch (JsonException e)
            {
                return new ProblemDetails()
                {
                    Title = "Failed to deserialize JSON",
                    Detail = e.Message,
                    Status = StatusCodes.Status400BadRequest,
                };
            }
        }
        else
        {
            return new ProblemDetails()
            {
                Title = "Unsupported content type",
                Detail = $"Content type {contentType} is not supported for deserialization",
                Status = StatusCodes.Status415UnsupportedMediaType,
            };
        }

        return model;
    }

    /// <summary>
    /// Deserialize utf8 encoded json data to a model of the specified type
    ///
    /// Basically just JsonSerializer.Deserialize, but with a telemetry activity and BOM removal
    /// </summary>
    /// <param name="data">The binary UTF8 encoded json</param>
    /// <param name="modelType">The target type for deserialization</param>
    /// <returns>The deserialized object</returns>
    public object DeserializeJson(ReadOnlySpan<byte> data, Type modelType)
    {
        using var activity = _telemetry?.StartDeserializeFromJsonActivity(modelType);
        return JsonSerializer.Deserialize(data.RemoveBom(), modelType, _jsonSerializerOptions)
            ?? throw new JsonException("Json deserialization returned null");
    }

    /// <summary>
    /// Deserialize utf8 encoded xml data to a model of the specified type
    /// </summary>
    public object DeserializeXml(ReadOnlySpan<byte> data, Type modelType)
    {
        using var activity = _telemetry?.StartDeserializeFromXmlActivity(modelType);
        // convert to UTF16 string as it seems to be preferred by the XmlTextReader
        // and aligns with previous implementation
        string streamContent = Encoding.UTF8.GetString(data.RemoveBom());
        if (string.IsNullOrWhiteSpace(streamContent))
        {
            throw new ArgumentException("No XML content read from stream");
        }
        try
        {
            using XmlTextReader xmlTextReader = new XmlTextReader(new StringReader(streamContent));
            XmlSerializer serializer = _xmlSerializer.GetSerializer(modelType);

            return serializer.Deserialize(xmlTextReader)
                ?? throw new InvalidOperationException("Deserialization returned null");
        }
        catch (InvalidOperationException)
        {
            using XmlTextReader xmlTextReader = new XmlTextReader(new StringReader(streamContent));
            XmlSerializer serializer = _xmlSerializer.GetSerializerIgnoreNamespace(modelType);

            return serializer.Deserialize(xmlTextReader)
                ?? throw new InvalidOperationException("Deserialization returned null");
        }
    }

    private Type GetModelTypeForDataType(DataType dataType)
    {
        if (dataType.AppLogic?.ClassRef is not { } classRef)
        {
            throw new InvalidOperationException(
                $"Data type {dataType.Id} does not have a appLogic.classRef in application metadata"
            );
        }

        var type = _appModel.GetModelType(classRef);
        return type;
    }

    /// <summary>
    /// XmlSerializer instances should be cached to avoid the overhead of creating them repeatedly.
    ///
    /// We cache two types of XmlSerializers:
    /// 1. XmlSerializer: The default serializer for a given model type.
    /// 2. XmlSerializer: A serializer that ignores the namespace of the XML, so we can deserialize XML without a namespace declaration.
    /// </summary>
    private class XmlSerializerCache
    {
        private readonly ConcurrentDictionary<Type, XmlSerializer> _xmlSerializers = new();
        private readonly ConcurrentDictionary<Type, XmlSerializer> _xmlSerializersWithOverride = new();

        /// <summary>
        /// Get a cached XmlSerializer for the given model type.
        /// </summary>
        public XmlSerializer GetSerializer(Type modelType)
        {
            return _xmlSerializers.GetOrAdd(modelType, t => new XmlSerializer(t));
        }

        /// <summary>
        /// Get a cached XmlSerializer for the given model type, that ignores the namespace of the XML.
        /// </summary>
        public XmlSerializer GetSerializerIgnoreNamespace(Type modelType)
        {
            return _xmlSerializersWithOverride.GetOrAdd(
                modelType,
                t =>
                {
                    // In this backup try block we assume that the modelType has declared a namespace,
                    // but that the XML is without any namespace declaration.
                    string elementName = GetRootElementName(modelType);

                    XmlAttributeOverrides attributeOverrides = new XmlAttributeOverrides();
                    XmlAttributes attributes = new XmlAttributes();
                    attributes.XmlRoot = new XmlRootAttribute(elementName);
                    attributeOverrides.Add(modelType, attributes);
                    return new XmlSerializer(t, attributeOverrides);
                }
            );
        }

        private static string GetRootElementName(Type modelType)
        {
            Attribute[] attributes = Attribute.GetCustomAttributes(modelType);

            foreach (var attribute in attributes)
            {
                if (attribute is XmlRootAttribute xmlRootAttribute)
                {
                    return xmlRootAttribute.ElementName;
                }
            }

            return modelType.Name;
        }
    }

    /// <summary>
    /// Initialize an empty object of the specified type
    /// </summary>
    public object GetEmpty(DataType dataType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataType?.AppLogic?.ClassRef);
        return _appModel.Create(dataType.AppLogic.ClassRef);
    }

    private static string FindFirstContentType(DataType dataType)
    {
        if (dataType.AllowedContentTypes is not null)
        {
            foreach (var contentType in dataType.AllowedContentTypes)
            {
                if ("application/xml".Equals(contentType, StringComparison.OrdinalIgnoreCase))
                {
                    return "application/xml";
                }
                if ("application/json".Equals(contentType, StringComparison.OrdinalIgnoreCase))
                {
                    return "application/json";
                }
            }
        }

        // If no supported content type is found, default to xml for backward compatibility
        // Valid apps will never trigger this
        return "application/xml";
    }
}
