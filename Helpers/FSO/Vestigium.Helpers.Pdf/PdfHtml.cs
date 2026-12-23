using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;

namespace Vestigium.Helpers.Pdf;

/// <summary>
/// HTML to blocks. Knows the ReportGenerator summary page and the plain HTML that turns up inside Markdown.
/// It is not a browser: style sheets and scripts are ignored.
/// </summary>
internal static partial class PdfHtml
{
    private const string Green = "#0AAD0A";
    private const string Red = "#C10909";
    private const string Gray = "#DCDCDC";
    private const string LightRed = "#F7DEDE";
    private const string LightGreen = "#DCF4DC";

    public static IReadOnlyList<PdfBlock> ReadSummary(string html)
    {
        var page = new HtmlParser().ParseDocument(html);
        var root = page.QuerySelector(".containerleft") ?? page.QuerySelector(".container");
        if (root?.QuerySelector(".card-group") is null)
            throw new ArgumentException("This is not a ReportGenerator summary page.", nameof(html));
        return Blocks(root);
    }

    public static IReadOnlyList<PdfBlock> ReadFragment(string html)
        => Blocks(new HtmlParser().ParseDocument(html).Body!);

    private static List<PdfBlock> Blocks(INode parent)
    {
        var found = new List<PdfBlock>();
        var runs = new List<PdfRun>();
        Walk(parent, new PdfRun(""), found, runs);
        Flush(found, runs);
        return found;
    }

    private static void Flush(List<PdfBlock> found, List<PdfRun> runs)
    {
        var tidy = Tidy(runs);
        if (tidy.Count > 0)
            found.Add(new PdfParagraphBlock(tidy));
        runs.Clear();
    }

    private static void Walk(INode parent, PdfRun style, List<PdfBlock> found, List<PdfRun> runs)
    {
        foreach (var node in parent.ChildNodes)
        {
            if (node is IText text)
            {
                runs.Add(style with { Text = Spaces().Replace(text.Data, " ") });
                continue;
            }
            if (node is not IElement element)
                continue;

            var name = element.LocalName;
            if (Inline(element, style) is { } inner)
            {
                Walk(element, inner, found, runs);
                continue;
            }
            if (name == "br")
            {
                runs.Add(style with { Text = "\n" });
                continue;
            }
            if (Skipped(element))
                continue;

            Flush(found, runs);
            switch (name)
            {
                case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                    found.Add(new PdfHeadingBlock(name[1] - '0', Runs(element)));
                    break;
                case "summary":
                    found.Add(new PdfDetailsBlock(Runs(element)));
                    break;
                case "hr":
                    found.Add(new PdfRuleBlock());
                    break;
                case "pre":
                    found.Add(new PdfCodeBlock(element.TextContent.Trim('\r', '\n')));
                    break;
                case "blockquote":
                    found.Add(new PdfQuoteBlock(Blocks(element)));
                    break;
                case "ul" or "ol":
                    var number = 1;
                    found.Add(new PdfListBlock(element.Children.Where(item => item.LocalName == "li")
                        .Select(item => new PdfListItem(name == "ol" ? number++ + "." : "\u2022", Blocks(item))).ToArray()));
                    break;
                case "table":
                    found.Add(Grid((IHtmlTableElement)element));
                    break;
                case var _ when element.ClassList.Contains("card-group"):
                    found.Add(new PdfCardsBlock(element.QuerySelectorAll(".card").Select(Card).ToArray()));
                    break;
                case var _ when element.ClassList.Contains("historychart") || element.ClassList.Contains("historydiffchart"):
                    if (element.QuerySelector("svg") is { } svg && Chart(svg) is { } chart)
                        found.Add(chart);
                    break;
                case var _ when element.ClassList.Contains("footer"):
                    found.Add(new PdfParagraphBlock(Runs(element), Muted: true));
                    break;
                default:
                    Walk(element, style, found, runs);
                    Flush(found, runs);
                    break;
            }
        }
    }

    private static PdfRun? Inline(IElement element, PdfRun style) => element.LocalName switch
    {
        "a" when Skipped(element) => null,
        "a" => style with { Url = element.GetAttribute("href") },
        "b" or "strong" => style with { Bold = true },
        "i" or "em" => style with { Italic = true },
        "code" or "kbd" => style with { Code = true },
        "s" or "del" => style with { Strike = true },
        "span" or "small" or "sub" or "sup" or "u" or "label" or "font" => style,
        _ => null,
    };

    /// <summary>Scripts, and the Star, Sponsor and Upgrade buttons, which mean nothing on paper.</summary>
    private static bool Skipped(IElement element)
        => element.LocalName is "script" or "style" or "svg" or "head" or "title" or "template"
           || element.ClassList.Contains("button")
           || element.ClassList.Contains("pro-button");

    private static List<PdfRun> Runs(IElement element)
    {
        var found = new List<PdfBlock>();
        var runs = new List<PdfRun>();
        Walk(element, new PdfRun(""), found, runs);
        if (found.Count == 0)
            return Tidy(runs);
        return [new PdfRun(Spaces().Replace(element.TextContent, " ").Trim())];
    }

    /// <summary>Collapse white space across runs the way a page does, and drop it at the ends and around breaks.</summary>
    private static List<PdfRun> Tidy(List<PdfRun> runs)
    {
        var tidy = new List<PdfRun>();
        var space = true;
        foreach (var run in runs)
        {
            var text = run.Text;
            if (text == "\n")
            {
                if (tidy.Count == 0)
                    continue;
                tidy[^1] = tidy[^1] with { Text = tidy[^1].Text.TrimEnd(' ') };
                tidy.Add(run);
                space = true;
                continue;
            }
            if (space)
                text = text.TrimStart(' ');
            if (text.Length == 0)
                continue;
            space = text[^1] == ' ';
            tidy.Add(run with { Text = text });
        }
        while (tidy.Count > 0 && string.IsNullOrWhiteSpace(tidy[^1].Text))
            tidy.RemoveAt(tidy.Count - 1);
        if (tidy.Count > 0)
            tidy[^1] = tidy[^1] with { Text = tidy[^1].Text.TrimEnd(' ') };
        return tidy;
    }

    private static PdfCard Card(IElement card)
    {
        var large = card.QuerySelector(".large");
        int? uncovered = null;
        if (large is not null)
            foreach (var name in large.ClassList)
                if (Tail(name, "cardpercentagebar") is { } percent)
                    uncovered = percent;
        var fields = card.QuerySelectorAll("tr")
            .Where(row => row.Children.Length >= 2)
            .Select(row => new PdfField { Name = Plain(row.Children[0]), Value = Plain(row.Children[1]) })
            .ToArray();
        return new PdfCard(
            Plain(card.QuerySelector(".card-header")),
            large is null ? null : Plain(large),
            uncovered,
            fields,
            card.QuerySelector(".card-body p") is { } note ? Plain(note) : null);
    }

    private static PdfGridBlock Grid(IHtmlTableElement table)
    {
        var header = (table.Head?.Rows ?? Enumerable.Empty<IHtmlTableRowElement>()).ToList();
        var body = table.Rows.Except(header).ToList();
        if (header.Count == 0 && body.Count > 1 && body[0].Cells.All(cell => cell.LocalName == "th"))
        {
            header.Add(body[0]);
            body.RemoveAt(0);
        }
        return new PdfGridBlock(
            header.Select(row => new PdfGridRow(row.Cells.Select(Cell).ToArray())).ToArray(),
            body.Select(row => new PdfGridRow(row.Cells.Select(Cell).ToArray(),
                row.Cells.Length > 1 && row.Cells.All(cell => cell.LocalName == "th"))).ToArray(),
            Dense: table.ClassList.Contains("overview"));
    }

    private static PdfGridCell Cell(IHtmlTableCellElement cell)
    {
        var bar = cell.QuerySelector("table.coverage");
        return new PdfGridCell(bar is null ? Runs(cell) : [])
        {
            Span = Math.Clamp(cell.ColumnSpan, 1, 100),
            Align = cell.ClassList.Contains("right") || cell.GetAttribute("align") == "right" ? PdfAlign.Right
                : cell.ClassList.Contains("center") || cell.GetAttribute("align") == "center" ? PdfAlign.Center
                : PdfAlign.Left,
            Background = cell.ClassList.Contains("lightred") ? LightRed
                : cell.ClassList.Contains("lightgreen") ? LightGreen
                : null,
            Bar = bar?.QuerySelectorAll("td").Select(Part).Where(part => part.Percent > 0).ToArray()
        };
    }

    private static PdfBarPart Part(IElement cell)
    {
        var percent = 0;
        foreach (var name in cell.ClassList)
            percent = Tail(name, "covered") ?? percent;
        var color = cell.ClassList.Contains("green") ? Green : cell.ClassList.Contains("red") ? Red : Gray;
        return new PdfBarPart(color, percent);
    }

    private static int? Tail(string name, string prefix)
        => name.StartsWith(prefix, StringComparison.Ordinal)
           && int.TryParse(name.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    private static string Plain(IElement? element)
        => element is null ? "" : Spaces().Replace(element.TextContent, " ").Trim();

    /// <summary>A history chart, redrawn with plain attributes because its own colours live in a style sheet.</summary>
    private static PdfSvgBlock? Chart(IElement svg)
    {
        var box = (svg.GetAttribute("viewBox") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (box.Length != 4
            || !float.TryParse(box[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var width)
            || !float.TryParse(box[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var height)
            || width <= 0 || height <= 0)
            return null;

        var drawn = new StringBuilder("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"" + string.Join(' ', box.Select(WebUtility.HtmlEncode)) + "\">");
        foreach (var shape in svg.QuerySelectorAll("line, path, text"))
        {
            var style = shape.ClassList.Contains("ct-grid") ? "stroke=\"#CCCCCC\" stroke-width=\"1\""
                : shape.ClassList.Contains("ct-line") ? "fill=\"none\" stroke-width=\"2\" stroke=\"" + Series(shape) + "\""
                : shape.ClassList.Contains("ct-bar") ? "stroke-width=\"10\" stroke=\"" + Series(shape) + "\""
                : shape.ClassList.Contains("ct-point") ? "stroke-width=\"6\" stroke-linecap=\"round\" stroke=\"" + Series(shape) + "\""
                : "fill=\"#808080\" font-size=\"12\" text-anchor=\"end\"";
            drawn.Append('<').Append(shape.LocalName);
            foreach (var name in new[] { "x", "y", "x1", "x2", "y1", "y2", "d" })
                if (shape.GetAttribute(name) is { } value)
                    drawn.Append(' ').Append(name).Append("=\"").Append(WebUtility.HtmlEncode(value)).Append('"');
            drawn.Append(' ').Append(style).Append('>');
            if (shape.LocalName == "text")
                drawn.Append(WebUtility.HtmlEncode(shape.TextContent));
            drawn.Append("</").Append(shape.LocalName).Append('>');
        }
        return new PdfSvgBlock(drawn.Append("</svg>").ToString(), width / height);
    }

    private static string Series(IElement shape)
    {
        var series = shape.Closest(".ct-series");
        return series is null ? "#808080"
            : series.ClassList.Contains("ct-series-a") ? "#CC0000"
            : series.ClassList.Contains("ct-series-b") ? "#1C2298"
            : series.ClassList.Contains("ct-series-c") ? "#0AAD0A"
            : "#FF6A00";
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
