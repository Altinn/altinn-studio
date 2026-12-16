using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Brings the launch profiles of the app's project to the one the v9 app template has: <c>App</c>, which starts the
/// project with <c>dotnet run</c>. The v8 template called it <c>AppRef</c>, and had a profile and settings for IIS
/// Express, which v9 does not run in. The file is created when the app has none.
/// </summary>
internal sealed class LaunchSettings : IMigration
{
    private const string AppProfile = "App";
    private const string LegacyAppProfile = "AppRef";

    public string Id => "app.launchSettings";
    public string Name => "Launch settings";
    public string CleanMessage => "Launch settings already up to date";

    public void Define(MigrationBuilder migration)
    {
        var settings = migration.Edits(FormsAppFiles.LaunchSettings);
        migration.Runs(run =>
        {
            var opened = run.Open(settings);
            var file = opened ?? run.Create(settings, LaunchSettingsDocument.Empty);
            var document = file.Document;
            var parser = new LaunchSettingsParser(document);
            var write = new LaunchSettingsWriter(file.Edit);

            if (write.RemoveIisSettings())
            {
                run.Report(
                    Finding.Changed(
                        "launch.iisSettings",
                        $"Removed the IIS Express settings from {file.Path}. A v9 app does not run in IIS Express.",
                        [new Evidence(file.Path)]
                    )
                );
            }

            var removed = new HashSet<LaunchProfileEntry>();
            foreach (var profile in document.Profiles)
            {
                if (!RunsInIis(parser, profile))
                    continue;

                write.Remove(profile);
                removed.Add(profile);
                run.Report(
                    Finding.Changed(
                        "launch.iisProfile",
                        $"Removed the launch profile '{profile.Name}' from {file.Path}. It runs the app in IIS Express, which a v9 app does not run in.",
                        [Where(file.Path, profile)]
                    )
                );
            }

            var apps = document.Named(AppProfile).Where(profile => !removed.Contains(profile)).ToList();
            var legacy = document.Named(LegacyAppProfile).Where(profile => !removed.Contains(profile)).ToList();
            if (apps.Count > 1 || (apps.Count == 0 && legacy.Count > 1))
            {
                var named = apps.Count > 1 ? apps : legacy;
                run.Report(
                    Finding.Manual(
                        "launch.ambiguousProfile",
                        $"{file.Path} has {named.Count} launch profiles named '{named[0].Name}' when case is ignored, and dotnet run does not choose between them. Keep one of them.",
                        [.. named.Select(profile => Where(file.Path, profile))]
                    )
                );
            }
            else if (apps.Count == 1)
            {
                if (!parser.TryParse(apps[0], out var app, out _))
                    return;

                foreach (var profile in legacy)
                {
                    write.Remove(profile);
                    run.Report(
                        Finding.Changed(
                            "launch.legacyProfile",
                            $"Removed the launch profile '{profile.Name}' from {file.Path}. The profile '{apps[0].Name}' starts the app.",
                            [Where(file.Path, profile)]
                        )
                    );
                }

                Complete(run, write, file.Path, apps[0], app);
            }
            else if (legacy.Count == 1)
            {
                if (!parser.TryParse(legacy[0], out var app, out _))
                    return;

                write.SetName(legacy[0], AppProfile);
                run.Report(
                    Finding.Changed(
                        "launch.renamedProfile",
                        $"Renamed the launch profile '{legacy[0].Name}' to '{AppProfile}' in {file.Path}, as the v9 app template names it.",
                        [Where(file.Path, legacy[0])]
                    )
                );
                Complete(run, write, file.Path, legacy[0], app);
            }
            else
            {
                write.AddProjectProfile(AppProfile, "Development");
                run.Report(
                    opened is null
                        ? Finding.Changed(
                            "launch.created",
                            $"Created {file.Path} with the launch profile '{AppProfile}', which starts the app in the Development environment.",
                            [new Evidence(file.Path)]
                        )
                        : Finding.Changed(
                            "launch.addedProfile",
                            $"Added the launch profile '{AppProfile}' to {file.Path}, which starts the app in the Development environment.",
                            [new Evidence(file.Path)]
                        )
                );
            }
        });
    }

    private static bool RunsInIis(LaunchSettingsParser parser, LaunchProfileEntry profile) =>
        profile.Name.Contains("IIS", StringComparison.OrdinalIgnoreCase)
        || (parser.TryParse(profile, out var parsed, out _) && parsed.CommandName == "IISExpress");

    private static void Complete(
        MigrationRun run,
        LaunchSettingsWriter write,
        AppPath path,
        LaunchProfileEntry profile,
        LaunchProfile app
    )
    {
        // studioctl gives every local run of the app its address, which a profile's would override.
        if (write.RemoveApplicationUrl(profile))
        {
            run.Report(
                Finding.Changed(
                    "launch.applicationUrl",
                    $"Removed applicationUrl from the launch profile '{profile.Name}' in {path}. studioctl gives the app its address.",
                    [Where(path, profile)]
                )
            );
        }

        if (app.DotNetRunMessages is null)
        {
            write.SetDotNetRunMessages(profile, true);
            run.Report(
                Finding.Changed(
                    "launch.dotnetRunMessages",
                    $"Turned on dotnetRunMessages in the launch profile '{profile.Name}' in {path}, so that dotnet run says what it does while it builds.",
                    [Where(path, profile)]
                )
            );
        }
    }

    private static Evidence Where(AppPath path, LaunchProfileEntry profile) =>
        new(path, profile.Range.Start.Line, profile.Name);
}
