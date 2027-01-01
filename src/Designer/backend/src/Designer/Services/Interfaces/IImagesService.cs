#nullable disable
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Altinn.Studio.Designer.Models;

namespace Altinn.Studio.Designer.Services.Interfaces;

public interface IImagesService
{
    List<string> GetAllImageFileNames(AltinnRepoEditingContext altinnRepoEditingContext);
    Task UploadImage(IAppFiles files, string imageName, Stream imageStream, bool overrideExisting);
    Task DeleteImage(IAppFiles files, string imageFilePath);
}
