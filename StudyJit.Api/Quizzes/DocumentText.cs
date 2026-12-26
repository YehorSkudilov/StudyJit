using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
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
        using var pdf = PdfDocument.Open(path);
        var text = new StringBuilder();
        foreach (var page in pdf.GetPages())
        {
            var content = ContentOrderTextExtractor.GetText(page).Trim();
            if (content.Length > 0)
                text.AppendLine($"[Page {page.Number}]").AppendLine(content).AppendLine();
        }
        return text.Length < pdf.NumberOfPages * MinCharsPerPage ? null : text.ToString();
    }

    static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";

    static string? Docx(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var entry = zip.GetEntry("word/document.xml");
        if (entry == null)
            return null;
        using var stream = entry.Open();
        var body = XDocument.Load(stream);
        var text = new StringBuilder();
        foreach (var paragraph in body.Descendants(W + "p"))
        {
            var line = new StringBuilder();
            foreach (var node in paragraph.Descendants())
            {
                if (node.Name == W + "t")
                    line.Append(node.Value);
                else if (node.Name == W + "tab")
                    line.Append('\t');
                else if (node.Name == W + "br" || node.Name == W + "cr")
                    line.AppendLine();
            }
            // Table cells come out one per line, which reads fine.
            text.AppendLine(line.ToString());
        }
        return text.ToString();
    }

    /// <summary>Each slide's text in order, then its speaker notes, which often say what the slide only hints at.</summary>
    static string? Pptx(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var slides = zip.Entries.Select(e => (Entry: e, Match: SlideName().Match(e.FullName)))
            .Where(x => x.Match.Success).OrderBy(x => int.Parse(x.Match.Groups[1].Value)).ToList();
        var text = new StringBuilder();
        foreach (var (entry, match) in slides)
        {
            var number = match.Groups[1].Value;
            var slide = Paragraphs(entry);
            var notes = zip.GetEntry($"ppt/notesSlides/notesSlide{number}.xml") is { } n
                // Notes pages repeat the slide number as a lone digit; drop it.
                ? Paragraphs(n).Where(l => l != number).ToList()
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

    static List<string> Paragraphs(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        return XDocument.Load(stream).Descendants(A + "p")
            .Select(p => string.Concat(p.Descendants(A + "t").Select(t => t.Value)).Trim())
            .Where(l => l.Length > 0).ToList();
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
