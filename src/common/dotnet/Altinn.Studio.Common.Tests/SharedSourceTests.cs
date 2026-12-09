using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace Altinn.Studio.Common.Tests;

// Altinn.Studio.Common has an Assert of its own, which the enclosing namespace would find first.
using Assert = Xunit.Assert;

public sealed class SharedSourceTests
{
    private const string PublicSymbol = "#if ALTINN_STUDIO_COMMON_PUBLIC";

    /// <summary>
    /// Another assembly may compile these files into itself, where a public type would become part of its public
    /// API. This reads each file as such an assembly compiles it, without <c>ALTINN_STUDIO_COMMON_PUBLIC</c>.
    /// </summary>
    [Fact]
    public void NoTopLevelType_IsPublicInAnotherAssembly()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "CommonSources");
        string[] files = Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories);
        Assert.NotEmpty(files);

        var publicTypes = new List<string>();
        foreach (string file in files)
        {
            string[] lines = File.ReadAllLines(file);
            bool onlyInCommon = false;
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line == PublicSymbol)
                {
                    onlyInCommon = true;
                }
                else if (onlyInCommon)
                {
                    onlyInCommon = line is not ("#else" or "#endif");
                }
                // The namespaces are file-scoped, so only a top-level declaration starts in the first column.
                else if (line == "public" || line.StartsWith("public ", StringComparison.Ordinal))
                {
                    publicTypes.Add($"{Path.GetRelativePath(root, file)}:{i + 1}: {line}");
                }
            }
        }

        Assert.Empty(publicTypes);
    }
}
