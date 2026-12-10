using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

/// <summary>
/// What the runtime gave the app, read when the page is asked for. It never holds a secret's value: the app secrets and
/// the provisioned secrets are listed by their configuration keys only.
/// </summary>
public sealed record Report(
    string Org,
    string App,
    DateTimeOffset At,
    string Host,
    string Framework,
    IReadOnlyList<StartupValue> StartupValues,
    IReadOnlyList<string> OtherEnvironmentVariables,
    RuntimeDirectory RuntimeDirectory,
    Identity Identity,
    Resources Resources,
    IReadOnlyList<PlatformCall> PlatformCalls
)
{
    // The startup values of runtime version 9, from src/common/app-contract/runtime-versions/9.json. The stand-in is
    // copied out of this repository, so it can't read the file.
    private static readonly string[] StartupValueNames =
    [
        "ASPNETCORE_ENVIRONMENT",
        "ASPNETCORE_HTTP_PORTS",
        "Kestrel__EndPoints__Http__Url",
        "ALTINN_ENVIRONMENT",
        "ALTINN_APP_VERSION",
        "ALTINN_RUNTIME_DIRECTORY",
        "ALTINN_KEYS_DIRECTORY",
        "OTEL_EXPORTER_OTLP_ENDPOINT",
        "OTEL_EXPORTER_OTLP_PROTOCOL",
        "OTEL_METRIC_EXPORT_INTERVAL",
        "OTEL_SERVICE_NAME",
        "OTEL_RESOURCE_ATTRIBUTES",
    ];

    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(5);

    public static async Task<Report> Create(
        string org,
        string app,
        string keys,
        HttpClient client,
        CancellationToken cancellationToken
    )
    {
        var environment = Environment
            .GetEnvironmentVariables()
            .Cast<System.Collections.DictionaryEntry>()
            .ToDictionary(e => (string)e.Key, e => (string?)e.Value, StringComparer.Ordinal);
        RuntimeDirectory directory = RuntimeDirectory.Read(environment.GetValueOrDefault("ALTINN_RUNTIME_DIRECTORY"));
        return new Report(
            org,
            app,
            DateTimeOffset.UtcNow,
            Environment.MachineName,
            RuntimeInformation.FrameworkDescription,
            [.. StartupValueNames.Select(name => new StartupValue(name, environment.GetValueOrDefault(name)))],
            // Only their names: the runtime gives no secret in the environment, but the image or the cluster could.
            [.. environment.Keys.Except(StartupValueNames).Order(StringComparer.Ordinal)],
            directory,
            Identity.Read(keys),
            Resources.Read(),
            await CallPlatform(org, app, directory.RuntimeConfiguration, client, cancellationToken)
        );
    }

    // The same requests through the platform proxy, at the endpoints the runtime configuration gives, and straight to
    // the platform, which adds neither the app's subscription key nor its platform access token. Storage and APIM let
    // anyone read an app's metadata, which Designer writes when it deploys the app. APIM refuses a request to Register
    // without a subscription key, and Register's organizations need a platform access token. The organization is
    // Digitaliseringsdirektoratet.
    private static async Task<IReadOnlyList<PlatformCall>> CallPlatform(
        string org,
        string app,
        IReadOnlyDictionary<string, string> configuration,
        HttpClient client,
        CancellationToken cancellationToken
    )
    {
        string? hostName = configuration.GetValueOrDefault("GeneralSettings:HostName");
        string? platform = hostName is null ? null : $"https://platform.{hostName}/";
        (string Name, string Needs, string Setting, string Api, string Path)[] requests =
        [
            (
                "The app's metadata in Storage",
                "nothing",
                "ApiStorageEndpoint",
                "storage/api/v1/",
                $"applications/{org}/{app}"
            ),
            (
                "An organization in Register",
                "a subscription key and a platform access token",
                "ApiRegisterEndpoint",
                "register/api/v1/",
                "organizations/991825827"
            ),
        ];
        var calls = requests.SelectMany(r =>
            new[]
            {
                Call(
                    client,
                    r.Name,
                    r.Needs,
                    "platform proxy",
                    configuration.GetValueOrDefault("PlatformSettings:" + r.Setting),
                    r.Path,
                    cancellationToken
                ),
                Call(
                    client,
                    r.Name,
                    r.Needs,
                    "directly",
                    platform is null ? null : platform + r.Api,
                    r.Path,
                    cancellationToken
                ),
            }
        );
        return await Task.WhenAll(calls);
    }

    private static async Task<PlatformCall> Call(
        HttpClient client,
        string name,
        string needs,
        string through,
        string? endpoint,
        string path,
        CancellationToken cancellationToken
    )
    {
        if (endpoint is null)
        {
            return new PlatformCall(
                name,
                needs,
                through,
                null,
                null,
                null,
                0,
                "The runtime configuration has no endpoint"
            );
        }

        string url = endpoint + path;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(CallTimeout);
        var watch = Stopwatch.StartNew();
        try
        {
            using HttpResponseMessage response = await client.GetAsync(url, timeout.Token);
            string body = await response.Content.ReadAsStringAsync(timeout.Token);
            return new PlatformCall(
                name,
                needs,
                through,
                url,
                (int)response.StatusCode,
                Shorten(body),
                watch.ElapsedMilliseconds,
                null
            );
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            string error =
                e is OperationCanceledException ? $"No answer within {CallTimeout.TotalSeconds}s" : e.Message;
            return new PlatformCall(name, needs, through, url, null, null, watch.ElapsedMilliseconds, error);
        }
    }

    private static string Shorten(string body)
    {
        string line = string.Join(' ', body.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length <= 300 ? line : line[..300] + "…";
    }
}

public sealed record StartupValue(string Name, string? Value);

/// <summary>
/// The runtime directory: its files, the runtime configuration as the files give it in order, and the configuration
/// keys of the secrets.
/// </summary>
public sealed record RuntimeDirectory(
    string? Path,
    IReadOnlyList<RuntimeFile> Files,
    IReadOnlyDictionary<string, string> RuntimeConfiguration,
    IReadOnlyList<string> AppSecrets,
    IReadOnlyDictionary<string, IReadOnlyList<string>> ProvisionedSecrets,
    IReadOnlyList<string> Errors
)
{
    public static RuntimeDirectory Read(string? path)
    {
        if (path is null || !Directory.Exists(path))
        {
            return new RuntimeDirectory(
                path,
                [],
                new Dictionary<string, string>(),
                [],
                new Dictionary<string, IReadOnlyList<string>>(),
                [path is null ? "ALTINN_RUNTIME_DIRECTORY is not set" : $"{path} is not a directory"]
            );
        }

        var errors = new List<string>();
        var files = List(path, path).ToList();

        var configuration = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (RuntimeFile file in files.Where(f => f.Path.StartsWith("runtime-config/", StringComparison.Ordinal)))
        {
            foreach ((string key, string value) in Keys(path, file.Path, errors))
            {
                configuration[key] = value;
            }
        }

        var provisioned = new SortedDictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (
            RuntimeFile file in files.Where(f => f.Path.StartsWith("provisioned-secrets/", StringComparison.Ordinal))
        )
        {
            provisioned[file.Path] = [.. Keys(path, file.Path, errors).Select(k => k.Key)];
        }

        return new RuntimeDirectory(
            path,
            files,
            configuration,
            [.. Keys(path, "app-secrets/secrets.json", errors).Select(k => k.Key)],
            provisioned,
            errors
        );
    }

    // A projected volume keeps its files in a folder named after its last update and links to them through ..data.
    // Those names start with two dots, and the links in the volume's root are the files the app sees.
    private static IEnumerable<RuntimeFile> List(string root, string directory)
    {
        foreach (string entry in Directory.EnumerateFileSystemEntries(directory).Order(StringComparer.Ordinal))
        {
            if (System.IO.Path.GetFileName(entry).StartsWith("..", StringComparison.Ordinal))
            {
                continue;
            }

            if (Directory.Exists(entry))
            {
                foreach (RuntimeFile file in List(root, entry))
                {
                    yield return file;
                }
            }
            else
            {
                yield return new RuntimeFile(System.IO.Path.GetRelativePath(root, entry), new FileInfo(entry).Length);
            }
        }
    }

    // The keys and values of a JSON file, as .NET's JSON configuration provider reads them.
    private static IEnumerable<KeyValuePair<string, string>> Keys(string root, string file, List<string> errors)
    {
        string path = System.IO.Path.Combine(root, file);
        if (!File.Exists(path))
        {
            errors.Add($"{file} does not exist");
            return [];
        }

        try
        {
            return new ConfigurationBuilder()
                .AddJsonFile(path, optional: false, reloadOnChange: false)
                .Build()
                .AsEnumerable()
                .Where(e => e.Value is not null)
                .Select(e => new KeyValuePair<string, string>(e.Key, e.Value!))
                .OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception e) when (e is InvalidDataException or FormatException or IOException or JsonException)
        {
            errors.Add($"{file} cannot be read: {e.Message}");
            return [];
        }
    }
}

public sealed record RuntimeFile(string Path, long Size);

/// <summary>
/// Who the app runs as, and what the container lets it do, from the kernel's view of the process and from writing
/// where an app may or may not write.
/// </summary>
public sealed record Identity(
    string User,
    string? Uid,
    string? Gid,
    string? Groups,
    string? CapEff,
    string? NoNewPrivs,
    string? Seccomp,
    IReadOnlyList<WriteCheck> Writes
)
{
    public static Identity Read(string keys)
    {
        var status = new Dictionary<string, string>(StringComparer.Ordinal);
        if (File.Exists("/proc/self/status"))
        {
            foreach (string line in File.ReadLines("/proc/self/status"))
            {
                if (line.Split(':', 2) is [var name, var value])
                {
                    status[name] = value.Trim();
                }
            }
        }

        return new Identity(
            Environment.UserName,
            Effective(status.GetValueOrDefault("Uid")),
            Effective(status.GetValueOrDefault("Gid")),
            status.GetValueOrDefault("Groups"),
            status.GetValueOrDefault("CapEff"),
            status.GetValueOrDefault("NoNewPrivs"),
            status.GetValueOrDefault("Seccomp"),
            [
                WriteCheck.Try("The root of the file system", "/", writable: false),
                WriteCheck.Try("The app's folder", AppContext.BaseDirectory, writable: false),
                WriteCheck.Try("The temporary folder", Path.GetTempPath(), writable: true),
                WriteCheck.Try("The keys directory", keys, writable: true),
            ]
        );
    }

    // The kernel lists the real, effective, saved and file system ids. The effective one decides access.
    private static string? Effective(string? ids) =>
        ids?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) is [_, var effective, ..] ? effective : null;
}

public sealed record WriteCheck(string What, string Directory, bool Expected, bool Writable, string? Error)
{
    public static WriteCheck Try(string what, string directory, bool writable)
    {
        string path = Path.Combine(directory, $".write-check-{Guid.NewGuid():N}");
        try
        {
            using (File.Create(path, 1, FileOptions.DeleteOnClose)) { }
            return new WriteCheck(what, directory, writable, true, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new WriteCheck(what, directory, writable, false, e.Message);
        }
    }
}

/// <summary>
/// The container's CPU and memory, as the kernel enforces them on its cgroup and as .NET sizes itself to them. The
/// kubelet sets cpu.max and memory.max from the limits, and cpu.weight from the CPU request. The memory request sets
/// nothing in the cgroup. A value is null where the file is missing, as outside cgroup v2.
/// </summary>
public sealed record Resources(
    string? CpuMax,
    string? CpuWeight,
    string? MemoryMax,
    string? MemoryCurrent,
    int ProcessorCount,
    long GcMemoryLimit
)
{
    public static Resources Read() =>
        new(
            Cgroup("cpu.max"),
            Cgroup("cpu.weight"),
            Cgroup("memory.max"),
            Cgroup("memory.current"),
            Environment.ProcessorCount,
            GC.GetGCMemoryInfo().TotalAvailableMemoryBytes
        );

    private static string? Cgroup(string file)
    {
        string path = Path.Combine("/sys/fs/cgroup", file);
        return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
    }
}

/// <summary>
/// A request to the platform. <see cref="Status"/> is null when there was no answer, and <see cref="Error"/> says why.
/// </summary>
public sealed record PlatformCall(
    string Name,
    string Needs,
    string Through,
    string? Url,
    int? Status,
    string? Body,
    long Milliseconds,
    string? Error
);
