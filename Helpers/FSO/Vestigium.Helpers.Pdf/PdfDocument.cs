namespace Vestigium.Helpers.Pdf;

/// <summary>A document the caller builds. Sections render in order. The trailer is opt-in.</summary>
public sealed class PdfDocument
{
    public string Title { get; init; } = "Vestigium";

    public string Subtitle { get; init; } = "";

    public string Banner { get; init; } = "#1B3A4B";

    public string BannerText { get; init; } = "#FFFFFF";

    public List<PdfSection> Sections { get; } = new();

    public bool Seal { get; init; }

    /// <summary>Page orientation. Null picks landscape when the document holds an HTML summary or a Markdown table of 8 or more columns, portrait otherwise.</summary>
    public PdfOrientation? Orientation { get; init; }

    public string FooterText { get; init; } = "Vestigium evidence";

    public PdfIdentity Identity { get; init; } = PdfIdentity.Capture();

    public PdfDocument AddFields(string heading, params PdfField[] fields)
    {
        Sections.Add(new PdfSection { Heading = heading, Fields = fields });
        return this;
    }

    public PdfDocument AddTable(string heading, string[] columns, IEnumerable<string[]> rows)
    {
        Sections.Add(new PdfSection { Heading = heading, Table = new PdfTable { Columns = columns, Rows = rows.ToArray() } });
        return this;
    }

    /// <summary>
    /// Headings, paragraphs, emphasis, links, lists, code, quotes, tables and details sections, which come out expanded.
    /// An image is drawn when it is a data: URI or an absolute file path. Otherwise it shows its alt text.
    /// </summary>
    public PdfDocument AddMarkdown(string markdown) => AddMarkdown(markdown, null);

    /// <summary>
    /// As <see cref="AddMarkdown(string)"/>. Relative image paths are resolved against <paramref name="baseDirectory"/>,
    /// typically the folder of the Markdown file. Remote http and https images are not fetched.
    /// </summary>
    public PdfDocument AddMarkdown(string markdown, string? baseDirectory)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        var blocks = PdfMarkdown.Read(markdown, baseDirectory);
        Sections.Add(new PdfSection { Blocks = blocks, Wide = PdfMarkdown.HasWideTable(blocks) });
        return this;
    }

    /// <summary>Text in a monospace font. Line breaks and indentation are kept, and the type shrinks to fit the longest line.</summary>
    public PdfDocument AddText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Sections.Add(new PdfSection { Blocks = [new PdfPlainTextBlock(PdfBlockPages.Split(text))] });
        return this;
    }

    /// <summary>The ReportGenerator HtmlSummary page: overview cards, history chart, risk hotspots and the coverage table.</summary>
    /// <exception cref="ArgumentException">The HTML is not a ReportGenerator summary.</exception>
    public PdfDocument AddHtmlSummary(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        Sections.Add(new PdfSection { Blocks = PdfHtml.ReadSummary(html), Wide = true });
        return this;
    }

    internal bool IsLandscape
        => (Orientation ?? (Sections.Any(section => section.Wide) ? PdfOrientation.Landscape : PdfOrientation.Portrait)) == PdfOrientation.Landscape;
}

public sealed class PdfSection
{
    public string Heading { get; init; } = "";

    public IReadOnlyList<PdfField>? Fields { get; init; }

    public PdfTable? Table { get; init; }

    internal IReadOnlyList<PdfBlock>? Blocks { get; init; }

    internal bool Wide { get; init; }
}

public sealed class PdfField
{
    public string Name { get; init; } = "";

    public string Value { get; init; } = "";
}

public sealed class PdfTable
{
    public IReadOnlyList<string> Columns { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string[]> Rows { get; init; } = Array.Empty<string[]>();
}
