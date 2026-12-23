using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Vestigium.Helpers.Pdf;

/// <summary>Markdown to blocks. Embedded HTML goes through PdfHtml, so details sections come out expanded.</summary>
internal static class PdfMarkdown
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseGridTables()
        .UseEmphasisExtras()
        .UseTaskLists()
        .UseAutoLinks()
        .Build();

    public static IReadOnlyList<PdfBlock> Read(string markdown)
        => Blocks(Markdown.Parse(markdown, Pipeline));

    private static List<PdfBlock> Blocks(ContainerBlock container)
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
                    var runs = Runs(paragraph.Inline);
                    if (runs.Count > 0)
                        found.Add(new PdfParagraphBlock(runs));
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

    private static PdfListBlock List(ListBlock list)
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

    private static PdfGridBlock Grid(Table table)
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

    private static List<PdfRun> CellRuns(TableCell cell)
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

    private static List<PdfRun> Runs(ContainerInline? inline)
    {
        var runs = new List<PdfRun>();
        if (inline is not null)
            Collect(inline, new PdfRun(""), runs);
        return runs;
    }

    private static void Collect(ContainerInline container, PdfRun style, List<PdfRun> runs)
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
                case LinkInline link:
                    Collect(link, link.IsImage ? style with { Italic = true } : style with { Url = link.Url }, runs);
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
}
