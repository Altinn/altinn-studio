using System.Text;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9.RuleFunctions;

/// <summary>Line-oriented builder that manages four-space C# indentation.</summary>
internal sealed class IndentedStringBuilder
{
    private readonly StringBuilder _builder = new();
    private int _indent;

    public void Indent() => _indent++;

    public void Unindent() => _indent = Math.Max(0, _indent - 1);

    public void AppendLine() => _builder.Append('\n');

    public void AppendLine(string line)
    {
        if (line.Length > 0)
            _builder.Append(' ', _indent * 4).Append(line);
        _builder.Append('\n');
    }

    public void OpenBrace()
    {
        AppendLine("{");
        Indent();
    }

    public void CloseBrace()
    {
        Unindent();
        AppendLine("}");
    }

    public override string ToString() => _builder.ToString();
}
