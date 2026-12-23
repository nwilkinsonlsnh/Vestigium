using System.Text;

namespace Vestigium.Helpers.Pdf.Tests;

public sealed class PdfRenderTests
{
    private const string Summary = """
        <html><body><div class="container"><div class="containerleft">
        <h1>Summary<a class="button" href="https://example.com">Star</a></h1>
        <div class="card-group"><div class="card"><div class="card-header">Line coverage</div><div class="card-body">
        <div class="large cardpercentagebar cardpercentagebar24">76%</div>
        <table><tr><th>Covered lines:</th><td class="right">76</td></tr></table></div></div></div>
        <h1>Coverage</h1><coverage-info><table class="overview">
        <thead><tr><th></th><th colspan="3">Line coverage</th></tr><tr><th>Name</th><th>Covered</th><th colspan="2">Percentage</th></tr></thead>
        <tbody><tr><th>App</th><th class="right">76</th><th class="right">76%</th><th><table class="coverage"><tr><td class="green covered76">&nbsp;</td><td class="red covered24">&nbsp;</td></tr></table></th></tr>
        <tr><td>App.Thing</td><td class="lightred right">76</td><td class="right">76%</td><td><table class="coverage"><tr><td class="gray covered100">&nbsp;</td></tr></table></td></tr></tbody>
        </table></coverage-info><script>ignored()</script></div></div></body></html>
        """;

    private static IReadOnlyList<PdfBlock> Markdown(string text)
        => new PdfDocument().AddMarkdown(text).Sections[0].Blocks!;

    private static string Text(IEnumerable<PdfRun> runs) => string.Concat(runs.Select(run => run.Text));

    private static void IsPdf(PdfDocument document)
        => Assert.Equal("%PDF", Encoding.ASCII.GetString(PdfEvidence.Build(document), 0, 4));

    [Fact]
    public void Markdown_keeps_structure_and_emphasis()
    {
        var blocks = Markdown("# Title\n\nA **bold** and *slanted* [link](https://example.com) with `code`.\n\n- one\n- two");

        Assert.Equal("Title", Text(Assert.IsType<PdfHeadingBlock>(blocks[0]).Runs));
        var runs = Assert.IsType<PdfParagraphBlock>(blocks[1]).Runs;
        Assert.True(runs.Single(run => run.Text == "bold").Bold);
        Assert.True(runs.Single(run => run.Text == "slanted").Italic);
        Assert.True(runs.Single(run => run.Text == "code").Code);
        Assert.Equal("https://example.com", runs.Single(run => run.Text == "link").Url);
        Assert.Equal(2, Assert.IsType<PdfListBlock>(blocks[2]).Items.Count);
    }

    [Fact]
    public void Markdown_table_drops_an_empty_header_and_keeps_alignment()
    {
        var grid = Assert.IsType<PdfGridBlock>(Assert.Single(Markdown("|||\n|:---|---:|\n| **Lines:** | 5 |")));

        Assert.Empty(grid.Header);
        var row = Assert.Single(grid.Rows);
        Assert.Equal("Lines:", Text(row.Cells[0].Runs));
        Assert.Equal(PdfAlign.Right, row.Cells[1].Align);
    }

    [Fact]
    public void Collapsed_details_are_expanded()
    {
        var blocks = Markdown("<details><summary>App - 50%</summary>\n\n|**Name**|\n|:---|\n|App.Thing|\n\n</details>");

        Assert.Equal("App - 50%", Text(Assert.IsType<PdfDetailsBlock>(blocks[0]).Runs));
        Assert.Equal("App.Thing", Text(Assert.IsType<PdfGridBlock>(blocks[1]).Rows[0].Cells[0].Runs));
    }

    [Fact]
    public void Text_keeps_blank_lines_and_indentation()
    {
        var plain = Assert.IsType<PdfPlainTextBlock>(new PdfDocument().AddText("Top\r\n\r\n  App   50%\r\n\tx\r\n").Sections[0].Blocks![0]);

        Assert.Equal(["Top", "", "  App   50%", "    x"], plain.Lines);
    }

    [Fact]
    public void Summary_html_reads_cards_grouped_header_and_bars()
    {
        var blocks = new PdfDocument().AddHtmlSummary(Summary).Sections[0].Blocks!;

        Assert.Equal("Summary", Text(blocks.OfType<PdfHeadingBlock>().First().Runs));
        var card = Assert.Single(blocks.OfType<PdfCardsBlock>().Single().Cards);
        Assert.Equal(("Line coverage", "76%", 24), (card.Title, card.Headline, card.UncoveredPercent));
        Assert.Equal("76", Assert.Single(card.Fields).Value);

        var grid = blocks.OfType<PdfGridBlock>().Single();
        Assert.Equal(2, grid.Header.Count);
        Assert.Equal(3, grid.Header[0].Cells[1].Span);
        Assert.Equal(2, grid.Rows.Count);
        Assert.True(grid.Rows[0].Strong);
        Assert.Equal([76f, 24f], grid.Rows[0].Cells[3].Bar!.Select(part => part.Percent));
        Assert.NotNull(grid.Rows[1].Cells[1].Background);
    }

    [Fact]
    public void Other_html_is_refused()
        => Assert.Throws<ArgumentException>(() => new PdfDocument().AddHtmlSummary("<html><body><p>Hello</p></body></html>"));

    [Fact]
    public void Orientation_follows_the_content_unless_set()
    {
        Assert.False(new PdfDocument().AddMarkdown("x").IsLandscape);
        Assert.False(new PdfDocument().AddText("x").IsLandscape);
        Assert.True(new PdfDocument().AddHtmlSummary(Summary).IsLandscape);
        Assert.False(new PdfDocument { Orientation = PdfOrientation.Portrait }.AddHtmlSummary(Summary).IsLandscape);
        Assert.True(new PdfDocument { Orientation = PdfOrientation.Landscape }.AddText("x").IsLandscape);
    }

    [Fact]
    public void Every_kind_of_document_builds()
    {
        IsPdf(new PdfDocument().AddMarkdown("# A\n\n> quote\n\n```\ncode\n```\n\n---\n\n1. x\n\nemoji \U0001F600"));
        IsPdf(new PdfDocument().AddMarkdown(""));
        IsPdf(new PdfDocument().AddText(""));
        IsPdf(new PdfDocument().AddText("  indented\n" + new string('x', 400)));
        IsPdf(new PdfDocument().AddHtmlSummary(Summary));
    }

    [Fact]
    public void Existing_documents_keep_their_defaults()
    {
        var document = new PdfDocument()
            .AddFields("Fields", new PdfField { Name = "Job", Value = "1" })
            .AddTable("Table", ["A", "B"], [["1", "2"]]);

        Assert.Equal("Vestigium evidence", document.FooterText);
        Assert.False(document.IsLandscape);
        IsPdf(document);
        Assert.Equal(PdfVerifyResult.NoTrailer, PdfEvidence.Verify(PdfEvidence.Build(document)).Result);
    }

    [Fact]
    public void A_sealed_document_still_verifies()
    {
        if (!OperatingSystem.IsWindows())
            return; // The seal key is held with DPAPI.

        var document = new PdfDocument { Seal = true }.AddMarkdown("# Sealed");
        Assert.Equal(PdfVerifyResult.Valid, PdfEvidence.Verify(PdfEvidence.Build(document)).Result);
    }

    private const string Png =
        "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAQAAAAECAIAAADBdxzrAAAADUlEQVR42mP4z8BQDwAEgAF/QualAAAAAA==";

    private static string WideTable(int columns)
    {
        var head = "| " + string.Join(" | ", Enumerable.Range(1, columns).Select(i => "C" + i)) + " |";
        var rule = "|" + string.Concat(Enumerable.Repeat("---|", columns));
        var row = "| " + string.Join(" | ", Enumerable.Range(1, columns).Select(i => "v" + i)) + " |";
        return head + "\n" + rule + "\n" + row + "\n";
    }

    [Fact]
    public void A_wide_markdown_table_makes_the_document_landscape_unless_set()
    {
        Assert.True(new PdfDocument().AddMarkdown("# T\n\n" + WideTable(8)).IsLandscape);
        Assert.True(new PdfDocument().AddMarkdown("> " + WideTable(9).Replace("\n", "\n> ")).IsLandscape);
        Assert.False(new PdfDocument().AddMarkdown("# T\n\n" + WideTable(7)).IsLandscape);
        Assert.False(new PdfDocument { Orientation = PdfOrientation.Portrait }.AddMarkdown(WideTable(12)).IsLandscape);
        Assert.True(new PdfDocument { Orientation = PdfOrientation.Landscape }.AddMarkdown("plain").IsLandscape);
    }

    [Fact]
    public void Identifiers_may_break_after_a_separator_but_numbers_may_not()
    {
        Assert.Equal("Vestigium.\u200BHelpers.\u200BPdf", PdfBlockPages.Breakable("Vestigium.Helpers.Pdf"));
        Assert.Equal("76.3% (32501 of 42543)", PdfBlockPages.Breakable("76.3% (32501 of 42543)"));
        Assert.Equal("snake_\u200Bcase and a-\u200Bb", PdfBlockPages.Breakable("snake_case and a-b"));
    }

    [Fact]
    public void Images_are_loaded_from_data_uris_and_local_files_and_otherwise_keep_their_alt_text()
    {
        var folder = Path.Combine(Path.GetTempPath(), "vestigium-pdf-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(folder, "img"));
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "img", "dot.png"), Convert.FromBase64String(Png.Split(',')[1]));

            var embedded = Assert.IsType<PdfImageBlock>(Markdown("![dot](" + Png + ")")[0]);
            Assert.NotNull(embedded.Image);

            var relative = Assert.IsType<PdfImageBlock>(new PdfDocument().AddMarkdown("![dot](img/dot.png)", folder).Sections[0].Blocks![0]);
            Assert.NotNull(relative.Image);

            var absolute = Assert.IsType<PdfImageBlock>(Markdown("![dot](" + Path.Combine(folder, "img", "dot.png").Replace('\\', '/') + ")")[0]);
            Assert.NotNull(absolute.Image);

            foreach (var missing in new[] { "![remote](https://example.com/a.png)", "![gone](img/none.png)" })
            {
                var block = Assert.IsType<PdfImageBlock>(new PdfDocument().AddMarkdown(missing, folder).Sections[0].Blocks![0]);
                Assert.Null(block.Image);
            }
            Assert.Equal("remote", Assert.IsType<PdfImageBlock>(Markdown("![remote](https://example.com/a.png)")[0]).Alt);

            IsPdf(new PdfDocument().AddMarkdown("Text ![dot](" + Png + ") inline\n\n![dot](img/dot.png)\n\n![x](https://example.com/a.png)", folder));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Emoji_and_cjk_text_render_with_system_fonts_and_leave_the_setting_as_it_was()
    {
        var before = QuestPDF.Settings.UseSystemFonts;
        IsPdf(new PdfDocument().AddMarkdown("# Status \U0001F600 \u2705\n\n\u4E2D\u6587\u6D4B\u8BD5 \u65E5\u672C\u8A9E\u30C6\u30B9\u30C8"));
        IsPdf(new PdfDocument().AddText("\U0001F680 \u4E2D\u6587"));
        Assert.Equal(before, QuestPDF.Settings.UseSystemFonts);
        IsPdf(new PdfDocument().AddFields("Fields", new PdfField { Name = "Job", Value = "1" }));
        Assert.Equal(before, QuestPDF.Settings.UseSystemFonts);
    }
}
