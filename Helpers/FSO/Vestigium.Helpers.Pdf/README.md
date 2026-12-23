# Vestigium.Helpers.Pdf

Evidence PDFs. A report body and a trailer page. The trailer names who ran it, where, and when, and carries a hash so a later check can tell if the file was edited.

This detects an edit. It is not a certificate signature and it does not prove who made the file. The seal key is per machine, held with DPAPI, and it is not in the PDF.

It also renders Markdown, plain text, and the ReportGenerator summary page. The seal is opt-in and off by default.

## Identity

| Field | Value |
|---|---|
| Package | `Vestigium.Helpers.Pdf` 1.4.0 |
| TFM | `net10.0` |
| Depends on | `Vestigium.Helpers.Hashing` 1.4.1, `QuestPDF`, `Markdig`, `AngleSharp` |
| License | MIT. The embedded DejaVu Sans Mono font has its own license, in `Fonts/` |
| Contract | [002 -- Requirements Document](https://github.com/nwilkinsonlsnh/Vestigium.Helpers/tree/main/Vestigium.Documentation/Vestigium/Helpers/Pdf/002%20--%20Requirements%20Document) |

## Consume

```xml
<PackageReference Include="Vestigium.Helpers.Pdf" Version="1.4.0" />
```

## Documents

```csharp
var document = new PdfDocument { Title = "Coverage summary", FooterText = "My tool" };
document.AddMarkdown(File.ReadAllText("Summary.md"));
File.WriteAllBytes("Summary.md.pdf", PdfEvidence.Build(document));
```

| Member | What it does |
|---|---|
| `AddFields`, `AddTable` | Sections of name and value pairs, or a plain table |
| `AddMarkdown` | Headings, paragraphs, emphasis, links, lists, code, quotes, tables, and `<details>` sections, which print expanded |
| `AddText` | Monospace text. Line breaks and indentation are kept, and the type shrinks to fit the longest line |
| `AddHtmlSummary` | The ReportGenerator `HtmlSummary` page: cards, history charts, risk hotspots, and the coverage table with its bars. Throws `ArgumentException` for any other HTML |
| `Orientation` | `Portrait` or `Landscape`. Left unset, a document with an HTML summary is landscape and anything else is portrait |
| `FooterText` | Defaults to `Vestigium evidence` |

## Limits

- `AddHtmlSummary` is not a browser. It redraws the summary page and does not follow the full report's class pages.
- Markdown images print their alt text.
- In Markdown, text and HTML documents, characters outside the bundled Lato and DejaVu Sans Mono fonts, such as emoji and Chinese or Japanese text, print as placeholders.
