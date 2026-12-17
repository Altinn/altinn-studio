using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Altinn.Studio.Common.Domain.App;

// Reads the more routes into a v8 app: the IngressRoute in deployment/templates, which the pipeline puts in the
// chart's customIngressRoutes in place of the values', or else customIngressRoutes in the values. Each route carries
// over when it leads to the app's own Service, on hosts of the environments' domains, under paths that
// deployment/app.yaml takes, by the gateway's rule for a path: the path with what follows it, or the path without its
// last slash. A host is in one environment's domain, and every environment deploys the same routes, so a route leads
// anywhere only in the environment of its host. It carries over to that environment.
internal sealed class V8RouteReader(AppIdentifier? identifier)
{
    private const string HstsMiddleware = "hsts-header";

    // A host of an environment: the service owner's name, apps, and the environment's domain.
    private static readonly Regex _host = new(
        @"^(?<name>[a-z0-9-]+)\.apps\.((?<production>altinn\.no)|(?<environment>tt02)\.altinn\.no|(?<environment>[a-z0-9]+)\.altinn\.cloud)$",
        RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1)
    );

    private readonly List<V8Setting> _outcomes = [];
    private (Dictionary<RuntimeEnvironment, AppRoutes> Routes, bool Carried)? _template;

    // What became of the template, which every environment reads.
    public IEnumerable<V8Setting> Outcomes => _outcomes;

    public void ReadTemplate(AppPath path, YamlNode root)
    {
        if (
            _template is not null
            || root is not YamlNode.Mapping document
            || document["kind"] is not YamlNode.Scalar { Text: "IngressRoute" }
        )
        {
            // The pipeline refuses a second file, or one that is not an IngressRoute, so no deploy read it.
            _outcomes.Add(new V8Setting(path, "kind", root.Line, V8SettingOutcome.NotApplied, V8SettingReason.Route));
            return;
        }

        List<Pair>? pairs = Route(document["spec"] as YamlNode.Mapping);
        bool carried = pairs is not null;
        _template = (ByEnvironment(pairs ?? []), carried);
        _outcomes.Add(
            new V8Setting(
                path,
                "spec.routes",
                (document["spec"] ?? root).Line,
                carried ? V8SettingOutcome.Carried : V8SettingOutcome.NotApplied,
                carried ? null : V8SettingReason.Route
            )
        );
    }

    // The routes each environment gets, by the environment.
    public Dictionary<RuntimeEnvironment, AppRoutes> Read(YamlNode.Mapping values, V8ValuesReader.Result result)
    {
        if (_template is { } template)
        {
            if (values["customIngressRoutes"] is not null)
            {
                result.Set("customIngressRoutes", V8SettingOutcome.NoEffect);
            }

            return template.Routes;
        }

        if (values["customIngressRoutes"] is not { } node)
        {
            return [];
        }

        if (node is YamlNode.Sequence { Items.Count: 0 })
        {
            result.Set("customIngressRoutes", V8SettingOutcome.LeftOut);
            return [];
        }

        var pairs = new List<Pair>();
        bool carried = node is YamlNode.Sequence;
        foreach (YamlNode item in (node as YamlNode.Sequence)?.Items ?? [])
        {
            List<Pair>? route = Route(item as YamlNode.Mapping);
            carried &= route is not null;
            pairs.AddRange(route ?? []);
        }

        result.Set(
            "customIngressRoutes",
            carried ? V8SettingOutcome.Carried : V8SettingOutcome.NotApplied,
            V8SettingReason.Route
        );
        return carried ? ByEnvironment(pairs) : [];
    }

    // Where a route leads: in an environment, on another name of the service owner or under another path than the
    // app's own, or both.
    private readonly record struct Pair(RuntimeEnvironment Environment, string? HostName, string? Path);

    // Where the routes of an IngressRoute's spec, or of an item of customIngressRoutes, lead, which have the same
    // fields: entry points, and routes with a rule, services and middlewares. Null when one does not carry over.
    private List<Pair>? Route(YamlNode.Mapping? spec)
    {
        if (identifier is not { } app)
        {
            return null;
        }

        if (spec?["routes"] is not YamlNode.Sequence { Items.Count: > 0 } routes || !EntryPoints(spec["entryPoints"]))
        {
            return null;
        }

        string release = $"{app.Org}-{app.App}";
        string ownPath = $"/{app.Org}/{app.App}/";
        var pairs = new List<Pair>();
        foreach (YamlNode item in routes.Items)
        {
            if (
                item is not YamlNode.Mapping route
                || route["kind"] is not YamlNode.Scalar { Text: "Rule" }
                || route["priority"] is not null
                || route["services"] is not YamlNode.Sequence { Items.Count: 1 } services
                || services.Items[0] is not YamlNode.Mapping service
                || service["name"] is not YamlNode.Scalar { Text: var name }
                || name != release + "-deployment"
                || V8Deployment.Integer(service["port"]) != 80
                || !Middlewares(route["middlewares"], release + "-deployment")
                || route["match"] is not YamlNode.Scalar { Kind: YamlScalarKind.Text } match
                || Rule(match.Text) is not { } rule
            )
            {
                return null;
            }

            foreach ((string host, string path) in rule)
            {
                if (
                    _host.Match(host) is not { Success: true } hostMatch
                    || EnvironmentOf(hostMatch) is not { } environment
                    || (path != ownPath && !AppRoutes.IsPath(path))
                )
                {
                    return null;
                }

                string hostName = hostMatch.Groups["name"].Value;
                if (hostName != app.Org.ToString() && !AppRoutes.IsHostName(hostName))
                {
                    return null;
                }

                pairs.Add(
                    new Pair(
                        environment,
                        hostName == app.Org.ToString() ? null : hostName,
                        path == ownPath ? null : path
                    )
                );
            }
        }

        return pairs;
    }

    private static RuntimeEnvironment? EnvironmentOf(Match host)
    {
        if (host.Groups["production"].Success)
        {
            return RuntimeEnvironment.Production;
        }

        string name = host.Groups["environment"].Value;
        return name != "prod" && RuntimeEnvironment.TryParse(name, out RuntimeEnvironment environment)
            ? environment
            : null;
    }

    // The routes of each environment: its other names and paths. An environment whose routes lead only where the
    // app's own route does has none.
    private static Dictionary<RuntimeEnvironment, AppRoutes> ByEnvironment(List<Pair> pairs)
    {
        var routes = new Dictionary<RuntimeEnvironment, AppRoutes>();
        foreach (IGrouping<RuntimeEnvironment, Pair> environment in pairs.GroupBy(p => p.Environment))
        {
            string[] hostNames =
            [
                .. environment.Select(p => p.HostName).OfType<string>().Distinct(StringComparer.Ordinal),
            ];
            string[] paths = [.. environment.Select(p => p.Path).OfType<string>().Distinct(StringComparer.Ordinal)];
            if (hostNames.Length > 0 || paths.Length > 0)
            {
                routes[environment.Key] = new AppRoutes([.. hostNames], [.. paths]);
            }
        }

        return routes;
    }

    private static bool EntryPoints(YamlNode? node) =>
        node is null
        || (
            node is YamlNode.Sequence entryPoints
            && entryPoints.Items.All(e => e is YamlNode.Scalar { Text: "http" or "https" })
        );

    // The gateway's HSTS header, and the network proxy's middleware of the app, which the chart adds.
    private static bool Middlewares(YamlNode? node, string own) =>
        node is null
        || (
            node is YamlNode.Sequence middlewares
            && middlewares.Items.All(m =>
                m is YamlNode.Mapping middleware
                && middleware["name"] is YamlNode.Scalar { Text: var name }
                && (name == HstsMiddleware || name == own)
            )
        );

    // The hosts and paths a rule matches, each a host and a path with what follows it, when it matches exactly such
    // pairs and the paths without their last slash. Null for any other rule.
    internal static List<(string Host, string Path)>? Rule(string rule)
    {
        var parser = new RuleParser(rule);
        if (parser.Expression() is not { } terms || !parser.AtEnd)
        {
            return null;
        }

        var prefixes = new HashSet<(string, string)>();
        var exact = new HashSet<(string, string)>();
        foreach (List<(string Kind, string Value)> term in terms)
        {
            string[] hosts = [.. term.Where(a => a.Kind == "Host").Select(a => a.Value)];
            var pathAtoms = term.Where(a => a.Kind != "Host").ToList();
            if (hosts.Length != 1 || pathAtoms.Count != 1)
            {
                return null;
            }

            (pathAtoms[0].Kind == "PathPrefix" ? prefixes : exact).Add((hosts[0], pathAtoms[0].Value));
        }

        // Each path with what follows it ends with a slash, and comes with the path without it, and nothing else.
        if (
            prefixes.Any(p =>
                p.Item2.Length == 0
                || p.Item2[p.Item2.Length - 1] != '/'
                || !exact.Contains((p.Item1, p.Item2.TrimEnd('/')))
            )
            || exact.Count != prefixes.Count
        )
        {
            return null;
        }

        return [.. prefixes.OrderBy(p => p.Item1, StringComparer.Ordinal).ThenBy(p => p.Item2, StringComparer.Ordinal)];
    }

    // Reads a rule of Host, PathPrefix and Path, with && and || and parentheses, as the terms of an or of ands.
    private sealed class RuleParser(string rule)
    {
        private int _at;

        public bool AtEnd
        {
            get
            {
                SkipSpaces();
                return _at == rule.Length;
            }
        }

        public List<List<(string Kind, string Value)>>? Expression()
        {
            var terms = new List<List<(string, string)>>();
            do
            {
                if (Term() is not { } term)
                {
                    return null;
                }

                terms.AddRange(term);
            } while (Take("||"));

            return terms;
        }

        // An and of factors, as an or of ands.
        private List<List<(string, string)>>? Term()
        {
            List<List<(string, string)>> terms =
            [
                [],
            ];
            do
            {
                if (Factor() is not { } factor)
                {
                    return null;
                }

                terms = [.. terms.SelectMany(left => factor.Select(right => left.Concat(right).ToList()))];
                if (terms.Count > 64)
                {
                    return null;
                }
            } while (Take("&&"));

            return terms;
        }

        private List<List<(string, string)>>? Factor()
        {
            if (Take("("))
            {
                List<List<(string, string)>>? inner = Expression();
                return inner is not null && Take(")") ? inner : null;
            }

            foreach (string kind in new[] { "PathPrefix", "Path", "Host" })
            {
                if (Take(kind + "(`"))
                {
                    int end = rule.IndexOf('`', _at);
                    if (end < 0)
                    {
                        return null;
                    }

                    string value = rule.Substring(_at, end - _at);
                    _at = end + 1;
                    return Take(")")
                        ?
                        [
                            [(kind, value)],
                        ]
                        : null;
                }
            }

            return null;
        }

        private bool Take(string token)
        {
            SkipSpaces();
            if (string.CompareOrdinal(rule, _at, token, 0, token.Length) != 0)
            {
                return false;
            }

            _at += token.Length;
            return true;
        }

        private void SkipSpaces()
        {
            while (_at < rule.Length && rule[_at] == ' ')
            {
                _at++;
            }
        }
    }
}
