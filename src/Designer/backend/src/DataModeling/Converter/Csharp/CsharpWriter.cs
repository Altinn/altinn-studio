#nullable enable
using System.Text;

namespace Altinn.Studio.DataModeling.Converter.Csharp;

/// <summary>
/// Builds C# code whose lines end with <c>\n</c> on every platform, so that the code is the same wherever it is
/// generated. Text that is appended keeps the line breaks it has.
/// </summary>
internal sealed class CsharpWriter
{
    private readonly StringBuilder _code = new();

    public CsharpWriter Append(string text)
    {
        _code.Append(text);
        return this;
    }

    public CsharpWriter AppendLine(string line = "")
    {
        _code.Append(line).Append('\n');
        return this;
    }

    public override string ToString() => _code.ToString();
}
