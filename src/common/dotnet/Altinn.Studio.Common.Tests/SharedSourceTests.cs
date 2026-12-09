using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace Altinn.Studio.Common.Tests;

// Altinn.Studio.Common has an Assert of its own, which the enclosing namespace would find first.
using Assert = Xunit.Assert;

public sealed class SharedSourceTests
{
    /// <summary>
    /// Another assembly may compile these files into itself, where a plain <c>public</c> type would become part of
    /// its public API. A type is public through <c>#if ALTINN_STUDIO_COMMON_PUBLIC</c>, which leaves the keyword alone
    /// on its line.
    /// </summary>
    [Fact]
    public void NoTopLevelType_IsPublicInAnotherAssembly()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "CommonSources");
        string[] files = Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories);
        Assert.NotEmpty(files);

        var plainPublic = new List<string>();
        foreach (string file in files)
        {
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                // The namespaces are file-scoped, so only a top-level declaration starts in the first column.
                if (lines[i].StartsWith("public ", StringComparison.Ordinal))
                {
                    plainPublic.Add($"{Path.GetRelativePath(root, file)}:{i + 1}: {lines[i]}");
                }
            }
        }

        Assert.Empty(plainPublic);
    }
}
