using System.Net;
using System.Text;

/// <summary>The report as a page, for a person who opens the app.</summary>
public static class ReportPage
{
    public static string Render(Report report)
    {
        var html = new StringBuilder();
        html.Append(
            $$"""
            <!doctype html>
            <html lang="en">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{{E(report.Org)}}/{{E(report.App)}}</title>
            <style>
            :root { color-scheme: light dark; --ok: #1a7f37; --bad: #cf222e; --muted: #6e7781; --line: #d0d7de; }
            @media (prefers-color-scheme: dark) { :root { --ok: #3fb950; --bad: #f85149; --muted: #8b949e; --line: #30363d; } }
            body { font: 14px/1.5 system-ui, sans-serif; margin: 0 auto; max-width: 72rem; padding: 1rem; }
            h1 { font-size: 1.4rem; margin-bottom: 0; } h2 { font-size: 1.1rem; margin-top: 2rem; }
            p.meta { color: var(--muted); margin-top: .25rem; }
            .scroll { overflow-x: auto; }
            table { border-collapse: collapse; width: 100%; }
            th, td { border-bottom: 1px solid var(--line); padding: .3rem .5rem; text-align: left; vertical-align: top; }
            td { font-family: ui-monospace, monospace; font-size: 13px; word-break: break-all; }
            .ok { color: var(--ok); } .bad { color: var(--bad); } .muted { color: var(--muted); }
            </style>
            </head>
            <body>
            <h1>{{E(report.Org)}}/{{E(report.App)}}</h1>
            <p class="meta">Pod {{E(report.Host)}} · {{E(report.Framework)}} · {{report.At:yyyy-MM-dd HH:mm:ss}} UTC ·
            <a href="?format=json">JSON</a></p>
            """
        );

        Section(
            html,
            "Startup values",
            ["Name", "Value"],
            report.StartupValues.Select(v => new[] { E(v.Name), v.Value is null ? Bad("missing") : E(v.Value) })
        );
        html.Append(
            $"<p class=\"muted\">Other environment variables: {E(string.Join(", ", report.OtherEnvironmentVariables))}</p>"
        );

        RuntimeDirectory directory = report.RuntimeDirectory;
        foreach (string error in directory.Errors)
        {
            html.Append($"<p class=\"bad\">{E(error)}</p>");
        }

        Section(
            html,
            $"Runtime directory {directory.Path}",
            ["File", "Bytes"],
            directory.Files.Select(f => new[] { E(f.Path), f.Size.ToString() })
        );
        Section(html, "App secrets", ["Configuration key"], directory.AppSecrets.Select(k => new[] { E(k) }));
        Section(
            html,
            "Provisioned secrets",
            ["File", "Configuration keys"],
            directory.ProvisionedSecrets.Select(p => new[] { E(p.Key), E(string.Join(", ", p.Value)) })
        );
        Section(
            html,
            "Runtime configuration",
            ["Key", "Value"],
            directory.RuntimeConfiguration.Select(c => new[] { E(c.Key), E(c.Value) })
        );

        Identity identity = report.Identity;
        Section(
            html,
            "Identity",
            ["", ""],
            [
                ["User", E(identity.User)],
                ["Effective uid", E(identity.Uid)],
                ["Effective gid", E(identity.Gid)],
                ["Groups", E(identity.Groups)],
                ["Effective capabilities", E(identity.CapEff)],
                ["No new privileges", E(identity.NoNewPrivs)],
                ["Seccomp mode", E(identity.Seccomp)],
            ]
        );
        Section(
            html,
            "Writes",
            ["Where", "Directory", "Writable", "Expected"],
            identity.Writes.Select(w =>
                new[]
                {
                    E(w.What),
                    E(w.Directory),
                    Marked(w.Writable == w.Expected, w.Writable ? "yes" : "no")
                        + (w.Error is null ? "" : $" <span class=\"muted\">{E(w.Error)}</span>"),
                    w.Expected ? "yes" : "no",
                }
            )
        );

        Resources resources = report.Resources;
        Section(
            html,
            "Resources",
            ["", "Value", "Read as"],
            [
                ["cpu.max, from the CPU limit", E(resources.CpuMax), E(Cpus(resources.CpuMax))],
                ["cpu.weight, from the CPU request", E(resources.CpuWeight), ""],
                ["memory.max, from the memory limit", E(resources.MemoryMax), E(Mebibytes(resources.MemoryMax))],
                ["memory.current", E(resources.MemoryCurrent), E(Mebibytes(resources.MemoryCurrent))],
                ["Processors .NET sees", resources.ProcessorCount.ToString(), ""],
                [
                    "Memory the garbage collector may use",
                    resources.GcMemoryLimit.ToString(),
                    E(Mebibytes(resources.GcMemoryLimit.ToString())),
                ],
            ]
        );

        Section(
            html,
            "Calls to the platform",
            ["Request", "Through", "Answer", "Body"],
            report.PlatformCalls.Select(c =>
                new[]
                {
                    $"{E(c.Name)}<br><span class=\"muted\">needs {E(c.Needs)}<br>{E(c.Url)}</span>",
                    E(c.Through),
                    c.Status is { } status
                        ? Marked(status < 300, status.ToString()) + $" <span class=\"muted\">{c.Milliseconds} ms</span>"
                        : Bad(c.Error ?? "no answer"),
                    E(c.Body),
                }
            )
        );

        html.Append("</body></html>");
        return html.ToString();
    }

    private static void Section(StringBuilder html, string title, string[] headers, IEnumerable<string[]> rows)
    {
        html.Append($"<h2>{E(title)}</h2><div class=\"scroll\"><table><thead><tr>");
        foreach (string header in headers)
        {
            html.Append($"<th>{E(header)}</th>");
        }

        html.Append("</tr></thead><tbody>");
        bool any = false;
        foreach (string[] row in rows)
        {
            any = true;
            html.Append("<tr>");
            foreach (string cell in row)
            {
                html.Append($"<td>{cell}</td>");
            }

            html.Append("</tr>");
        }

        if (!any)
        {
            html.Append($"<tr><td colspan=\"{headers.Length}\" class=\"muted\">None</td></tr>");
        }

        html.Append("</tbody></table></div>");
    }

    // cpu.max is the time the container may run in each period, or max, both in microseconds.
    private static string Cpus(string? max) =>
        max?.Split(' ') switch
        {
            ["max", _] => "no limit",
            [var quota, var period] when long.TryParse(quota, out long q) && long.TryParse(period, out long p) =>
                $"{(double)q / p:0.###} CPU",
            _ => "",
        };

    private static string Mebibytes(string? bytes) =>
        bytes switch
        {
            "max" => "no limit",
            _ when long.TryParse(bytes, out long b) => $"{b / 1048576.0:0.#} MiB",
            _ => "",
        };

    private static string E(string? text) => WebUtility.HtmlEncode(text ?? "");

    private static string Marked(bool ok, string text) => ok ? Ok(text) : Bad(text);

    private static string Ok(string text) => $"<span class=\"ok\">{E(text)}</span>";

    private static string Bad(string text) => $"<span class=\"bad\">{E(text)}</span>";
}
