namespace Vestigium.Helpers.Pdf;

/// <summary>What the Markdown, text and HTML readers produce, and what PdfBlockPages draws.</summary>
internal abstract record PdfBlock;

internal sealed record PdfRun(string Text)
{
    public bool Bold { get; init; }

    public bool Italic { get; init; }

    public bool Code { get; init; }

    public bool Strike { get; init; }

    public string? Url { get; init; }

    /// <summary>True on the run that stands for an image.</summary>
    public bool IsImage { get; init; }

    /// <summary>The image bytes when an image could be loaded. Null means the alt text prints.</summary>
    public PdfImage? Image { get; init; }
}

internal sealed record PdfImage(byte[] Data);

/// <summary>A Markdown image on its own line. Image null means it could not be loaded, so the alt text prints.</summary>
internal sealed record PdfImageBlock(PdfImage? Image, string Alt) : PdfBlock;

internal sealed record PdfHeadingBlock(int Level, IReadOnlyList<PdfRun> Runs) : PdfBlock;

internal sealed record PdfParagraphBlock(IReadOnlyList<PdfRun> Runs, bool Muted = false) : PdfBlock;

/// <summary>The summary line of a details section. The content follows as ordinary blocks, always expanded.</summary>
internal sealed record PdfDetailsBlock(IReadOnlyList<PdfRun> Runs) : PdfBlock;

internal sealed record PdfCodeBlock(string Text) : PdfBlock;

internal sealed record PdfPlainTextBlock(IReadOnlyList<string> Lines) : PdfBlock;

internal sealed record PdfQuoteBlock(IReadOnlyList<PdfBlock> Blocks) : PdfBlock;

internal sealed record PdfListBlock(IReadOnlyList<PdfListItem> Items) : PdfBlock;

internal sealed record PdfListItem(string Marker, IReadOnlyList<PdfBlock> Blocks);

internal sealed record PdfRuleBlock : PdfBlock;

internal sealed record PdfSvgBlock(string Svg, float Ratio) : PdfBlock;

internal sealed record PdfCardsBlock(IReadOnlyList<PdfCard> Cards) : PdfBlock;

internal sealed record PdfCard(string Title, string? Headline, int? UncoveredPercent, IReadOnlyList<PdfField> Fields, string? Note);

internal sealed record PdfGridBlock(IReadOnlyList<PdfGridRow> Header, IReadOnlyList<PdfGridRow> Rows, bool Dense = false) : PdfBlock;

internal sealed record PdfGridRow(IReadOnlyList<PdfGridCell> Cells, bool Strong = false);

internal enum PdfAlign
{
    Left,
    Center,
    Right,
}

internal sealed record PdfGridCell(IReadOnlyList<PdfRun> Runs)
{
    public PdfAlign Align { get; init; }

    public int Span { get; init; } = 1;

    public string? Background { get; init; }

    /// <summary>Coverage bar segments, left to right. Null for a text cell.</summary>
    public IReadOnlyList<PdfBarPart>? Bar { get; init; }
}

internal sealed record PdfBarPart(string Color, float Percent);
