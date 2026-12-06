using System;
using System.Text;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// The files that accepting a release reads: the project files, the index page and the settings of the UI folders that
/// <see cref="AppDescriptionReader"/> reads, and <c>deployment/app.yaml</c>.
/// </summary>
public sealed class ReleaseFiles : IAppSourceReader
{
    private static readonly UTF8Encoding _utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly AppDescriptionReader _description = new();
    private AppSpecDecision? _spec;

    /// <inheritdoc />
    public bool Accepts(AppFilePath path) => IsSpec(path) || _description.Accepts(path);

    /// <inheritdoc />
    public void Read(AppFilePath path, ReadOnlyMemory<byte> content)
    {
        if (!IsSpec(path))
        {
            _description.Read(path, content);
            return;
        }

        string text;
        try
        {
            text = _utf8.GetString(content.ToArray());
        }
        catch (DecoderFallbackException)
        {
            _spec = AppSpecDecision.Refused.Of(
                new AppSpecProblem("/", AppSpecProblemKind.Syntax, "The file is not UTF-8.")
            );
            return;
        }

        _spec = AppSpec.Accept(text);
    }

    /// <inheritdoc />
    public void Read(AppFilePath path, string content)
    {
        if (IsSpec(path))
        {
            _spec = AppSpec.Accept(content);
        }
        else
        {
            _description.Read(path, content);
        }
    }

    /// <summary>Whether a path is <c>deployment/app.yaml</c>.</summary>
    public static bool IsSpec(AppFilePath path) =>
        string.Equals(path.Value, AppSpec.FilePath, StringComparison.Ordinal);

    internal AppDescription Description() => _description.Build();

    // Null when the app has no deployment/app.yaml.
    internal AppSpecDecision? Spec => _spec;
}
