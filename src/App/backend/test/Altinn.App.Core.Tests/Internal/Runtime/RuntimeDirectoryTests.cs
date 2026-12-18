using Altinn.App.Core.Internal;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Runtime;
using Microsoft.Extensions.Configuration;

namespace Altinn.App.Core.Tests.Internal.Runtime;

public sealed class RuntimeDirectoryTests
{
    /// <summary>
    /// An app started from an IDE asked studioctl for its setup, and studioctl is installed but failed. The failure
    /// names studioctl's reason rather than the advice to have studioctl on PATH.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("missing")]
    public void Require_Throws_NamingWhyStudioctlFailed_WhenTheImportFailed(string? directory)
    {
        const string importFailure = "'studioctl app env' exited with code 1: no Altinn app found";
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    [RuntimeDirectory.VariableName] = directory is null
                        ? null
                        : Path.Join(Path.GetTempPath(), Guid.NewGuid().ToString("N"), directory),
                    [StudioctlAppEnvironment.ImportFailureKey] = importFailure,
                }
            )
            .Build();

        var exception = Assert.Throws<ApplicationConfigException>(() => RuntimeDirectory.Require(configuration));

        Assert.Contains(RuntimeDirectory.VariableName, exception.Message, StringComparison.Ordinal);
        Assert.EndsWith(importFailure, exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("on PATH", exception.Message, StringComparison.Ordinal);
    }
}
