#nullable disable
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Models;

namespace Altinn.App.Core.Tests.Helpers;

public class MimeTypeMapTests
{
    [Theory]
    [InlineData(".pdf")]
    [InlineData(".pDF")]
    public void GetMimeType_ShouldNotBe_CaseSensitive(string extension)
    {
        // Act
        var mimeType = MimeTypeMap.GetMimeType(extension);

        // Assert
        Assert.Equal("application/pdf", mimeType.ToString(), ignoreCase: true);
    }

    [Fact]
    public void GetMimeType_ShouldReturnCorrectMimeType_for_pdf()
    {
        // Arrange
        string extension = ".pdf";

        // Act
        var mimeType = MimeTypeMap.GetMimeType(extension);

        // Assert
        Assert.Equal("application/pdf", mimeType.ToString(), ignoreCase: true);
    }

    [Fact]
    public void GetMimeType_ShouldReturnCorrectMimeType_for_pdf_without_leading_dot()
    {
        // Arrange
        string extension = "pdf";

        // Act
        var mimeType = MimeTypeMap.GetMimeType(extension);

        // Assert
        Assert.Equal("application/pdf", mimeType.ToString(), ignoreCase: true);
    }

    [Fact]
    public void GetMimeType_ShouldReturnCorrectMimeType_for_zip()
    {
        // Arrange
        string extension = ".zip";

        // Act
        var mimeType = MimeTypeMap.GetMimeType(extension);

        // Assert
        Assert.Equal("application/zip", mimeType.ToString(), ignoreCase: true);
    }

    [Fact]
    public void GetMimeType_ShouldReturnCorrectMimeType_matching_x_zip_compressed()
    {
        // Arrange
        string extension = ".zip";

        // Act
        var mimeType = MimeTypeMap.GetMimeType(extension);

        // Assert
        Assert.True(mimeType.IsMatch("application/zip"));
        Assert.True(mimeType.IsMatch("application/x-zip-compressed"));
        Assert.False(mimeType.IsMatch("application/pdf"));
    }

    [Fact]
    public void GetMimeType_throws_ArgumentNullException_if_extension_null()
    {
        Action act = () => MimeTypeMap.GetMimeType(null);
        Assert.ThrowsAny<ArgumentNullException>(act);
    }

    [Fact]
    public void GetMimeType_returns_octetstream_for_unknown_fileextension()
    {
        var mimetype = MimeTypeMap.GetMimeType(".unknown");
        Assert.Equivalent(new MimeType("application/octet-stream"), mimetype, strict: true);
    }
}
