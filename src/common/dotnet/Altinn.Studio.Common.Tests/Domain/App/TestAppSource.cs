using System.Linq;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Common.Tests.Domain.App;

/// <summary>An app whose files a test makes up.</summary>
internal static class TestAppSource
{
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

    public static AppDescription Describe(TestApp app, ServiceOwnerCode? org = null) =>
        AppDescriptionReader.Describe(app.Paths.Select(AppPath.Parse), path => app.ReadBytes(path.Value), org);

    public static void Read(TestApp app, IAppSourceReader reader)
    {
        foreach (string path in app.Paths)
        {
            AppPath parsed = AppPath.Parse(path);
            if (reader.Needs(parsed))
            {
                reader.Read(parsed, app.ReadBytes(path));
            }
        }
    }

    /// <summary>
    /// What an app with only this <c>deployment/app.yaml</c> has there, read for the service owner when one is given.
    /// </summary>
    public static AppSpecFile.Present SpecFile(string content, ServiceOwnerCode? org = null) =>
        Xunit
            .Assert.IsType<AppDescription.CustomApp>(Describe(TestApp.Empty().WithFile(AppSpec.FilePath, content), org))
            .SpecFile;

    /// <summary>The spec of an app with only this valid <c>deployment/app.yaml</c>.</summary>
    public static AppSpec Spec(string content) =>
        Xunit.Assert.IsType<AppSpecFile.Present.Valid>(SpecFile(content)).Spec;
}
