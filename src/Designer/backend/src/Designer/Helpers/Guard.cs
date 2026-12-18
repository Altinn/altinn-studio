#nullable disable
using System;
using System.IO;
using System.Threading.Tasks;
using System.Xml;

namespace Altinn.Studio.Designer.Helpers;

/// <summary>
/// Helper methods to assert null/empty/whitespace
/// </summary>
public static class Guard
{
    /// <summary>
    /// The assert string value not null or white space.
    /// </summary>
    /// <param name="value"> The argument value. </param>
    /// <param name="argumentName">  The argument name.  </param>
    /// <exception cref="ArgumentException">Thrown if value is null or whitespace. </exception>
    public static void AssertArgumentNotNullOrWhiteSpace(string value, string argumentName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Argument null or whitespace.", argumentName ?? "??");
        }
    }

    public static void AssertValidateOrganization(string org)
    {
        AssertNotNullOrEmpty(org, nameof(org));
        if (!IsValidOrganization(org))
        {
            throw new ArgumentException("Provided organization name is not valid");
        }
    }

    /// <summary>
    /// Whether an organization name is valid, as <see cref="AssertValidateOrganization"/> asserts.
    /// </summary>
    public static bool IsValidOrganization(string org) =>
        !string.IsNullOrEmpty(org) && AltinnRegexes.AltinnOrganizationNameRegex().IsMatch(org);

    /// <summary>
    /// Asserts value not null.
    /// </summary>
    /// <param name="value"> The value. </param>
    /// <param name="argumentName"> The argument name.  </param>
    /// <exception cref="ArgumentNullException">Thrown if value is null </exception>
    public static void AssertArgumentNotNull(object value, string argumentName)
    {
        if (value == null)
        {
            throw new ArgumentNullException(argumentName ?? "?");
        }
    }

    /// <summary>
    /// Assert that
    /// </summary>
    /// <param name="paramValue">Parameter value to be checked.</param>
    /// <param name="paramName">Parameter name.</param>
    public static void AssertNotNullOrEmpty(string paramValue, string paramName)
    {
        if (string.IsNullOrEmpty(paramValue))
        {
            throw new ArgumentException($"'{paramName}' cannot be null or empty.", nameof(paramName));
        }
    }

    /// <summary>
    /// Determines whether a name is safe to use as a single path segment. "." is rejected alongside ".."
    /// because <c>App/ui/./</c> normalizes to <c>App/ui</c>.
    /// </summary>
    /// <param name="name">The name to check.</param>
    /// <returns>True if the name can be used as a single path segment.</returns>
    public static bool IsSafePathSegment(string name)
    {
        return !string.IsNullOrEmpty(name)
            && name is not "." and not ".."
            && !name.Contains('/')
            && !name.Contains('\\');
    }

    /// <summary>
    /// Assert that a full path to a sub directory is below a full path to a parent directory.
    /// </summary>
    /// <param name="parentDirectory">Full path to the parent directory.</param>
    /// <param name="subDirectory">Full path to the sub directory including the parent directory.</param>
    public static void AssertSubDirectoryWithinParentDirectory(string parentDirectory, string subDirectory)
    {
        if (!subDirectory.StartsWith(parentDirectory))
        {
            throw new ArgumentException(
                $"The sub directory '{subDirectory}' must be below the parent directory '{parentDirectory}'."
            );
        }
    }

    /// <summary>
    /// Assert that a full path to a file is below a full path to a parent directory.
    /// </summary>
    /// <param name="parentDirectory">Full path to the parent directory.</param>
    /// <param name="filePath">Full path to a file including the parent directory.</param>
    public static void AssertFilePathWithinParentDirectory(string parentDirectory, string filePath)
    {
        if (!filePath.StartsWith(parentDirectory))
        {
            throw new ArgumentException(
                $"The file '{filePath}' must be below the parent directory '{parentDirectory}'."
            );
        }
    }

    /// <summary>
    /// Assert that a specified directory exists.
    /// </summary>
    /// <param name="directoryPath">Full path to directory.</param>
    public static void AssertDirectoryExists(string directoryPath)
    {
        if (!Directory.Exists(directoryPath))
        {
            throw new DirectoryNotFoundException($"Could not find the specified directory at '{directoryPath}'");
        }
    }

    public static void AssertValidEnvironmentName(string environmentName)
    {
        if (
            string.IsNullOrWhiteSpace(environmentName)
            || environmentName.Length > 100
            || !AltinnRegexes.AltinnEnvironmentNameRegex().IsMatch(environmentName)
        )
        {
            throw new ArgumentException("The environment name is invalid.");
        }
    }

    /// <summary>
    /// Assert that a file has a specific extension.
    /// </summary>
    /// <param name="fileName">The fileName, full path, relative path or just the name, to verify.</param>
    /// <param name="fileExtension">The extension the filename should have including the leading . e.g. '.xsd'.</param>
    public static void AssertFileExtensionIsOfType(string fileName, string fileExtension)
    {
        var fileInfo = new FileInfo(fileName);
        if (fileInfo.Extension.ToLower() != fileExtension.ToLower())
        {
            throw new ArgumentException($"The file {fileName} must be of type {fileExtension}.");
        }
    }

    /// <summary>
    /// Assert that a repository name is valid.
    /// </summary>
    /// <param name="repoName">The repository name.</param>
    public static void AssertValidAppRepoName(string repoName)
    {
        if (!IsValidAppRepoName(repoName))
        {
            throw new ArgumentException($"The repository name {repoName} is invalid.");
        }
    }

    /// <summary>
    /// Whether a repository name is valid, as <see cref="AssertValidAppRepoName"/> asserts.
    /// </summary>
    public static bool IsValidAppRepoName(string repoName) =>
        !string.IsNullOrEmpty(repoName) && AltinnRegexes.AltinnAppNameRegex().IsMatch(repoName);

    public static void AssertValidRepoBranchName(string branchName)
    {
        if (string.IsNullOrEmpty(branchName) || !AltinnRegexes.AltinnBranchNameRegex().IsMatch(branchName))
        {
            throw new ArgumentException($"The branch name {branchName} is invalid.");
        }
    }

    public static async Task AssertValidXmlStreamAndRewindAsync(Stream xmlStream)
    {
        XmlReaderSettings settings = new XmlReaderSettings
        {
            ConformanceLevel = ConformanceLevel.Document,
            Async = true,
        };
        try
        {
            using XmlReader reader = XmlReader.Create(xmlStream, settings);
            while (await reader.ReadAsync())
            {
                // Check if node is formatted correctly
            }
        }
        catch (XmlException)
        {
            throw new ArgumentException("Invalid xml stream.");
        }
        finally
        {
            xmlStream.Seek(0, SeekOrigin.Begin);
        }
    }
}
