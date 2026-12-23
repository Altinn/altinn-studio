using Altinn.App.Core.Helpers.Serialization;
using Altinn.App.Core.Internal.Data;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Tests.Common.Utils;

public static class ModelSerializationServiceTestExtensions
{
    /// <summary>
    /// Serializes a model to XML as storage does, for tests that have no data type for it
    /// </summary>
    public static ReadOnlyMemory<byte> SerializeModelToXml(this ModelSerializationService service, object model) =>
        service.SerializeToXml(
            FormDataWrapperFactory.Create(model, new DataType { Id = model.GetType().Name }, dataElement: null)
        );
}
