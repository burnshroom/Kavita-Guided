using System;
using System.Linq;
using Kavita.Models.Entities;
using Kavita.Services.GuidedView;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;

namespace Kavita.Services.Tests;

public class GuidedViewValidatorTests
{
    private readonly GuidedViewValidator _validator;
    private readonly MangaFile _file = new() { FilePath = "test.cbz", Pages = 2, Format = Kavita.Models.Entities.Enums.MangaFormat.Archive };

    public GuidedViewValidatorTests()
    {
        var loggerMock = Substitute.For<ILogger<GuidedViewValidator>>();
        _validator = new GuidedViewValidator(loggerMock);
    }

    [Fact]
    public void ValidateCanonicalMetadata_NullMetadata_ReturnsEmpty()
    {
        var result = _validator.ValidateCanonicalMetadata(_file, null);
        Assert.NotNull(result);
        Assert.Empty(result);
    }

    [Fact]
    public void ValidateCanonicalMetadata_WhitespaceMetadata_ReturnsEmpty()
    {
        var result = _validator.ValidateCanonicalMetadata(_file, "   ");
        Assert.NotNull(result);
        Assert.Empty(result);
    }

    [Fact]
    public void ValidateCanonicalMetadata_OversizedMetadata_ReturnsNull()
    {
        var validPrefix = "{\"version\":1,\"pages\":[]}";
        var oversized = validPrefix.PadRight(Kavita.Models.Constants.GuidedViewConstants.MaxGuidedViewMetadataLength + 1, ' ');
        var result = _validator.ValidateCanonicalMetadata(_file, oversized);
        Assert.Null(result);
    }

    [Fact]
    public void ValidateCanonicalMetadata_WrongCanonicalVersion_ReturnsNull()
    {
        var json = "{\"version\":2,\"pages\":[]}";
        var result = _validator.ValidateCanonicalMetadata(_file, json);
        Assert.Null(result);
    }

    [Fact]
    public void ValidateCanonicalMetadata_NullPages_ReturnsNull()
    {
        var json = "{\"version\":1,\"pages\":null}";
        var result = _validator.ValidateCanonicalMetadata(_file, json);
        Assert.Null(result);
    }

    [Fact]
    public void ValidateCanonicalMetadata_NullPage_ReturnsNull()
    {
        var json = "{\"version\":1,\"pages\":[null]}";
        var result = _validator.ValidateCanonicalMetadata(_file, json);
        Assert.Null(result);
    }

    [Fact]
    public void ValidateCanonicalMetadata_NegativePageIndex_ReturnsNull()
    {
        var json = "{\"version\":1,\"pages\":[{\"pageIndex\":-1,\"panels\":[]}]}";
        var result = _validator.ValidateCanonicalMetadata(_file, json);
        Assert.Null(result);
    }

    [Fact]
    public void ValidateCanonicalMetadata_PageIndexEqualToFilePages_ReturnsNull()
    {
        // _file.Pages = 2, so pageIndex 2 is invalid (0-based)
        var json = "{\"version\":1,\"pages\":[{\"pageIndex\":2,\"panels\":[]}]}";
        var result = _validator.ValidateCanonicalMetadata(_file, json);
        Assert.Null(result);
    }

    [Theory]
    [InlineData("NaN", "0", "1", "1")]
    [InlineData("0", "Infinity", "1", "1")]
    [InlineData("0", "0", "-Infinity", "1")]
    public void ValidateCanonicalMetadata_NaNOrInfinityCoordinate_ReturnsNull(string x, string y, string w, string h)
    {
        var json = $"{{\"version\":1,\"pages\":[{{\"pageIndex\":0,\"panels\":[{{\"x\":{x},\"y\":{y},\"width\":{w},\"height\":{h}}}]}}]}}";
        var result = _validator.ValidateCanonicalMetadata(_file, json);
        Assert.Null(result);
    }

    [Theory]
    [InlineData("-0.1", "0", "0.5", "0.5")]
    [InlineData("0", "-0.1", "0.5", "0.5")]
    public void ValidateCanonicalMetadata_NegativeXY_ReturnsNull(string x, string y, string w, string h)
    {
        var json = $"{{\"version\":1,\"pages\":[{{\"pageIndex\":0,\"panels\":[{{\"x\":{x},\"y\":{y},\"width\":{w},\"height\":{h}}}]}}]}}";
        var result = _validator.ValidateCanonicalMetadata(_file, json);
        Assert.Null(result);
    }

    [Theory]
    [InlineData("0", "0", "0", "0.5")]
    [InlineData("0", "0", "0.5", "0")]
    public void ValidateCanonicalMetadata_ZeroWidthHeight_ReturnsNull(string x, string y, string w, string h)
    {
        var json = $"{{\"version\":1,\"pages\":[{{\"pageIndex\":0,\"panels\":[{{\"x\":{x},\"y\":{y},\"width\":{w},\"height\":{h}}}]}}]}}";
        var result = _validator.ValidateCanonicalMetadata(_file, json);
        Assert.Null(result);
    }

    [Fact]
    public void ValidateCanonicalMetadata_XPlusWidthExactlyOne_Succeeds()
    {
        var json = "{\"version\":1,\"pages\":[{\"pageIndex\":0,\"panels\":[{\"x\":0.5,\"y\":0,\"width\":0.5,\"height\":0.5}]}]}";
        var result = _validator.ValidateCanonicalMetadata(_file, json);
        Assert.NotNull(result);
        Assert.Single(Assert.Single(result).Panels);
    }

    [Fact]
    public void ValidateCanonicalMetadata_YPlusHeightExactlyOne_Succeeds()
    {
        var json = "{\"version\":1,\"pages\":[{\"pageIndex\":0,\"panels\":[{\"x\":0,\"y\":0.5,\"width\":0.5,\"height\":0.5}]}]}";
        var result = _validator.ValidateCanonicalMetadata(_file, json);
        Assert.NotNull(result);
        Assert.Single(Assert.Single(result).Panels);
    }

    [Fact]
    public void ValidateCanonicalMetadata_XPlusWidthGreaterThanOne_Fails()
    {
        var json = "{\"version\":1,\"pages\":[{\"pageIndex\":0,\"panels\":[{\"x\":0.6,\"y\":0,\"width\":0.5,\"height\":0.5}]}]}";
        var result = _validator.ValidateCanonicalMetadata(_file, json);
        Assert.Null(result);
    }

    [Fact]
    public void ValidateCanonicalMetadata_YPlusHeightGreaterThanOne_Fails()
    {
        var json = "{\"version\":1,\"pages\":[{\"pageIndex\":0,\"panels\":[{\"x\":0,\"y\":0.6,\"width\":0.5,\"height\":0.5}]}]}";
        var result = _validator.ValidateCanonicalMetadata(_file, json);
        Assert.Null(result);
    }

    [Fact]
    public void ValidateCanonicalMetadata_DuplicatePageIndices_ReturnedInSourceOrder()
    {
        var json = "{\"version\":1,\"pages\":[{\"pageIndex\":0,\"panels\":[{\"x\":0,\"y\":0,\"width\":0.5,\"height\":0.5}]},{\"pageIndex\":0,\"panels\":[{\"x\":0.1,\"y\":0.1,\"width\":0.5,\"height\":0.5}]}]}";
        var result = _validator.ValidateCanonicalMetadata(_file, json);
        Assert.NotNull(result);
        Assert.Equal(2, result.Count);
        Assert.Equal(0, result[0].Panels[0].X);
        Assert.Equal(0.1, result[1].Panels[0].X);
    }
}
