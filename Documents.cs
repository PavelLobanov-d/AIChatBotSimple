using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using DocumentFormat.OpenXml.Wordprocessing;
using UglyToad.PdfPig;

namespace AIChatBotSimple;

/// <summary>
/// Извлечение текста из документов, присланных в Telegram.
/// </summary>
public static class DocumentTextExtractor
{
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".csv", ".md", ".json", ".xml", ".log", ".yml", ".yaml"
    };

    static DocumentTextExtractor()
    {
        // windows-1251 нужна для CSV и TXT из Excel
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static bool IsImage(string? mimeType) =>
        mimeType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true;

    public static bool IsSupported(string? fileName, string? mimeType) =>
        ResolveKind(fileName, mimeType) is not null;

    public static string? Extract(string fileName, string? mimeType, byte[] bytes, int maxChars)
    {
        string? kind = ResolveKind(fileName, mimeType);

        try
        {
            string? text = kind switch
            {
                "pdf" => FromPdf(bytes),
                "docx" => FromDocx(bytes),
                "xlsx" => FromXlsx(bytes),
                "text" => DecodeText(bytes),
                _ => null
            };

            if (text is null)
                return null;

            text = text.Replace("\r\n", "\n").Trim();

            if (text.Length == 0)
                return "Документ не содержит текста.";

            if (text.Length > maxChars)
                text = text[..maxChars] + "\n…[текст сокращён]";

            return text;
        }
        catch (Exception ex)
        {
            Log.Write($"[DOCUMENT ERROR] {fileName}: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    private static string? ResolveKind(string? fileName, string? mimeType)
    {
        string extension = Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant();

        if (extension is ".pdf" or ".docx" or ".xlsx")
            return extension[1..];

        if (TextExtensions.Contains(extension))
            return "text";

        return mimeType switch
        {
            "application/pdf" => "pdf",
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document" => "docx",
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" => "xlsx",
            _ when mimeType?.StartsWith("text/", StringComparison.OrdinalIgnoreCase) == true => "text",
            _ => null
        };
    }

    private static string FromPdf(byte[] bytes)
    {
        using PdfDocument document = PdfDocument.Open(bytes);

        var text = new StringBuilder();

        foreach (var page in document.GetPages())
        {
            text.AppendLine(page.Text);
        }

        return text.ToString();
    }

    private static string FromDocx(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        using WordprocessingDocument document = WordprocessingDocument.Open(stream, false);

        var body = document.MainDocumentPart?.Document?.Body;

        return body is null
            ? string.Empty
            : string.Join("\n", body.Descendants<Paragraph>().Select(paragraph => paragraph.InnerText));
    }

    private static string FromXlsx(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        using SpreadsheetDocument document = SpreadsheetDocument.Open(stream, false);

        WorkbookPart? workbook = document.WorkbookPart;

        if (workbook is null)
            return string.Empty;

        List<string> shared = workbook.SharedStringTablePart?.SharedStringTable?
            .Elements<SharedStringItem>()
            .Select(item => item.InnerText)
            .ToList() ?? new List<string>();

        var text = new StringBuilder();
        int sheetNumber = 0;

        foreach (WorksheetPart sheet in workbook.WorksheetParts)
        {
            if (sheet.Worksheet is null)
                continue;

            sheetNumber++;
            text.AppendLine($"Лист {sheetNumber}:");

            foreach (Row row in sheet.Worksheet.Descendants<Row>())
            {
                var values = row.Elements<Cell>().Select(cell => CellText(cell, shared));
                text.AppendLine(string.Join("\t", values));
            }
        }

        return text.ToString();
    }

    private static string CellText(Cell cell, List<string> shared)
    {
        string? value = cell.CellValue?.Text;

        if (cell.DataType?.Value == CellValues.SharedString &&
            int.TryParse(value, out int index) &&
            index >= 0 && index < shared.Count)
        {
            return shared[index];
        }

        return value ?? cell.InlineString?.InnerText ?? string.Empty;
    }

    private static string DecodeText(byte[] bytes)
    {
        try
        {
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding(1251).GetString(bytes);
        }
    }
}
