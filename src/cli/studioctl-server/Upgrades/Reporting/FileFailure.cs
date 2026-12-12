namespace Altinn.Studio.Cli.Upgrade;

/// <summary>A local exception diagnostic and an indication of whether file access may be the cause.</summary>
internal sealed record FileFailure(string Diagnostic, bool AccessDenied) : UpgradeDetail
{
    internal static FileFailure From(Exception exception) => new(exception.Message, IsAccessFailure(exception));

    private static bool IsAccessFailure(Exception exception) =>
        exception switch
        {
            UnauthorizedAccessException => true,
            FileNotFoundException
            or DirectoryNotFoundException
            or DriveNotFoundException
            or PathTooLongException
            or EndOfStreamException => false,
            IOException => true,
            _ => false,
        };
}
