using System;
using System.Collections.Generic;
using System.Linq;

namespace Altinn.Studio.Designer.Services.Implementation;

/// <summary>Reads which attributes the <c>.gitattributes</c> files of a commit set, as git reads them.</summary>
/// <remarks>
/// Each line that is not blank or a comment is a pattern and the attributes for it. A pattern in double quotes may
/// have spaces in it. An attribute is set as <c>name</c>, given a value as <c>name=value</c>, unset as <c>-name</c>
/// and left unspecified as <c>!name</c>. git archive acts on <c>export-ignore</c> and <c>export-subst</c> only when
/// they are set, so this finds only those. Git discards a line with a name it does not allow, such as <c>#</c> after
/// the attributes, and a line whose pattern starts with <c>!</c>. A macro, <c>[attr]name</c>, is defined only in the
/// <c>.gitattributes</c> at the root, and sets its attributes where a line sets it.
/// </remarks>
internal static class GitAttributes
{
    private const string MacroPrefix = "[attr]";

    /// <summary>
    /// The attributes of those given that each file sets, directly or through a macro, in the order they first appear.
    /// </summary>
    /// <param name="files">The files, by their path in the commit, such as <c>.gitattributes</c> at the root.</param>
    /// <param name="attributes">The attributes to look for.</param>
    public static List<(string File, string Attribute)> Sets(
        IEnumerable<(string Path, string Content)> files,
        params string[] attributes
    )
    {
        List<(string Path, string Content)> all = [.. files];
        Dictionary<string, List<string>> macros = Macros(
            all.Where(f => string.Equals(f.Path, ".gitattributes", StringComparison.Ordinal)).Select(f => f.Content)
        );

        var found = new List<(string, string)>();
        foreach ((string path, string content) in all)
        {
            foreach (List<string> set in Lines(content).Where(l => !l.IsMacro).Select(l => l.Set))
            {
                foreach (string attribute in Expand(set, macros))
                {
                    if (Array.IndexOf(attributes, attribute) >= 0 && !found.Contains((path, attribute)))
                    {
                        found.Add((path, attribute));
                    }
                }
            }
        }

        return found;
    }

    /// <summary>The attributes of those given that one file sets, with no macros from elsewhere.</summary>
    public static List<string> Sets(string content, params string[] attributes) =>
        [.. Sets([(".gitattributes", content)], attributes).Select(f => f.Attribute)];

    // The macros a file defines, by name, with the attributes each sets.
    private static Dictionary<string, List<string>> Macros(IEnumerable<string> contents)
    {
        var macros = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (string content in contents)
        {
            foreach ((bool isMacro, string pattern, List<string> set) in Lines(content))
            {
                if (isMacro)
                {
                    macros[pattern.Substring(MacroPrefix.Length)] = set;
                }
            }
        }

        return macros;
    }

    // What a line sets, with each macro it sets replaced by what the macro sets, also through other macros.
    private static IEnumerable<string> Expand(List<string> set, Dictionary<string, List<string>> macros)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>(Enumerable.Reverse(set));
        while (pending.Count > 0)
        {
            string attribute = pending.Pop();
            if (!seen.Add(attribute))
            {
                continue;
            }

            yield return attribute;
            if (macros.TryGetValue(attribute, out List<string>? expansion))
            {
                foreach (string expanded in Enumerable.Reverse(expansion))
                {
                    pending.Push(expanded);
                }
            }
        }
    }

    // The lines git keeps, each with its pattern and the attributes it sets.
    private static IEnumerable<(bool IsMacro, string Pattern, List<string> Set)> Lines(string content)
    {
        foreach (string rawLine in content.Split('\n'))
        {
            string line = rawLine.TrimStart('﻿').Trim(' ', '\t', '\r');
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            (string pattern, string attributeText) = SplitPattern(line);
            bool isMacro = pattern.StartsWith(MacroPrefix, StringComparison.Ordinal);
            if (
                pattern.Length == 0
                || pattern[0] == '!'
                || (isMacro && !IsName(pattern.Substring(MacroPrefix.Length)))
                || SetAttributes(attributeText) is not { } set
            )
            {
                continue;
            }

            yield return (isMacro, pattern, set);
        }
    }

    // The pattern, which is in double quotes with backslash escapes or runs up to the first space or tab, and what
    // follows it.
    private static (string Pattern, string Attributes) SplitPattern(string line)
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

            return i + 1 < line.Length ? (line.Substring(0, i + 1), line.Substring(i + 1)) : (line, string.Empty);
        }

        while (i < line.Length && line[i] is not (' ' or '\t'))
        {
            i++;
        }

        return (line.Substring(0, i), line.Substring(i));
    }

    // The attributes a line sets, or null when git discards the line for a name it does not allow.
    // An attribute named twice on a line has the state of the last, as in git.
    private static List<string>? SetAttributes(string attributes)
    {
        var set = new List<string>();
        foreach (string token in attributes.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            bool unsets = token[0] is '-' or '!';
            string withoutPrefix = unsets ? token.Substring(1) : token;
            int equals = withoutPrefix.IndexOf('=', StringComparison.Ordinal);
            string name = equals < 0 ? withoutPrefix : withoutPrefix.Substring(0, equals);
            if (!IsName(name))
            {
                return null;
            }

            set.Remove(name);
            if (!unsets && equals < 0)
            {
                set.Add(name);
            }
        }

        return set;
    }

    // As git allows: letters, digits, -, . and _, not starting with -.
    private static bool IsName(string name) =>
        name.Length > 0
        && name[0] != '-'
        && name.All(c => c is '-' or '.' or '_' or (>= '0' and <= '9') or (>= 'a' and <= 'z') or (>= 'A' and <= 'Z'));
}
