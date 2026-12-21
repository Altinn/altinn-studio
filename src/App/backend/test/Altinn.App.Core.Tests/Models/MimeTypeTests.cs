#nullable disable
using Altinn.App.Core.Models;
using Microsoft.Extensions.Primitives;

namespace Altinn.App.Core.Tests.Models;

public class MimeTypeTests
{
    [Fact]
    public void Equals_matches_string_to_type()
    {
        var mimeType = new MimeType("application/pdf");
        Assert.True(mimeType.Equals("application/pdf"));
    }

    [Fact]
    public void Equals_not_matches_string_to_type_no_aliases()
    {
        var mimeType = new MimeType("application/pdf");
        Assert.False(mimeType.Equals("application/zip"));
    }

    [Fact]
    public void Equals_matches_string_to_alias()
    {
        var mimeType = new MimeType("application/zip", "application/x-zip-compressed");
        Assert.True(mimeType.Equals("application/x-zip-compressed"));
    }

    [Fact]
    public void Equals_matches_stringvalues_to_type()
    {
        var mimeType = new MimeType("application/zip", "application/x-zip-compressed");
        Assert.True(mimeType.Equals(new StringValues("application/zip")));
    }

    [Fact]
    public void Equals_matches_mimetype_when_type_and_alias_equal()
    {
        var mimeType = new MimeType("application/zip", "application/x-zip-compressed");
        Assert.True(mimeType.Equals(new MimeType("application/zip", "application/x-zip-compressed")));
    }

    [Fact]
    public void Equals_not_matches_mimetype_when_type_not_equal()
    {
        var mimeType = new MimeType("application/zip", "application/x-zip-compressed");
        Assert.False(mimeType.Equals(new MimeType("application/x-zip-compressed", "application/x-zip-compressed")));
    }

    [Fact]
    public void Equals_not_matches_mimetype_when_alias_not_equal()
    {
        var mimeType = new MimeType("application/zip", "application/x-zip-compressed");
        Assert.False(mimeType.Equals(new MimeType("application/zip")));
    }

    [Fact]
    public void Equals_returns_false_when_object_is_null()
    {
        var mimeType = new MimeType("application/zip", "application/x-zip-compressed");
        Assert.False(mimeType.Equals(null));
    }

    [Fact]
    public void Equals_returns_false_when_unknown_object()
    {
        var mimeType = new MimeType("application/zip", "application/x-zip-compressed");
        Assert.False(mimeType.Equals(1));
    }
}
