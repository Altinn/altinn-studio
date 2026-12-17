using System.Text.RegularExpressions;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

internal sealed partial record V9Framework(string Current, Version Version, string Target)
{
    public const string Base = "net11.0";
    private static readonly Version _version = new(11, 0);

    public bool IsNewer => Version > _version;

    public bool Write(ProjectFileWriter writer)
    {
        if (IsNewer || Current.Equals(Target, StringComparison.OrdinalIgnoreCase))
            return false;

        writer.SetProperty("TargetFramework", Target);
        return true;
    }

    public static V9Framework? For(ProjectFile? project)
    {
        var framework = project?.Properties.FirstOrDefault(property =>
            property.Name.Equals("TargetFramework", StringComparison.OrdinalIgnoreCase)
        );
        return framework is not null && ReadFramework(framework.Value) is var (version, platform)
            ? new V9Framework(framework.Value, Version.Parse(version), Base + platform)
            : null;
    }

    internal static (string Version, string Platform)? ReadFramework(string value) =>
        FrameworkPattern().Match(value) is { Success: true } match
            ? (match.Groups["version"].Value, match.Groups["platform"].Value)
            : null;

    [GeneratedRegex(
        @"^net(?<version>\d+\.\d+)(?<platform>-[a-z][a-z0-9.]*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000
    )]
    private static partial Regex FrameworkPattern();
}
