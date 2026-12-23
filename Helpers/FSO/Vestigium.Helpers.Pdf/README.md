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
| Contract | [002 -- Requirements Document](https://github.com/nwilkinsonlsnh/Vestigium/blob/main/_Documentation/Vestigium.Documentation/Helpers/FSO/Pdf/Application/Requirements-Rev1a.md) |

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
| `AddMarkdown` | Headings, paragraphs, emphasis, links, lists, code, quotes, tables, and `<details>` sections, which print expanded. `AddMarkdown(markdown, baseDirectory)` also resolves relative image paths against that folder |
| `AddText` | Monospace text. Line breaks and indentation are kept, and the type shrinks to fit the longest line |
| `AddHtmlSummary` | The ReportGenerator `HtmlSummary` page: cards, history charts, risk hotspots, and the coverage table with its bars. Throws `ArgumentException` for any other HTML |
| `Orientation` | `Portrait` or `Landscape`. Left unset, a document with an HTML summary, or with a Markdown table of 8 or more columns, is landscape and anything else is portrait |
| `FooterText` | Defaults to `Vestigium evidence` |

## Limits

- `AddHtmlSummary` is not a browser. It redraws the summary page and does not follow the full report's class pages.
- Markdown images are drawn when they are a base64 `data:` URI or a local PNG, JPEG or WEBP file. A relative path is resolved against the `baseDirectory` given to `AddMarkdown`. Remote http and https images are not fetched. An image that cannot be loaded prints its alt text. A picture in the middle of a sentence is placed on its own line between the text before and after it.
- In Markdown, text and HTML documents, emoji, symbols and Chinese, Japanese or Korean text are drawn with fonts installed on the machine, such as Segoe UI Emoji and Microsoft YaHei on Windows or Noto Color Emoji and Noto Sans CJK on Linux. A character that none of the installed fonts has still prints as a placeholder. The existing evidence PDFs from `AddFields` and `AddTable` do not use system fonts.
- Long identifiers, such as namespaced class names, wrap after a `.`, `/`, `\`, `_` or `-` rather than in the middle of a word.
