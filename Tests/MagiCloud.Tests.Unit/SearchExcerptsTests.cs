using FluentAssertions;
using MagiCloud.Services.ChatServices;

namespace MagiCloud.Tests.Unit;

public class SearchExcerptsTests
{
    private const string Text =
        "The Falcon project ships in March 2027. " +
        "Revenue reached 482000 dollars. " +
        "The falcon team celebrated. " +
        "Q3 revenue grew 12 percent year over year.";

    [Fact]
    public void Find_ReturnsExcerptsAroundCaseInsensitiveMatches()
    {
        var excerpts = SearchExcerpts.Find(Text, ["falcon"], maxResults: 5, contextChars: 20, segmentLength: 100_000);

        excerpts.Should().HaveCount(2);
        excerpts[0].Text.Should().Contain("Falcon");
        excerpts[1].Text.Should().Contain("falcon");
        excerpts[0].Start.Should().BeLessThan(excerpts[1].Start);
    }

    [Fact]
    public void Find_SkipsOverlappingExcerpts()
    {
        var excerpts = SearchExcerpts.Find("cat cat cat", ["cat"], maxResults: 5, contextChars: 10, segmentLength: 100_000);

        excerpts.Should().ContainSingle();
    }

    [Fact]
    public void Find_ReportsSegmentForExcerptStart()
    {
        var text = new string('x', 250) + " needle " + new string('y', 100);
        var excerpts = SearchExcerpts.Find(text, ["needle"], maxResults: 5, contextChars: 10, segmentLength: 100);

        excerpts.Should().ContainSingle();
        excerpts[0].Segment.Should().Be(2); // start = 250 - 10 = 240 -> segment 2
    }

    [Fact]
    public void Find_RespectsMaxResults()
    {
        var text = string.Join(" ", Enumerable.Repeat("hit", 10));
        var excerpts = SearchExcerpts.Find(text, ["hit"], maxResults: 3, contextChars: 2, segmentLength: 100_000);

        excerpts.Should().HaveCount(3);
    }

    [Fact]
    public void Find_ReturnsEmptyWhenNoMatchOrNoText()
    {
        SearchExcerpts.Find(Text, ["xylophone"]).Should().BeEmpty();
        SearchExcerpts.Find(null, ["falcon"]).Should().BeEmpty();
        SearchExcerpts.Find(Text, []).Should().BeEmpty();
    }
}
