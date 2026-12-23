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

    /// <summary>
    /// Tried in order for characters Lato and DejaVu Sans Mono lack. Only fonts installed on the machine are used, so the
    /// list names the usual Windows, macOS and Linux fonts for emoji, symbols and Chinese, Japanese and Korean text.
    /// </summary>
    private static readonly string[] GlyphFallbacks =
    [
        "Segoe UI Emoji", "Segoe UI Symbol", "Apple Color Emoji", "Noto Color Emoji",
        "Microsoft YaHei", "Yu Gothic", "Malgun Gothic", "PingFang SC", "Hiragino Sans",
        "Noto Sans CJK SC", "Noto Sans CJK JP", "Noto Sans CJK KR", "Noto Sans Symbols", "Noto Sans Symbols 2", "DejaVu Sans",
    ];

    private static readonly string[] TextFonts = ["Lato", Mono, .. GlyphFallbacks];

    private static readonly string[] MonoFonts = [Mono, "Lato", .. GlyphFallbacks];

    private static readonly Lock Gate = new();
    private static bool _registered;

    /// <summary>
    /// One lock for every render, evidence PDFs included, because the new document types change process-wide
    /// QuestPDF settings while they render.
    /// </summary>
    public static Lock RenderLock => Gate;

    /// <summary>
    /// Report text can hold any character. For the length of this call a glyph the bundled fonts lack is looked up in
    /// the fonts installed on the system, such as Segoe UI Emoji and Microsoft YaHei on Windows, and only a glyph no
    /// font has prints as a placeholder, where QuestPDF would otherwise refuse the whole document. Both settings are
    /// process wide, so they are put back and renders take turns.
    /// </summary>
    public static byte[] Generate(Func<byte[]> render)
    {
        lock (Gate)
        {
            var strict = QuestPDF.Settings.ThrowOnMissingTextGlyphs;
            var system = QuestPDF.Settings.UseSystemFonts;
            var families = QuestPDF.Settings.ThrowOnMissingFontFamilies;
            try
            {
                QuestPDF.Settings.ThrowOnMissingTextGlyphs = false;
                QuestPDF.Settings.UseSystemFonts = true;
                // Most machines lack some of the fallback families named above.
                QuestPDF.Settings.ThrowOnMissingFontFamilies = false;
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
                QuestPDF.Settings.UseSystemFonts = system;
                QuestPDF.Settings.ThrowOnMissingFontFamilies = families;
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
    public static TextStyle Fallback(TextStyle style) => style.FontFamily(TextFonts);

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
            case PdfImageBlock image:
                Picture(col.Item(), image.Image, image.Alt, width);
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

    /// <summary>The picture, no wider than the text and no taller than a page. Without one, the alt text in italics.</summary>
    private static void Picture(IContainer container, PdfImage? image, string alt, float width)
    {
        if (image is null)
        {
            if (alt.Length > 0)
                container.Text(alt).Italic();
            return;
        }
        if (Decoded(image) is { } decoded)
        {
            // Drawn at its natural size (96 dpi), shrunk to fit the text width or most of a page height.
            var box = container.AlignLeft();
            if (NaturalWidth(image.Data) is { } natural)
                box = box.Width(Math.Min(natural, width));
            else
                box = box.MaxWidth(width);
            box.MaxHeight(680).Image(decoded).FitArea();
        }
        else if (alt.Length > 0)
            container.Text(alt).Italic();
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
            text.DefaultTextStyle(style => style.FontFamily(MonoFonts).FontSize(size).LineHeight(1.25f));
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
            var value = Breakable(run.Text);
            var span = url is null ? text.Span(value) : text.Hyperlink(value, url);
            if (bold || run.Bold)
                span.SemiBold();
            if (run.Italic)
                span.Italic();
            if (run.Strike)
                span.Strikethrough();
            if (run.Code)
                span.FontFamily(MonoFonts).BackgroundColor(Band);
            if (url is not null)
                span.FontColor(Link).Underline();
        }
    }

    /// <summary>Width in points at 96 dpi, from the PNG, JPEG or WEBP header. Null when the header cannot be read.</summary>
    private static float? NaturalWidth(byte[] d)
    {
        int Be16(int at) => (d[at] << 8) | d[at + 1];
        int Le16(int at) => d[at] | (d[at + 1] << 8);
        int? px = null;
        if (d[0] == 0x89 && d.Length >= 24)
            px = (d[16] << 24) | (d[17] << 16) | (d[18] << 8) | d[19];
        else if (d[0] == 0xFF)
        {
            for (var at = 2; at + 9 < d.Length;)
            {
                if (d[at] != 0xFF) { at++; continue; }
                var marker = d[at + 1];
                if (marker is 0xD8 or 0x01 || (marker >= 0xD0 && marker <= 0xD7)) { at += 2; continue; }
                if (marker is >= 0xC0 and <= 0xCF && marker is not (0xC4 or 0xC8 or 0xCC)) { px = Be16(at + 7); break; }
                at += 2 + Be16(at + 2);
            }
        }
        else if (d.Length >= 30)
        {
            var chunk = System.Text.Encoding.ASCII.GetString(d, 12, 4);
            if (chunk == "VP8X")
                px = 1 + (d[24] | (d[25] << 8) | (d[26] << 16));
            else if (chunk == "VP8L")
                px = 1 + (((d[22] << 8) | d[21]) & 0x3FFF);
            else if (chunk == "VP8 ")
                px = Le16(26) & 0x3FFF;
        }
        return px is > 0 ? px.Value * 0.75f : null;
    }

    /// <summary>Decodes once, so a picture QuestPDF cannot read falls back to its alt text before anything is drawn.</summary>
    private static Image? Decoded(PdfImage picture)
    {
        try
        {
            return Image.FromBinaryData(picture.Data);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Lets a long identifier such as a namespaced class name wrap after a '.', '/', '\', '_' or '-' instead of in the
    /// middle of a word, by putting a zero-width space after those characters. Not inside a number such as 76.3.
    /// </summary>
    internal static string Breakable(string value)
    {
        if (value.Length < 2 || value.IndexOfAny(['.', '/', '\\', '_', '-']) < 0)
            return value;
        var built = new System.Text.StringBuilder(value.Length + 8);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            built.Append(c);
            if (i == 0 || i == value.Length - 1 || c is not ('.' or '/' or '\\' or '_' or '-'))
                continue;
            var next = value[i + 1];
            if (char.IsWhiteSpace(next) || next == '\u200B')
                continue;
            if (c == '.' && char.IsDigit(value[i - 1]) && char.IsDigit(next))
                continue;
            if (c == '-' && !char.IsLetterOrDigit(value[i - 1]))
                continue;
            built.Append('\u200B');
        }
        return built.ToString();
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
                        least[at] = Math.Max(least[at], text.Split(' ', '\n').SelectMany(part => Breakable(part).Split('\u200B')).Max(Ems) * weight);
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
