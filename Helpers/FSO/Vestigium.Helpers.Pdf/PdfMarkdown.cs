using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Vestigium.Helpers.Pdf;

/// <summary>Markdown to blocks. Embedded HTML goes through PdfHtml, so details sections come out expanded.</summary>
internal sealed class PdfMarkdown
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseGridTables()
        .UseEmphasisExtras()
        .UseTaskLists()
        .UseAutoLinks()
        .Build();

    /// <summary>A Markdown table with this many columns or more makes the document landscape unless an orientation is set.</summary>
    public const int WideColumns = 8;

    private const int MaxImageBytes = 25 * 1024 * 1024;

    private readonly string? _baseDirectory;

    private PdfMarkdown(string? baseDirectory) => _baseDirectory = baseDirectory;

    public static IReadOnlyList<PdfBlock> Read(string markdown, string? baseDirectory = null)
        => new PdfMarkdown(baseDirectory).Blocks(Markdown.Parse(markdown, Pipeline));

    /// <summary>True when any table, including one inside a list, quote or details section, has <see cref="WideColumns"/> or more columns.</summary>
    public static bool HasWideTable(IReadOnlyList<PdfBlock> blocks)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case PdfGridBlock grid when grid.Header.Concat(grid.Rows).Any(row => row.Cells.Sum(cell => cell.Span) >= WideColumns):
                    return true;
                case PdfQuoteBlock quote when HasWideTable(quote.Blocks):
                    return true;
                case PdfListBlock list when list.Items.Any(item => HasWideTable(item.Blocks)):
                    return true;
            }
        }
        return false;
    }

    private List<PdfBlock> Blocks(ContainerBlock container)
    {
        var found = new List<PdfBlock>();
        foreach (var block in container)
        {
            switch (block)
            {
                case HeadingBlock heading:
                    found.Add(new PdfHeadingBlock(heading.Level, Runs(heading.Inline)));
                    break;
                case ParagraphBlock paragraph:
                    Paragraph(Runs(paragraph.Inline), found);
                    break;
                case ThematicBreakBlock:
                    found.Add(new PdfRuleBlock());
                    break;
                case Table table:
                    found.Add(Grid(table));
                    break;
                case HtmlBlock html:
                    found.AddRange(PdfHtml.ReadFragment(html.Lines.ToString()));
                    break;
                case LinkReferenceDefinitionGroup:
                    break;
                case CodeBlock code:
                    found.Add(new PdfCodeBlock(code.Lines.ToString()));
                    break;
                case QuoteBlock quote:
                    found.Add(new PdfQuoteBlock(Blocks(quote)));
                    break;
                case ListBlock list:
                    found.Add(List(list));
                    break;
                case ContainerBlock nested:
                    found.AddRange(Blocks(nested));
                    break;
            }
        }
        return found;
    }

    /// <summary>
    /// A paragraph without images stays one paragraph. With images, each picture that loaded becomes an image block of
    /// its own, and the text before and after it stays a paragraph. A picture that could not be loaded stays in the text
    /// as its alt text.
    /// </summary>
    private static void Paragraph(List<PdfRun> runs, List<PdfBlock> found)
    {
        var content = runs.Where(run => run.Text != "\n" || run.IsImage).ToList();
        if (content.Count == 1 && content[0].IsImage)
        {
            found.Add(new PdfImageBlock(content[0].Image, content[0].Text.Trim()));
            return;
        }
        if (!runs.Any(run => run.Image is not null))
        {
            if (runs.Count > 0)
                found.Add(new PdfParagraphBlock(runs));
            return;
        }
        var text = new List<PdfRun>();
        void Flush()
        {
            if (text.Any(run => !string.IsNullOrWhiteSpace(run.Text) || run.IsImage))
                found.Add(new PdfParagraphBlock(text.ToList()));
            text.Clear();
        }
        foreach (var run in runs)
        {
            if (run.Image is null)
            {
                text.Add(run);
                continue;
            }
            Flush();
            found.Add(new PdfImageBlock(run.Image, run.Text.Trim()));
        }
        Flush();
    }

    private PdfListBlock List(ListBlock list)
    {
        var number = int.TryParse(list.OrderedStart, out var start) ? start : 1;
        var items = new List<PdfListItem>();
        foreach (var item in list.OfType<ListItemBlock>())
        {
            var marker = list.IsOrdered ? number++ + "." : "\u2022";
            var task = (item.FirstOrDefault() as ParagraphBlock)?.Inline?.FirstChild as TaskList;
            if (task is not null)
                marker = task.Checked ? "[x]" : "[ ]";
            items.Add(new PdfListItem(marker, Blocks(item)));
        }
        return new PdfListBlock(items);
    }

    private PdfGridBlock Grid(Table table)
    {
        var header = new List<PdfGridRow>();
        var rows = new List<PdfGridRow>();
        foreach (var row in table.OfType<TableRow>())
        {
            var cells = new List<PdfGridCell>();
            foreach (var cell in row.OfType<TableCell>())
            {
                var at = cells.Sum(done => done.Span);
                var align = at < table.ColumnDefinitions.Count ? table.ColumnDefinitions[at].Alignment : null;
                cells.Add(new PdfGridCell(CellRuns(cell))
                {
                    Span = Math.Max(1, cell.ColumnSpan),
                    Align = align switch
                    {
                        TableColumnAlign.Right => PdfAlign.Right,
                        TableColumnAlign.Center => PdfAlign.Center,
                        _ => PdfAlign.Left,
                    }
                });
            }
            (row.IsHeader ? header : rows).Add(new PdfGridRow(cells));
        }

        // ReportGenerator writes its field tables with an empty header row.
        header.RemoveAll(row => row.Cells.All(cell => cell.Runs.All(run => string.IsNullOrWhiteSpace(run.Text))));
        return new PdfGridBlock(header, rows);
    }

    private List<PdfRun> CellRuns(TableCell cell)
    {
        var runs = new List<PdfRun>();
        foreach (var leaf in cell.Descendants<LeafBlock>())
        {
            if (runs.Count > 0)
                runs.Add(new PdfRun("\n"));
            if (leaf is CodeBlock)
                runs.Add(new PdfRun(leaf.Lines.ToString()) { Code = true });
            else
                runs.AddRange(Runs(leaf.Inline));
        }
        // GitHub drops the backslash from an escaped pipe inside code in a table cell.
        for (var i = 0; i < runs.Count; i++)
            if (runs[i].Code)
                runs[i] = runs[i] with { Text = runs[i].Text.Replace("\\|", "|") };
        return runs;
    }

    private List<PdfRun> Runs(ContainerInline? inline)
    {
        var runs = new List<PdfRun>();
        if (inline is not null)
            Collect(inline, new PdfRun(""), runs);
        return runs;
    }

    private void Collect(ContainerInline container, PdfRun style, List<PdfRun> runs)
    {
        foreach (var inline in container)
        {
            switch (inline)
            {
                case LiteralInline literal:
                    runs.Add(style with { Text = literal.Content.ToString() });
                    break;
                case CodeInline code:
                    runs.Add(style with { Text = code.Content, Code = true });
                    break;
                case LineBreakInline line:
                    runs.Add(style with { Text = line.IsHard ? "\n" : " " });
                    break;
                case HtmlEntityInline entity:
                    runs.Add(style with { Text = entity.Transcoded.ToString() });
                    break;
                case AutolinkInline auto:
                    runs.Add(style with { Text = auto.Url, Url = auto.IsEmail ? "mailto:" + auto.Url : auto.Url });
                    break;
                case HtmlInline html:
                    style = Styled(style, html.Tag, runs);
                    break;
                case EmphasisInline emphasis:
                    Collect(emphasis, Emphasised(style, emphasis), runs);
                    break;
                case LinkInline { IsImage: true } picture:
                    runs.Add(style with { Text = Alt(picture), Italic = true, IsImage = true, Image = Load(picture.Url) });
                    break;
                case LinkInline link:
                    Collect(link, style with { Url = link.Url }, runs);
                    break;
                case ContainerInline nested:
                    Collect(nested, style, runs);
                    break;
            }
        }
    }

    private static PdfRun Emphasised(PdfRun style, EmphasisInline emphasis) => emphasis.DelimiterChar switch
    {
        '*' or '_' when emphasis.DelimiterCount >= 2 => style with { Bold = true },
        '*' or '_' => style with { Italic = true },
        '~' when emphasis.DelimiterCount >= 2 => style with { Strike = true },
        _ => style,
    };

    private static PdfRun Styled(PdfRun style, string tag, List<PdfRun> runs)
    {
        var open = !tag.StartsWith("</", StringComparison.Ordinal);
        var name = new string(tag.TrimStart('<', '/').TakeWhile(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        switch (name)
        {
            case "br":
                runs.Add(style with { Text = "\n" });
                return style;
            case "b" or "strong":
                return style with { Bold = open };
            case "i" or "em":
                return style with { Italic = open };
            case "code" or "kbd":
                return style with { Code = open };
            case "s" or "del":
                return style with { Strike = open };
            default:
                return style;
        }
    }

    private static string Alt(ContainerInline picture)
    {
        var alt = new System.Text.StringBuilder();
        foreach (var inline in picture.Descendants())
        {
            if (inline is LiteralInline literal)
                alt.Append(literal.Content.ToString());
            else if (inline is CodeInline code)
                alt.Append(code.Content);
        }
        return alt.ToString();
    }

    /// <summary>
    /// Image bytes from a base64 data: URI, or from a local file: an absolute path, a file: URI, or a path relative to
    /// the base directory. Remote addresses are never fetched. Null when the image cannot be loaded or is not PNG, JPEG or WEBP.
    /// </summary>
    private PdfImage? Load(string? url)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(url))
                return null;
            url = url.Trim();
            byte[]? data = null;
            if (url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                var comma = url.IndexOf(',');
                if (comma < 0 || !url[..comma].Contains(";base64", StringComparison.OrdinalIgnoreCase))
                    return null;
                data = Convert.FromBase64String(Uri.UnescapeDataString(url[(comma + 1)..]));
            }
            else
            {
                var path = LocalPath(url);
                if (path is null || !File.Exists(path) || new FileInfo(path).Length > MaxImageBytes)
                    return null;
                data = File.ReadAllBytes(path);
            }
            return data.Length <= MaxImageBytes && Supported(data) ? new PdfImage(data) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return null;
        }
    }

    private string? LocalPath(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && !IsDrivePath(url))
        {
            if (uri.IsFile)
                return uri.LocalPath;
            // A relative path such as "images/a.png" is not absolute; anything with another scheme (http, https) is remote.
            if (url.Contains(':') && !url.StartsWith("./", StringComparison.Ordinal) && !url.StartsWith("../", StringComparison.Ordinal))
                return null;
        }
        var relative = Uri.UnescapeDataString(url.Split('#')[0]);
        if (Path.IsPathRooted(relative))
            return relative;
        return _baseDirectory is null ? null : Path.Combine(_baseDirectory, relative);
    }

    private static bool IsDrivePath(string url) => url.Length > 2 && char.IsLetter(url[0]) && url[1] == ':' && (url[2] == '\\' || url[2] == '/');

    private static bool Supported(byte[] d)
        => (d.Length > 8 && d[0] == 0x89 && d[1] == 0x50 && d[2] == 0x4E && d[3] == 0x47)
           || (d.Length > 3 && d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF)
           || (d.Length > 12 && d[0] == 'R' && d[1] == 'I' && d[2] == 'F' && d[3] == 'F' && d[8] == 'W' && d[9] == 'E' && d[10] == 'B' && d[11] == 'P');
}
