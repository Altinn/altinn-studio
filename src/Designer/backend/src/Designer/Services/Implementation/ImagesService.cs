#nullable disable
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Exceptions.AppDevelopment;
using Altinn.Studio.Designer.Helpers;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Services.Interfaces;

namespace Altinn.Studio.Designer.Services.Implementation;

public class ImagesService : IImagesService
{
    private readonly IAltinnGitRepositoryFactory _altinnGitRepositoryFactory;

    /// <summary>
    /// Constructor
    /// </summary>
    /// <param name="altinnGitRepositoryFactory">Opens the files of checkouts to read.</param>
    public ImagesService(IAltinnGitRepositoryFactory altinnGitRepositoryFactory)
    {
        _altinnGitRepositoryFactory = altinnGitRepositoryFactory;
    }

    public List<string> GetAllImageFileNames(AltinnRepoEditingContext altinnRepoEditingContext)
    {
        var altinnAppGitRepository = _altinnGitRepositoryFactory.GetAltinnAppGitRepository(
            altinnRepoEditingContext.Org,
            altinnRepoEditingContext.Repo,
            altinnRepoEditingContext.Developer
        );
        return altinnAppGitRepository.GetAllImageFileNames();
    }

    public async Task UploadImage(IAppFiles files, string imageName, Stream imageStream, bool overrideExisting)
    {
        if (!Guard.IsSafePathSegment(imageName))
        {
            throw new System.ArgumentException("An image name must be a single file name.", nameof(imageName));
        }
        bool imageExists = files.DoesImageExist(imageName);
        if (imageExists && !overrideExisting)
        {
            throw new ConflictingFileNameException("An image with this name already exists.");
        }
        using MemoryStream imageMemoryStream = new MemoryStream();
        imageStream.CopyTo(imageMemoryStream);
        await files.SaveImageAsMemoryStream(imageMemoryStream, imageName);
    }

    public async Task DeleteImage(IAppFiles files, string imageFilePath)
    {
        await files.DeleteImageByImageFilePath(imageFilePath);
    }
}
