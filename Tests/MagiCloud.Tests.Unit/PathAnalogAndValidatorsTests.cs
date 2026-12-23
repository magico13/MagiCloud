using FluentAssertions;
using MagiCommon;
using MagiCommon.Comparers.ElasticFileInfoComparers;
using MagiCommon.Models;

namespace MagiCloud.Tests.Unit;

public class PathAnalogAndValidatorsTests
{
    [Theory]
    [InlineData("photo.jpg", "jpg")]
    [InlineData("archive.tar.gz", "gz")]
    [InlineData("noextension", "")]
    [InlineData(".gitignore", "")]
    [InlineData("trailingdot.", "")]
    [InlineData("", "")]
    public void GetExtension_HandlesMissingAndEdgeCases(string path, string expected)
    {
        PathAnalog.GetExtension(path).Should().Be(expected);
    }

    [Fact]
    public void IsValidFilePath_AllowsForwardSlashes()
    {
        // Regression: Remove('/') only removed one occurrence from the
        // invalid-char list, so every path containing '/' was rejected.
        Validators.IsValidFilePath("folder/subfolder/file.txt").Should().BeTrue();
        Validators.IsValidFilePath("bad|name/file.txt").Should().BeFalse();
    }

    [Fact]
    public void SizeComparer_NullSortsBeforeNonNull()
    {
        var comparer = new SizeComparer();
        comparer.Compare(null, new ElasticFileInfo()).Should().BeLessThan(0);
        comparer.Compare(new ElasticFileInfo(), null).Should().BeGreaterThan(0);
        comparer.Compare(null, null).Should().Be(0);
    }
}