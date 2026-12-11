using Altinn.Platform.Storage.Interface.Models;
using LocalTest.Services.TestData;
using LocalTest.Services.LocalApp.Models;

namespace LocalTest.Services.LocalApp.Interface
{
    public interface ILocalApp
    {
        Task<string?> GetXACMLPolicy(string appId, CancellationToken cancellationToken = default);

        Task<ApplicationMetadata?> GetApplicationMetadata(string? appId, CancellationToken cancellationToken = default);

        Task<Version?> GetAppVersion(string? appId, CancellationToken cancellationToken = default);

        Task<Dictionary<string, Application>> GetApplications(CancellationToken cancellationToken = default);

        Task<TextResource?> GetTextResource(string org, string app, string language, CancellationToken cancellationToken = default);

        /// <summary>
        /// Make a new instance with a given xml prefill, and using an access token
        /// </summary>
        Task<Instance?> Instantiate(string appId, Instance instance, string xmlPrefill, string xmlDataId, string token, CancellationToken cancellationToken = default);

        public record TestDataResult(AppTestDataModel? Data, bool AllAppsHaveData);

        /// <summary>
        /// Gets the test data of the running app <paramref name="appId"/>, or of all running apps merged when it is
        /// null, along with whether all of them provided data
        /// </summary>
        Task<TestDataResult> GetTestDataWithMetadata(string? appId, CancellationToken cancellationToken = default);

        void InvalidateTestDataCache();
    }
}
