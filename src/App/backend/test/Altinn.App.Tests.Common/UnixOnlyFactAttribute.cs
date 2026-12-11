using Xunit;

namespace Altinn.App.Tests.Common;

internal sealed class UnixOnlyFactAttribute : FactAttribute
{
    public UnixOnlyFactAttribute()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip = "This test only runs on Linux and macOS.";
        }
    }
}
