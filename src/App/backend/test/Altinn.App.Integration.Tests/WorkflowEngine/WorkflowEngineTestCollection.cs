namespace Altinn.App.Integration.Tests.WorkflowEngine;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class WorkflowEngineTestCollection
{
    public const string Name = "WorkflowEngine integration tests";

    /// <summary>
    /// The app settings for a test that runs with or without the data models in the callback state. The test app
    /// leaves them out, as production does.
    /// </summary>
    public static IReadOnlyDictionary<string, string> CacheFormData(bool cacheFormData) =>
        new Dictionary<string, string>
        {
            ["AppSettings__CacheFormDataInWorkflowState"] = cacheFormData ? "true" : "false",
        };
}
