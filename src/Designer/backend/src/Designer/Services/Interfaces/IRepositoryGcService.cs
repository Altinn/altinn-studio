using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Services.Models;

namespace Altinn.Studio.Designer.Services.Interfaces;

public interface IRepositoryGcService
{
    Task<RepositoryGcResult> RunGcAsync(CancellationToken cancellationToken = default);
}
