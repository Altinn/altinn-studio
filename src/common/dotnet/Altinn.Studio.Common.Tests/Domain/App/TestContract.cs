using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Common.Tests.Domain.App;

/// <summary>The contract files, which the test project embeds as a host does.</summary>
internal static class TestContract
{
    public static AppContract Value { get; } = AppContractResources.Read(typeof(TestContract).Assembly);
}
