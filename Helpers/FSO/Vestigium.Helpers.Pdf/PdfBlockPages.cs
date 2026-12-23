using QuestPDF.Drawing;
using QuestPDF.Elements.Table;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace Vestigium.Helpers.Pdf;

/// <summary>Draws the blocks that came from Markdown, text or HTML.</summary>
internal static class PdfBlockPages
{
    private const string Ink = "#1B3A4B";
    private const string Rule = "#D5DEE3";
    private const string Paper = "#F4F7F8";
    private const string Band = "#E3EAEE";
    private const string Link = "#1F6FB2";
    private const string Muted = "#6B7C86";
    private const string Green = "#0AAD0A";
    private const string Red = "#C10909";
    private const float BarWidth = 36;

    /// <summary>Embedded in this assembly, because QuestPDF does not use installed fonts by default.</summary>
    private const string Mono = "DejaVu Sans Mono";

    private static readonly Lock Gate = new();
    private static bool _registered;

    /// <summary>
    /// Report text can hold any character. For the length of this call a glyph the bundled fonts lack prints as a
    /// placeholder, where QuestPDF would otherwise refuse the whole document. The setting is process wide, so it is
    /// put back and calls take turns.
    /// </summary>
    public static byte[] Generate(Func<byte[]> render)
    {
        lock (Gate)
        {
            var strict = QuestPDF.Settings.ThrowOnMissingTextGlyphs;
            try
            {
                QuestPDF.Settings.ThrowOnMissingTextGlyphs = false;
                if (!_registered)
                {
                    FontManager.RegisterFontFromEmbeddedResource(typeof(PdfBlockPages).Assembly, "Vestigium.Helpers.Pdf.DejaVuSansMono.ttf");
                    _registered = true;
                }
                return render();
            }
            finally
            {
                QuestPDF.Settings.ThrowOnMissingTextGlyphs = strict;
            }
        }
    }

    public static void Draw(ColumnDescriptor col, IReadOnlyList<PdfBlock> blocks, float width)
    {
        for (var i = 0; i < blocks.Count; i++)
        {
            if (!Leads(blocks[i]))
            {
                One(col, blocks[i], width);
                continue;
            }

            // A heading stays with what follows it.
            var group = new List<PdfBlock>();
            while (i < blocks.Count && Leads(blocks[i]))
                group.Add(blocks[i++]);
            if (i < blocks.Count)
                group.Add(blocks[i]);
            col.Item().EnsureSpace(110).Column(inner =>
            {
                inner.Spacing(6);
                foreach (var block in group)
                    One(inner, block, width);
            });
        }
    }

    /// <summary>Lato, with the monospace font standing in for the symbols Lato lacks.</summary>
    public static TextStyle Fallback(TextStyle style) => style.FontFamily("Lato", Mono);

    private static bool Leads(PdfBlock block) => block is PdfHeadingBlock or PdfDetailsBlock;

    private static void One(ColumnDescriptor col, PdfBlock block, float width)
    {
        switch (block)
        {
            case PdfHeadingBlock heading:
                Heading(col, heading);
                break;
            case PdfDetailsBlock details:
                col.Item().PaddingTop(4).BorderLeft(3).BorderColor(Ink).Background(Paper).PaddingVertical(5).PaddingHorizontal(8)
                    .Text(text => Runs(text, details.Runs, bold: true));
                break;
            case PdfParagraphBlock paragraph:
                col.Item().Text(text =>
                {
                    if (paragraph.Muted)
                        text.DefaultTextStyle(style => style.FontSize(8).FontColor(Muted));
                    Runs(text, paragraph.Runs);
                });
                break;
            case PdfCodeBlock code:
                Code(col, code.Text, width);
                break;
            case PdfPlainTextBlock plain:
                Lines(col, plain.Lines, width);
                break;
            case PdfQuoteBlock quote:
                col.Item().BorderLeft(3).BorderColor(Rule).PaddingLeft(10).Column(inner =>
                {
                    inner.Spacing(6);
                    Draw(inner, quote.Blocks, width - 13);
                });
                break;
            case PdfListBlock list:
                List(col, list, width);
                break;
            case PdfRuleBlock:
                col.Item().PaddingVertical(4).LineHorizontal(1).LineColor(Rule);
                break;
            case PdfSvgBlock svg:
                col.Item().AspectRatio(svg.Ratio).Svg(svg.Svg);
                break;
            case PdfCardsBlock cards:
                Cards(col, cards, width);
                break;
            case PdfGridBlock grid:
                Grid(col, grid, width);
                break;
        }
    }

    private static void Heading(ColumnDescriptor col, PdfHeadingBlock heading)
    {
        var size = heading.Level switch { 1 => 15f, 2 => 13f, 3 => 11.5f, _ => 10f };
        col.Item().PaddingTop(heading.Level <= 2 ? 8 : 4).Text(text =>
        {
            text.DefaultTextStyle(style => style.FontSize(size).FontColor(Ink));
            Runs(text, heading.Runs, bold: true);
        });
        if (heading.Level <= 2)
            col.Item().PaddingBottom(2).LineHorizontal(1).LineColor(heading.Level == 1 ? Ink : Rule);
    }

    private static void List(ColumnDescriptor col, PdfListBlock list, float width)
    {
        if (list.Items.Count == 0)
            return;
        var marker = list.Items.Max(item => item.Marker.Length) > 2 ? 22 : 14;
        col.Item().PaddingLeft(6).Column(items =>
        {
            items.Spacing(3);
            foreach (var item in list.Items)
                items.Item().Row(row =>
                {
                    row.ConstantItem(marker).Text(item.Marker);
                    row.RelativeItem().Column(inner =>
                    {
                        inner.Spacing(3);
                        Draw(inner, item.Blocks, width - marker - 6);
                    });
                });
        });
    }

    private static void Code(ColumnDescriptor col, string code, float width)
    {
        var lines = Split(code);
        col.Item().Background(Paper).Border(1).BorderColor(Rule).Padding(8)
            .Column(inner => Lines(inner, lines, width - 18));
    }

    /// <summary>Lines as written. The type shrinks so the longest line fits and columns stay aligned.</summary>
    private static void Lines(ColumnDescriptor col, IReadOnlyList<string> lines, float width)
    {
        var longest = Math.Max(1, lines.Count == 0 ? 1 : lines.Max(line => line.Length));
        var size = Math.Clamp(width / (longest * 0.61f), 5f, 9f);
        col.Item().Text(text =>
        {
            text.DefaultTextStyle(style => style.FontFamily(Mono).FontSize(size).LineHeight(1.25f));
            for (var i = 0; i < lines.Count; i++)
                text.Span((i == 0 ? "" : "\n") + lines[i]);
        });
    }

    /// <summary>Line breaks normalised and tabs expanded to four-column stops.</summary>
    public static IReadOnlyList<string> Split(string text)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n').Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            int at;
            while ((at = lines[i].IndexOf('\t')) >= 0)
                lines[i] = lines[i][..at] + new string(' ', 4 - at % 4) + lines[i][(at + 1)..];
        }
        return lines;
    }

    private static void Cards(ColumnDescriptor col, PdfCardsBlock block, float width)
    {
        var across = width > 650 ? 4 : 2;
        foreach (var line in block.Cards.Chunk(across))
            col.Item().ShowEntire().Row(row =>
            {
                row.Spacing(10);
                foreach (var card in line)
                    row.RelativeItem().Border(1).BorderColor(Rule).Column(inner => Card(inner, card));
                for (var i = line.Length; i < across; i++)
                    row.RelativeItem();
            });
    }

    private static void Card(ColumnDescriptor col, PdfCard card)
    {
        col.Item().Background(Band).PaddingVertical(5).PaddingHorizontal(8).Text(card.Title).SemiBold();
        col.Item().Padding(8).Column(body =>
        {
            body.Spacing(5);
            if (!string.IsNullOrEmpty(card.Headline))
                body.Item().Text(card.Headline).FontSize(22).SemiBold();
            if (card.UncoveredPercent is { } uncovered)
                Bar(body.Item().Height(8), [new PdfBarPart(Green, 100 - uncovered), new PdfBarPart(Red, uncovered)]);
            if (!string.IsNullOrEmpty(card.Note))
                body.Item().Text(card.Note).Italic().FontColor(Muted);
            foreach (var field in card.Fields)
                body.Item().BorderBottom(1).BorderColor(Rule).PaddingBottom(3).Row(row =>
                {
                    row.AutoItem().PaddingRight(8).Text(field.Name).FontSize(8).SemiBold();
                    row.RelativeItem().Text(field.Value).FontSize(8).AlignRight();
                });
        });
    }

    private static void Bar(IContainer container, IReadOnlyList<PdfBarPart> parts)
    {
        container.Row(row =>
        {
            foreach (var part in parts.Where(part => part.Percent > 0))
                row.RelativeItem(part.Percent).Background(part.Color);
        });
    }

    private static void Grid(ColumnDescriptor col, PdfGridBlock grid, float width)
    {
        var count = grid.Header.Concat(grid.Rows).Select(row => row.Cells.Sum(cell => cell.Span)).DefaultIfEmpty(0).Max();
        if (count == 0)
            return;

        var fit = PdfGridFit.Measure(grid, count, width);
        var groups = GroupStarts(grid);
        col.Item().DefaultTextStyle(style => style.FontSize(fit.FontSize)).Table(table =>
        {
            table.ColumnsDefinition(columns =>
            {
                foreach (var size in fit.Widths)
                    columns.RelativeColumn(size);
            });
            if (grid.Header.Count > 0)
                table.Header(header =>
                {
                    foreach (var row in grid.Header)
                        Row(row, count, groups, (cell, at) => Cell(header.Cell(), cell, at, Band, true));
                });
            for (var i = 0; i < grid.Rows.Count; i++)
            {
                var row = grid.Rows[i];
                var back = row.Strong ? Paper : null;
                Row(row, count, groups, (cell, at) => Cell(table.Cell(), cell, at, back, row.Strong));
            }
        });

        void Cell(ITableCellContainer target, PdfGridCell cell, bool divider, string? back, bool bold)
        {
            IContainer box = target.ColumnSpan((uint)cell.Span);
            if ((cell.Background ?? back) is { } color)
                box = box.Background(color);
            box = box.BorderBottom(0.5f).BorderLeft(divider ? 0.5f : 0).BorderColor(Rule)
                .PaddingVertical(fit.Pad).PaddingHorizontal(PdfGridFit.Side);
            if (cell.Bar is { } bar)
            {
                Bar(box.AlignMiddle().Height(fit.FontSize * 0.8f), bar);
                return;
            }
            box.Text(text =>
            {
                if (cell.Align == PdfAlign.Right)
                    text.AlignRight();
                else if (cell.Align == PdfAlign.Center)
                    text.AlignCenter();
                Runs(text, cell.Runs, bold);
            });
        }
    }

    /// <summary>Every row is padded to the full column count, so a short row cannot pull the next one up.</summary>
    private static void Row(PdfGridRow row, int count, HashSet<int> groups, Action<PdfGridCell, bool> draw)
    {
        var at = 0;
        foreach (var cell in row.Cells)
        {
            draw(cell, groups.Contains(at));
            at += cell.Span;
        }
        for (; at < count; at++)
            draw(new PdfGridCell([]), groups.Contains(at));
    }

    /// <summary>Where a grouped header starts a new group. Those columns get a divider.</summary>
    private static HashSet<int> GroupStarts(PdfGridBlock grid)
    {
        var starts = new HashSet<int>();
        if (grid.Header.Count < 2)
            return starts;
        var at = 0;
        foreach (var cell in grid.Header[0].Cells)
        {
            if (at > 0)
                starts.Add(at);
            at += cell.Span;
        }
        return starts;
    }

    private static void Runs(TextDescriptor text, IReadOnlyList<PdfRun> runs, bool bold = false)
    {
        foreach (var run in runs)
        {
            var url = Followable(run.Url);
            var span = url is null ? text.Span(run.Text) : text.Hyperlink(run.Text, url);
            if (bold || run.Bold)
                span.SemiBold();
            if (run.Italic)
                span.Italic();
            if (run.Strike)
                span.Strikethrough();
            if (run.Code)
                span.FontFamily(Mono).BackgroundColor(Band);
            if (url is not null)
                span.FontColor(Link).Underline();
        }
    }

    /// <summary>Relative links point nowhere once the PDF is moved, so only full addresses stay links.</summary>
    private static string? Followable(string? url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri)
           && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeMailto)
            ? uri.AbsoluteUri
            : null;

    /// <summary>Column widths and type size for a table, from an estimate of how wide its text is.</summary>
    private sealed record PdfGridFit(float FontSize, float Pad, float[] Widths)
    {
        public const float Side = 3;
        private const float LongestWord = 110;

        public static PdfGridFit Measure(PdfGridBlock grid, int count, float width)
        {
            var natural = new float[count];
            var least = new float[count];
            foreach (var row in grid.Header.Concat(grid.Rows))
            {
                var bold = row.Strong || grid.Header.Contains(row);
                var at = 0;
                foreach (var cell in row.Cells)
                {
                    if (cell.Span == 1 && cell.Bar is null)
                    {
                        var text = string.Concat(cell.Runs.Select(run => run.Text));
                        var weight = bold || cell.Runs.Any(run => run.Bold) ? 1.08f : 1.02f;
                        natural[at] = Math.Max(natural[at], text.Split('\n').Max(Ems) * weight);
                        least[at] = Math.Max(least[at], text.Split(' ', '\n').Max(Ems) * weight);
                    }
                    at += cell.Span;
                }
            }

            var bars = Enumerable.Range(0, count).Select(at => grid.Rows.Any(row => IsBar(row, at))).ToArray();
            var size = grid.Dense ? 7f : 9f;
            while (true)
            {
                var want = natural.Select((ems, at) => bars[at] ? BarWidth : ems * size + 2 * Side + 1).ToArray();
                var need = least.Select((ems, at) => bars[at] ? BarWidth : Math.Min(ems * size, LongestWord) + 2 * Side + 1).ToArray();
                var pad = grid.Dense ? 2f : size >= 8 ? 3f : 2f;
                if (want.Sum() <= width)
                    return new PdfGridFit(size, pad, want);
                if (need.Sum() <= width || size <= 5)
                {
                    var spare = Math.Max(0, width - need.Sum());
                    var short_ = want.Select((value, at) => value - need[at]).ToArray();
                    var total = Math.Max(1, short_.Sum());
                    return new PdfGridFit(size, pad, need.Select((value, at) => value + spare * short_[at] / total).ToArray());
                }
                size -= 0.5f;
            }
        }

        private static bool IsBar(PdfGridRow row, int column)
        {
            var at = 0;
            foreach (var cell in row.Cells)
            {
                if (at == column)
                    return cell.Bar is not null;
                at += cell.Span;
            }
            return false;
        }

        private static float Ems(string text)
        {
            var total = 0f;
            foreach (var c in text)
                total += c switch
                {
                    'm' or 'w' or 'M' or 'W' or '@' or '%' => 0.86f,
                    'i' or 'j' or 'l' or '.' or ',' or ':' or ';' or '\'' or '|' or '!' or 'I' => 0.27f,
                    'f' or 't' or 'r' or ' ' or '(' or ')' or '/' or '-' => 0.37f,
                    >= 'A' and <= 'Z' => 0.68f,
                    >= '0' and <= '9' => 0.58f,
                    > '\u2E80' => 1f,
                    _ => 0.55f,
                };
            return total;
        }
    }
}
