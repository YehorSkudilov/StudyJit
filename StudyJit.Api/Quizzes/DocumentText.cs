using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace StudyJit.Api.Quizzes;

/// <summary>
/// The text of a PDF, Word (.docx) or PowerPoint (.pptx) file, read here so it goes straight into the AI's request: no
/// upload, no vector store to wait for, no searching it piece by piece, and the AI sees all of it. Null when there's no
/// usable text (a scanned PDF, an old .doc, a damaged file): those still go to OpenAI to read.
/// </summary>
public static partial class DocumentText
{
    /// <summary>Less text than this per page means the pages are pictures (e.g. scanned), which only OpenAI can read.</summary>
    const int MinCharsPerPage = 40;

    // Files come from anyone: a few MB can unpack to gigabytes, or take hours to lay out. Past these a file isn't read here.
    const long MaxFileBytes = 100 * 1024 * 1024;
    const long MaxXmlChars = 60 * 1024 * 1024;
    /// <summary>More text than a request takes anyway (see QuizGenerator).</summary>
    const int MaxChars = 2_000_000;
    static readonly TimeSpan MaxWork = TimeSpan.FromMinutes(2);

    public static string? Read(string path)
    {
        try
        {
            var text = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".pdf" => Pdf(path),
                ".docx" => Docx(path),
                ".pptx" => Pptx(path),
                _ => null,
            };
            return string.IsNullOrWhiteSpace(text) ? null : Tidy(text);
        }
        catch (Exception)
        {
            // Unreadable here: OpenAI gets the file instead.
            return null;
        }
    }

    static string? Pdf(string path)
    {
        if (new FileInfo(path).Length > MaxFileBytes)
            return null;
        using var pdf = PdfDocument.Open(path);
        var text = new StringBuilder();
        var work = System.Diagnostics.Stopwatch.StartNew();
        foreach (var page in pdf.GetPages())
        {
            var content = ContentOrderTextExtractor.GetText(page).Trim();
            if (content.Length > 0)
                text.AppendLine($"[Page {page.Number}]").AppendLine(content).AppendLine();
            if (text.Length > MaxChars || work.Elapsed > MaxWork)
                return null;
        }
        return text.Length < pdf.NumberOfPages * MinCharsPerPage ? null : text.ToString();
    }

    const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    const string A = "http://schemas.openxmlformats.org/drawingml/2006/main";

    static string? Docx(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        if (zip.GetEntry("word/document.xml") is not { } entry)
            return null;
        // Table cells come out one per line, which reads fine.
        return string.Join("\n", Paragraphs(entry, W, new Budget()));
    }

    /// <summary>Each slide's text in order, then its speaker notes, which often say what the slide only hints at.</summary>
    static string? Pptx(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var slides = zip.Entries.Select(e => (Entry: e, Match: SlideName().Match(e.FullName)))
            .Where(x => x.Match.Success).OrderBy(x => int.Parse(x.Match.Groups[1].Value)).ToList();
        var text = new StringBuilder();
        var budget = new Budget();
        foreach (var (entry, match) in slides)
        {
            var number = match.Groups[1].Value;
            var slide = Lines(entry, budget);
            var notes = zip.GetEntry($"ppt/notesSlides/notesSlide{number}.xml") is { } n
                // Notes pages repeat the slide number as a lone digit; drop it.
                ? Lines(n, budget).Where(l => l != number).ToList()
                : [];
            if (slide.Count == 0 && notes.Count == 0)
                continue;
            text.AppendLine($"[Slide {number}]");
            foreach (var line in slide)
                text.AppendLine(line);
            if (notes.Count > 0)
                text.AppendLine("Notes: " + string.Join(" ", notes));
            text.AppendLine();
        }
        return text.ToString();
    }

    static List<string> Lines(ZipArchiveEntry entry, Budget budget) =>
        [.. Paragraphs(entry, A, budget).Select(l => l.Trim()).Where(l => l.Length > 0)];

    /// <summary>What's left of a document's allowance: a small zip can hold any amount of XML.</summary>
    sealed class Budget
    {
        public long Xml = MaxXmlChars;
        public int Text = MaxChars;
    }

    /// <summary>
    /// The paragraphs of a Word document or a slide, read as they stream past rather than as a whole tree in memory. Throws
    /// once the document's <paramref name="budget"/> is used up.
    /// </summary>
    static List<string> Paragraphs(ZipArchiveEntry entry, string ns, Budget budget)
    {
        var paragraphs = new List<string>();
        var line = new StringBuilder();
        var inText = false;
        using var stream = entry.Open();
        using var xml = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = Math.Max(1, budget.Xml),
            IgnoreComments = true, IgnoreProcessingInstructions = true,
        });
        while (xml.Read())
        {
            if (xml.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace)
            {
                if (!inText)
                    continue;
                line.Append(xml.Value);
                if ((budget.Text -= xml.Value.Length) < 0)
                    throw new InvalidDataException("Too much text.");
                continue;
            }
            if (xml.NodeType is not (XmlNodeType.Element or XmlNodeType.EndElement) || xml.NamespaceURI != ns)
                continue;
            var start = xml.NodeType == XmlNodeType.Element;
            switch (xml.LocalName)
            {
                case "t":
                    inText = start && !xml.IsEmptyElement;
                    break;
                case "tab" when start && ns == W:
                    line.Append('\t');
                    break;
                case "br" or "cr" when start && ns == W:
                    line.AppendLine();
                    break;
                case "p" when !start || xml.IsEmptyElement:
                    paragraphs.Add(line.ToString());
                    line.Clear();
                    // Empty ones take memory too.
                    if (--budget.Text < 0)
                        throw new InvalidDataException("Too much text.");
                    break;
            }
        }
        budget.Xml -= entry.Length;
        return paragraphs;
    }

    /// <summary>Collapses runs of spaces and blank lines, which PDFs and slides are full of.</summary>
    static string Tidy(string text) => BlankLines().Replace(Spaces().Replace(text.Replace("\r", ""), " "), "\n\n").Trim();

    [GeneratedRegex(@"^ppt/slides/slide(\d+)\.xml$")]
    private static partial Regex SlideName();

    [GeneratedRegex(@"[ \t\u00A0]{2,}")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\n\s*\n\s*\n+")]
    private static partial Regex BlankLines();
}
