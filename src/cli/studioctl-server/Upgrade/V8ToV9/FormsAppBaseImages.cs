using System.Text.RegularExpressions;
using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Moves the app's Dockerfile to the forms app base images of the line the upgraded app gives, one stage at a time,
/// and removes it when Studio's default for an app without one builds the app the same way. A stage stays on
/// Microsoft's Alpine image when it runs what the base image cannot: the build image has no apk, and the last stage's
/// image has no shell. Without a line, the Dockerfile stays on Microsoft's images at the .NET version of v9.
/// </summary>
internal sealed partial class FormsAppBaseImages : IMigration
{
    // The build stage of 51 apps in production and tt02 installs npm for an npm build that MSBuild runs.
    private const string ApkNpm = "RUN apk add --no-cache npm";
    private const string AptNpm =
        "RUN apt-get update && apt-get install --yes --no-install-recommends npm && rm -rf /var/lib/apt/lists/*";

    private const string BaseImages = "ghcr.io/altinn/altinn-studio/forms-app-dotnet";

    // The files at the root that NuGet and MSBuild read for the app's project, which the template's Dockerfile does not
    // copy and Studio's default does.
    private static readonly string[] _rootBuildFiles =
    [
        AppPaths.BuildPropsName,
        AppPaths.BuildTargetsName,
        AppPaths.PackagesPropsName,
        "nuget.config",
    ];

    public string Id => "project.dockerfile";
    public string Name => "Dockerfile";
    public string CleanMessage => "No Dockerfile, so the build uses Studio's default";

    public void Define(MigrationBuilder migration)
    {
        var dockerfile = migration.Edits(FormsAppFiles.Dockerfile);
        var dockerignore = migration.Edits(FormsAppFiles.Dockerignore);
        var projects = migration.Reads(FormsAppFiles.Projects);
        FileInput<ProjectFileDocument>[] props =
        [
            migration.Reads(FormsAppFiles.RootBuildProps),
            migration.Reads(FormsAppFiles.AppBuildProps),
            migration.Reads(FormsAppFiles.RootPackagesProps),
            migration.Reads(FormsAppFiles.AppPackagesProps),
        ];
        var rootBuildFiles = FormsAppFiles.RootBuildFiles.Select(migration.Reads).ToArray();
        migration.Runs(run =>
        {
            if (run.Open(dockerfile) is not { } file)
                return;

            if (
                LineOf(run, projects, props) is not { } line
                || StudioDockerfiles.Default(line) is not { } studioDefault
            )
            {
                DockerfileImages.Update(run, file, DockerfileImages.ImageTagFor(V9Framework.Base), NoImage);
                return;
            }

            var plan = Plan.Of(file.Document, line, file.Path);
            if (!plan.FoundDotnetImage)
            {
                run.Report(NoImageIn(file.Path));
                return;
            }

            var ignore = run.Open(dockerignore);
            var kept = plan.StaysOnAlpine
                ? null
                : Difference(
                    plan,
                    studioDefault,
                    ignore?.Document,
                    copiesRootBuildFiles: rootBuildFiles.SelectMany(input => run.Read(input)).Any(IsRootBuildFile)
                );
            if (!plan.StaysOnAlpine && kept is null)
            {
                run.Delete(file);
                if (ignore is not null)
                    run.Delete(ignore);
                run.Report(
                    Finding.Changed(
                        "project.dockerfileRemoved",
                        $"Removed the Dockerfile{(ignore is null ? "" : $" and {AppPaths.Dockerignore}")}: Studio builds an app without one on {line.Name} with its default, which builds the app the same way.",
                        [new Evidence(file.Path)]
                    )
                );
                foreach (var finding in plan.Findings.Where(finding => finding.Kind == FindingKind.Info))
                    run.Report(finding);
                return;
            }

            plan.Write(new DockerfileWriter(file.Edit));
            foreach (var finding in plan.Findings)
                run.Report(finding);
            if (kept is not null)
                run.Report(
                    Finding.Info(
                        "project.dockerfileKept",
                        $"Kept the Dockerfile, since it differs from Studio's default at {kept}.",
                        [new Evidence(file.Path)]
                    )
                );
        });
    }

    private static Finding? NoImage(AppPath? path) => path is null ? null : NoImageIn(path);

    private static Finding NoImageIn(AppPath path) =>
        Finding.Manual(
            "project.noDotnetImage",
            "No .NET base image found in the Dockerfile. Update the .NET version by hand to match the app.",
            [new Evidence(path)]
        );

    // The line of base images the upgraded app's files give, as the domain model reads them.
    private static BaseImageLine? LineOf(
        MigrationRun run,
        FileSetInput<ProjectFileDocument> projects,
        FileInput<ProjectFileDocument>[] props
    )
    {
        var reader = new AppDescriptionReader();
        foreach (var project in run.Read(projects))
            reader.Read(project.Path, project.Document.Content.Encode());
        foreach (var input in props)
        {
            if (run.Read(input) is { } file)
                reader.Read(file.Path, file.Document.Content.Encode());
        }
        return reader.Build() is AppDescription.FormsApp.LibraryV9OrLater app ? app.BaseImageLine : null;
    }

    private static bool IsRootBuildFile(RawSource file) =>
        file.Path.Directory.Length == 0
        && _rootBuildFiles.Any(name => string.Equals(file.Path.FileName, name, StringComparison.OrdinalIgnoreCase));

    // Where the Dockerfile, as the plan leaves it, differs from every Dockerfile that builds the app as Studio's default
    // does, or null when it does not: the default, and the v8 template's on the line. The template's copies only App,
    // so it builds the app as the default does only without the build files at the root that the default copies.
    private static string? Difference(
        Plan plan,
        StudioDockerfiles.Pair studioDefault,
        DockerignoreDocument? ignore,
        bool copiesRootBuildFiles
    )
    {
        ValueList<string> defaultInstructions = [.. studioDefault.Dockerfile.Instructions.Select(i => i.Text)];
        var covering = new List<(ValueList<string> Dockerfile, DockerignoreDocument Dockerignore)>
        {
            (defaultInstructions, studioDefault.Dockerignore),
        };
        if (!copiesRootBuildFiles)
        {
            var template = StudioDockerfiles.V8Template;
            covering.Add((Plan.Of(template.Dockerfile, plan.Line, null).Result, template.Dockerignore));
        }

        string? nearest = null;
        var nearestAt = -1;
        foreach (var candidate in covering)
        {
            var at = FirstDifference(plan.Result, candidate.Dockerfile);
            if (at < 0)
            {
                if (ignore is null || ignore.LeavesOutTheSameAs(candidate.Dockerignore))
                    return null;
                at = int.MaxValue;
            }
            if (at <= nearestAt)
                continue;
            nearestAt = at;
            if (at == int.MaxValue)
                nearest = $"its {AppPaths.Dockerignore}";
            else if (at < plan.Result.Count)
                nearest = plan.Result[at];
            else
                nearest = $"its end, where the default has {candidate.Dockerfile[at]}";
        }
        return nearest;
    }

    // The index of the first instruction where two Dockerfiles differ, or -1 when they do not.
    private static int FirstDifference(IReadOnlyList<string> instructions, IReadOnlyList<string> other)
    {
        for (var index = 0; index < Math.Max(instructions.Count, other.Count); index++)
        {
            if (
                index >= instructions.Count
                || index >= other.Count
                || !string.Equals(instructions[index], other[index], StringComparison.Ordinal)
            )
                return index;
        }
        return -1;
    }

    // The RUN instructions in the fleet's last stages that the base image does instead: the user and group, ICU and
    // tzdata, the Application Insights folder v9 does not use, and printenv, which only prints at build time.
    [GeneratedRegex(
        @"^RUN (addgroup -g \d+ dotnet && adduser -u \d+ -G dotnet -D -s /bin/false dotnet"
            + @"|(apk update && )?apk add( --no-cache)?( (icu-libs|icu-data-full|tzdata))+"
            + @"|mkdir /tmp/logtelemetry"
            + @"|printenv)$",
        RegexOptions.None,
        matchTimeoutMilliseconds: 1000
    )]
    private static partial Regex CoveredRun();

    // The other instructions of the last stage that the base image does instead.
    [GeneratedRegex(
        @"^(USER dotnet|ENV DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false|ENV ASPNETCORE_URLS=|ENV ASPNETCORE_HTTP_PORTS=)$",
        RegexOptions.None,
        matchTimeoutMilliseconds: 1000
    )]
    private static partial Regex CoveredInstruction();

    /// <summary>What moving a Dockerfile to a line's base images changes, and what it then is.</summary>
    internal sealed class Plan
    {
        private readonly Dictionary<DockerfileInstruction, string> _replace = [];
        private readonly List<DockerfileInstruction> _remove = [];
        private readonly List<Finding> _findings = [];

        private Plan(BaseImageLine line) => Line = line;

        public BaseImageLine Line { get; }

        public bool FoundDotnetImage { get; private set; }

        /// <summary>Whether a stage stays on Microsoft's Alpine image, which a person is told.</summary>
        public bool StaysOnAlpine { get; private set; }

        public IReadOnlyList<Finding> Findings => _findings;

        /// <summary>The instructions of the Dockerfile with the plan's changes, as <see cref="DockerfileInstruction.Text"/> gives them.</summary>
        public ValueList<string> Result { get; private set; }

        public static Plan Of(DockerfileDocument dockerfile, BaseImageLine line, AppPath? path)
        {
            var plan = new Plan(line);
            var alpine = line.Framework.Version + "-alpine";
            for (var index = 0; index < dockerfile.Stages.Count; index++)
            {
                var stage = dockerfile.Stages[index];
                var repository = stage.Repository;
                var at = path is null ? null : new Evidence(path, stage.From.Line, "FROM");
                if (repository.StartsWith(BaseImages, StringComparison.Ordinal))
                {
                    plan.FoundDotnetImage = true;
                    continue;
                }
                if (!DockerfileImages.IsDotnetBaseImage(repository))
                    continue;

                plan.FoundDotnetImage = true;
                var runs = stage.Instructions.Where(instruction => instruction.Keyword == "RUN").ToList();
                if (repository == DockerfileImages.SdkRepository)
                {
                    var apk = runs.Where(run => run.Arguments.Contains("apk ", StringComparison.Ordinal)).ToList();
                    if (apk.Find(run => run.Text != ApkNpm) is not { } other)
                    {
                        plan.ReplaceImage(stage, line.BuildImage);
                        plan.Report(
                            at,
                            Finding.Changed,
                            "project.buildImage",
                            $"The build stage builds on {line.BuildImage}."
                        );
                        foreach (var npm in apk)
                            plan._replace[npm] = AptNpm;
                        if (apk.Count > 0)
                            plan.Report(
                                at,
                                Finding.Changed,
                                "project.npmFromApt",
                                "The build stage installs npm with apt-get, since forms-app-dotnet-build is Ubuntu."
                            );
                        continue;
                    }
                    plan.StaysOnAlpine = true;
                    plan.Report(
                        at,
                        Finding.Warning,
                        "project.buildStageOnAlpine",
                        $"The build stage stays on {repository}:{alpine}, since forms-app-dotnet-build has no apk for {other.Text}."
                    );
                }
                else if (index == dockerfile.Stages.Count - 1)
                {
                    if (runs.Find(run => !CoveredRun().IsMatch(run.Text)) is not { } other)
                    {
                        plan.ReplaceImage(stage, line.RuntimeImage);
                        plan._remove.AddRange(
                            stage.Instructions.Where(instruction =>
                                CoveredRun().IsMatch(instruction.Text) || CoveredInstruction().IsMatch(instruction.Text)
                            )
                        );
                        plan.Report(
                            at,
                            Finding.Changed,
                            "project.runtimeImage",
                            $"The app runs on {line.RuntimeImage}, which has the dotnet user, ICU and time zones."
                        );
                        if (runs.Exists(run => run.Text == "RUN printenv"))
                            plan.Report(
                                at,
                                Finding.Info,
                                "project.printenvRemoved",
                                "Removed RUN printenv from the last stage, which only printed at build time."
                            );
                        if (!runs.Exists(run => run.Text.Contains("icu-libs", StringComparison.Ordinal)))
                            plan.Report(
                                at,
                                Finding.Info,
                                "project.icu",
                                "The app now has ICU, so it formats for cultures such as nb-NO, not the invariant culture."
                            );
                        continue;
                    }
                    plan.StaysOnAlpine = true;
                    plan.Report(
                        at,
                        Finding.Manual,
                        "project.runtimeStageOnAlpine",
                        $"The last stage stays on {repository}:{alpine}, without Studio's patches, since forms-app-dotnet has no shell for {other.Text}. Remove it, or copy what it adds from another stage."
                    );
                }

                plan.ReplaceImage(stage, $"{repository}:{alpine}");
            }

            plan.Result =
            [
                .. dockerfile
                    .Instructions.Where(instruction => !plan._remove.Contains(instruction))
                    .Select(instruction => plan._replace.GetValueOrDefault(instruction, instruction.Text)),
            ];
            return plan;
        }

        public void Write(DockerfileWriter writer)
        {
            foreach (var (instruction, text) in _replace)
                writer.ReplaceInstruction(instruction, text);
            writer.RemoveInstructions(_remove);
        }

        // Names another image in the stage's FROM, and leaves its options and name as they are.
        private void ReplaceImage(DockerfileStage stage, string image)
        {
            var words = stage.From.Text.Split(' ');
            var at = Array.IndexOf(words, stage.Image);
            words[at] = image;
            var text = string.Join(' ', words);
            if (text != stage.From.Text)
                _replace[stage.From] = text;
        }

        private void Report(
            Evidence? at,
            Func<string, string, ValueList<Evidence>, Finding> kind,
            string code,
            string message
        ) => _findings.Add(kind(code, message, at is null ? [] : [at]));
    }
}
