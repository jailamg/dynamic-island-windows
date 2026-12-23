using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Xml;
using System.Xml.Linq;
using DynamicIsland.Ai;

namespace DynamicIsland;

/// <summary>What can be sent about a file: its text, or the picture/PDF itself.</summary>
public sealed record FileContent(string? Text, FileAttachment? File);

public static class FileReader
{
    private const long LargestFile = 50_000_000, LargestScan = 14_000_000;
    private const int LongestText = 600_000;

    /// <summary>Throws <see cref="ChatException"/> with a message for the user when the file cannot be used.</summary>
    public static Task<FileContent> ReadAsync(string path) => Task.Run(() =>
    {
        var name = Path.GetFileName(path);
        try
        {
            if (Directory.Exists(path)) throw new ChatException("This is a folder. Add the file you want to ask about.");
            if (new FileInfo(path).Length > LargestFile) throw new ChatException($"{name} is too large (over 50 MB).");
            var content = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp" or ".tif" or ".tiff" => ReadPicture(path),
                ".pdf" => ReadPdf(path),
                ".docx" => ReadOffice(path, n => n == "word/document.xml"),
                ".pptx" => ReadOffice(path, n => n.StartsWith("ppt/slides/slide") && n.EndsWith(".xml")),
                _ => new FileContent(ReadText(path), null),
            };
            if (content.File is null && string.IsNullOrWhiteSpace(content.Text)) throw new ChatException($"No text was found in {name}.");
            if (content.Text?.Length > LongestText) throw new ChatException($"{name} has too much text to send at once ({content.Text.Length:N0} characters).");
            return content;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { throw new ChatException($"{name} is no longer there. It may have been moved or deleted."); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new ChatException($"{name} could not be opened. Another program may be using it."); }
        catch (Exception e) when (e is not ChatException) { throw new ChatException($"{name} could not be read. It may be damaged or protected with a password."); }
    });

    private static FileContent ReadPicture(string path)
    {
        using var stream = File.OpenRead(path);
        var picture = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        return new(null, ScreenshotWindow.Encode(picture, new Rect(0, 0, 1, 1)));
    }

    private static FileContent ReadPdf(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var text = new StringBuilder();
        int pages;
        using (var pdf = UglyToad.PdfPig.PdfDocument.Open(bytes))
        {
            pages = pdf.NumberOfPages;
            foreach (var page in pdf.GetPages())
                text.AppendLine(UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor.ContentOrderTextExtractor.GetText(page)).AppendLine();
        }
        // The text alone is cheaper and works with every AI. A scan has almost none, so the PDF itself is sent.
        if (text.ToString().Count(char.IsLetterOrDigit) >= pages * 20) return new(text.ToString().Trim(), null);
        if (bytes.Length > LargestScan) throw new ChatException("This PDF is a scan, and is too large to send (over 14 MB).");
        return new(null, new FileAttachment(bytes, FileAttachment.Pdf));
    }

    /// <summary>Word and PowerPoint files are zip files of XML, where p is a paragraph and t is text.</summary>
    private static FileContent ReadOffice(string path, Func<string, bool> wanted)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); // also while open in Office
        using var zip = new ZipArchive(stream);
        var text = new StringBuilder();
        foreach (var part in zip.Entries.Where(e => wanted(e.FullName)).OrderBy(e => e.FullName.Length).ThenBy(e => e.FullName, StringComparer.Ordinal))
        {
            if (part.Length > LargestFile) throw new ChatException("This file is too large.");
            using var xml = XmlReader.Create(part.Open(), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
            foreach (var p in XDocument.Load(xml).Descendants().Where(e => e.Name.LocalName == "p"))
            {
                foreach (var e in p.Descendants().Where(e => e.Ancestors().First(a => a.Name.LocalName == "p") == p))
                    text.Append(e.Name.LocalName switch { "t" => e.Value, "tab" when e.Parent!.Name.LocalName == "r" => "\t", "br" => "\n", _ => "" });
                text.AppendLine();
            }
            text.AppendLine();
        }
        return new(text.ToString().Trim(), null);
    }

    private static string ReadText(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (stream.Length > LongestText * 4L) throw new ChatException($"{Path.GetFileName(path)} is too large to send as text.");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        var utf16 = bytes is [0xFF, 0xFE, ..] or [0xFE, 0xFF, ..];
        if (!utf16 && bytes.Contains((byte)0))
            throw new ChatException($"The app cannot read this type of file ({Path.GetExtension(path)}). It reads text, PDF, Word, PowerPoint and pictures.");
        try { return new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, throwOnInvalidBytes: true)).ReadToEnd(); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(bytes); } // older Windows text files
    }
}
