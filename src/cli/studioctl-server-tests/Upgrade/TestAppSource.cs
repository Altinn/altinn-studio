using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

/// <summary>Feed a fixture to the server's domain reader without writing a checkout.</summary>
internal sealed class TestAppSource : AppSource
{
    internal static AppFilePath Path(string file) =>
        TryCreatePath(file, out var path) ? path : throw new InvalidDataException($"Invalid fixture path: {file}");

    internal static void Read(TestApp app, IAppSourceReader reader)
    {
        foreach (var file in app.Paths)
        {
            if (!TryCreatePath(file, out var path))
                throw new InvalidDataException($"Invalid fixture path: {file}");
            if (reader.Needs(path))
                reader.Read(path, app.ReadBytes(file));
        }
    }

    internal static AppDescription Describe(TestApp app)
    {
        var reader = new AppDescriptionReader();
        Read(app, reader);
        return reader.Build();
    }
}
