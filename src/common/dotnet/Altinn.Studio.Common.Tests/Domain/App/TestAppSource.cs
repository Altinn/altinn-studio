using System;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Common.Tests.Domain.App;

/// <summary>An app whose files a test makes up.</summary>
internal sealed class TestAppSource : AppSource
{
    public static AppFilePath Path(string relativePath) =>
        TryPath(relativePath, out AppFilePath? path) && path is not null
            ? path
            : throw new ArgumentException($"'{relativePath}' is not a path inside an app.", nameof(relativePath));

    // No [NotNullWhen]: the netstandard2.0 build declares that attribute too, and this assembly sees both.
    public static bool TryPath(string? relativePath, out AppFilePath? path) => TryCreatePath(relativePath, out path);

    /// <summary>Describes an app from the files given, as the reader reads them.</summary>
    public static AppDescription Describe(params (string Path, string Content)[] files)
    {
        var app = TestApp.Empty();
        foreach ((string path, string content) in files)
        {
            app = app.WithFile(path, content);
        }

        return Describe(app);
    }

    public static AppDescription Describe(TestApp app)
    {
        var reader = new AppDescriptionReader();
        Read(app, reader);
        return reader.Build();
    }

    public static void Read(TestApp app, IAppSourceReader reader)
    {
        foreach (string path in app.Paths)
        {
            AppFilePath parsed = Path(path);
            if (reader.Needs(parsed))
            {
                reader.Read(parsed, app.ReadBytes(path));
            }
        }
    }

    /// <summary>What an app with only this <c>deployment/app.yaml</c> has there.</summary>
    public static AppSpecFile.Present SpecFile(string content) =>
        Xunit.Assert.IsType<AppDescription.CustomApp>(Describe((AppSpec.FilePath, content))).SpecFile;

    /// <summary>The spec of an app with only this valid <c>deployment/app.yaml</c>.</summary>
    public static AppSpec Spec(string content) =>
        Xunit.Assert.IsType<AppSpecFile.Present.Valid>(SpecFile(content)).Spec;
}
