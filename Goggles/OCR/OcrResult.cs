namespace Goggles.OCR;

public record OcrResult(string? Text, string? Description, bool IsMarkdown = false);