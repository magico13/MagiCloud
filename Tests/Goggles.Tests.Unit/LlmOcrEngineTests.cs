using Goggles.OCR;

namespace Goggles.Tests.Unit;

public class LlmOcrEngineTests
{
    [Fact]
    public void SplitResult_SplitsOnSeparator()
    {
        var (text, description) = LlmOcrEngine.SplitResult("HELLO\nWORLD\n---DESCRIPTION---\nA red sign with white text.");
        text.Should().Be("HELLO\nWORLD");
        description.Should().Be("A red sign with white text.");
    }

    [Fact]
    public void SplitResult_NoSeparator_ReturnsAllAsText()
    {
        var (text, description) = LlmOcrEngine.SplitResult("Just some text");
        text.Should().Be("Just some text");
        description.Should().BeNull();
    }

    [Fact]
    public void SplitResult_EmptyTextPart_ReturnsNullText()
    {
        var (text, description) = LlmOcrEngine.SplitResult("---DESCRIPTION---\nA blank blue rectangle.");
        text.Should().BeNull();
        description.Should().Be("A blank blue rectangle.");
    }

    [Fact]
    public void SplitResult_TrimsWhitespace()
    {
        var (text, description) = LlmOcrEngine.SplitResult("\n  Text  \n---DESCRIPTION---\n  Desc  \n");
        text.Should().Be("Text");
        description.Should().Be("Desc");
    }
}
