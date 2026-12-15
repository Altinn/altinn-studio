using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

/// <summary>Feed a fixture to the server's domain reader without writing a checkout.</summary>
internal static class TestAppSource
{
    internal static AppFilePath Path(string file) =>
        UpgradeWorkspace.TryCreateAppPath(file, out var path)
            ? path
            : throw new InvalidDataException($"Invalid fixture path: {file}");

    internal static AppDescription Describe(TestApp app)
    {
        var reader = new AppDescriptionReader();
        foreach (var file in app.Paths)
        {
            var path = Path(file);
            if (reader.Needs(path))
                reader.Read(path, app.ReadBytes(file));
        }
        return reader.Build();
    }
}
