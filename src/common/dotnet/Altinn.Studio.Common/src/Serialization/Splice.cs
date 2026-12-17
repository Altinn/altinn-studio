using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Altinn.Studio.Common.Serialization;

internal readonly struct Splice
{
    public Splice(int start, int end, string text)
    {
        Start = start;
        End = end;
        Text = text;
    }

    public int Start { get; }
    public int End { get; }
    public string Text { get; }

    internal static string Apply(string source, List<Splice> splices, string overlapMessage)
    {
        if (splices.Count == 0)
            return source;
        var result = new StringBuilder(source.Length + 64);
        int cursor = 0;
        // OrderBy is stable, so insertions at the same offset keep their order.
        foreach (var splice in splices.OrderBy(static splice => splice.Start))
        {
            if (splice.Start < cursor)
                throw new InvalidOperationException(overlapMessage);
            result.Append(source, cursor, splice.Start - cursor).Append(splice.Text);
            cursor = splice.End;
        }
        return result.Append(source, cursor, source.Length - cursor).ToString();
    }
}
