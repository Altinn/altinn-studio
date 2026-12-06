using System;
using System.Collections.Generic;

namespace Altinn.Studio.Designer.Services.Implementation;

/// <summary>Reads which attributes a <c>.gitattributes</c> file sets, as git reads the file.</summary>
/// <remarks>
/// Each line that is not blank or a comment is a pattern and the attributes for it. A pattern in double quotes may
/// have spaces in it. An attribute is set as <c>name</c> or <c>name=value</c>, unset as <c>-name</c> and left
/// unspecified as <c>!name</c>. A macro, <c>[attr]name</c>, sets its attributes wherever it is used, so they count as
/// set where the macro is defined.
/// </remarks>
internal static class GitAttributes
{
    /// <summary>The attributes the file sets, of those given, in the order they first appear.</summary>
    public static List<string> Sets(string content, params string[] attributes)
    {
        var found = new List<string>();
        foreach (string rawLine in content.Split('\n'))
        {
            string line = rawLine.TrimStart('﻿').Trim(' ', '\t', '\r');
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            foreach (string attribute in SetAttributes(AfterPattern(line)))
            {
                if (Array.IndexOf(attributes, attribute) >= 0 && !found.Contains(attribute))
                {
                    found.Add(attribute);
                }
            }
        }

        return found;
    }

    // What follows the pattern: a pattern in double quotes, with backslash escapes, or up to the first space or tab.
    private static string AfterPattern(string line)
    {
        int i = 0;
        if (line[0] == '"')
        {
            for (i = 1; i < line.Length && line[i] != '"'; i++)
            {
                if (line[i] == '\\')
                {
                    i++;
                }
            }

            return i + 1 < line.Length ? line.Substring(i + 1) : string.Empty;
        }

        while (i < line.Length && line[i] is not (' ' or '\t'))
        {
            i++;
        }

        return line.Substring(i);
    }

    private static IEnumerable<string> SetAttributes(string attributes)
    {
        foreach (string token in attributes.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (token[0] is '-' or '!')
            {
                continue;
            }

            int equals = token.IndexOf('=', StringComparison.Ordinal);
            yield return equals < 0 ? token : token.Substring(0, equals);
        }
    }
}
