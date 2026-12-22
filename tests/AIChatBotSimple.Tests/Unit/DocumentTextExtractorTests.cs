using System.Text;
using AIChatBotSimple;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using DocumentFormat.OpenXml.Wordprocessing;
using Xunit;
using WRun = DocumentFormat.OpenXml.Wordprocessing.Run;
using WText = DocumentFormat.OpenXml.Wordprocessing.Text;
using XText = DocumentFormat.OpenXml.Spreadsheet.Text;

namespace AIChatBotSimple.Tests.Unit;

[Trait("Category", "Unit")]
public class DocumentTextExtractorTests
{
    static DocumentTextExtractorTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    [Theory]
    [InlineData("a.pdf")]
    [InlineData("a.docx")]
    [InlineData("a.xlsx")]
    [InlineData("a.txt")]
    [InlineData("a.csv")]
    [InlineData("a.md")]
    [InlineData("a.json")]
    [InlineData("a.xml")]
    [InlineData("a.log")]
    [InlineData("a.yml")]
    [InlineData("a.yaml")]
    public void IsSupported_KnownExtensions_ReturnsTrue(string fileName)
    {
        Assert.True(DocumentTextExtractor.IsSupported(fileName, null));
    }

    [Theory]
    [InlineData("a.exe")]
    [InlineData("a.bin")]
    [InlineData("a.png")]
    public void IsSupported_UnknownExtensions_ReturnsFalse(string fileName)
    {
        Assert.False(DocumentTextExtractor.IsSupported(fileName, "application/octet-stream"));
    }

    [Fact]
    public void IsSupported_TextMimeType_ReturnsTrue()
    {
        Assert.True(DocumentTextExtractor.IsSupported(null, "text/plain"));
    }

    [Theory]
    [InlineData("image/jpeg", true)]
    [InlineData("image/png", true)]
    [InlineData("text/plain", false)]
    [InlineData(null, false)]
    public void IsImage_ChecksMimeType(string? mimeType, bool expected)
    {
        Assert.Equal(expected, DocumentTextExtractor.IsImage(mimeType));
    }

    [Fact]
    public void Extract_Utf8Text_ReturnsText()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("Привет, мир!");

        string? text = DocumentTextExtractor.Extract("a.txt", "text/plain", bytes, 1000);

        Assert.Equal("Привет, мир!", text);
    }

    [Fact]
    public void Extract_Windows1251Text_IsDecoded()
    {
        byte[] bytes = Encoding.GetEncoding(1251).GetBytes("Привет из Excel");

        string? text = DocumentTextExtractor.Extract("a.csv", "text/csv", bytes, 1000);

        Assert.Equal("Привет из Excel", text);
    }

    [Fact]
    public void Extract_LongText_IsTruncated()
    {
        byte[] bytes = Encoding.UTF8.GetBytes(new string('a', 30));

        string? text = DocumentTextExtractor.Extract("a.txt", null, bytes, 10);

        Assert.StartsWith(new string('a', 10), text);
        Assert.EndsWith("…[текст сокращён]", text);
    }

    [Fact]
    public void Extract_EmptyDocument_ReturnsMessage()
    {
        string? text = DocumentTextExtractor.Extract("a.txt", null, [], 100);

        Assert.Equal("Документ не содержит текста.", text);
    }

    [Fact]
    public void Extract_UnsupportedFormat_ReturnsNull()
    {
        Assert.Null(DocumentTextExtractor.Extract("a.exe", "application/octet-stream", [1, 2], 100));
    }

    [Fact]
    public void Extract_Docx_ReturnsParagraphText()
    {
        byte[] bytes = CreateDocx("Привет из DOCX");

        string? text = DocumentTextExtractor.Extract("a.docx", null, bytes, 1000);

        Assert.Equal("Привет из DOCX", text);
    }

    [Fact]
    public void Extract_Xlsx_ReturnsCellValues()
    {
        byte[] bytes = CreateXlsx();

        string? text = DocumentTextExtractor.Extract("a.xlsx", null, bytes, 1000);

        Assert.Contains("Лист 1:", text);
        Assert.Contains("42", text);
        Assert.Contains("Текст", text);
    }

    [Fact]
    public void Extract_Pdf_ReturnsPageText()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Assets", "sample.pdf");
        byte[] bytes = File.ReadAllBytes(path);

        string? text = DocumentTextExtractor.Extract("sample.pdf", "application/pdf", bytes, 1000);

        Assert.Contains("Hello PDF", text);
    }

    [Fact]
    public void Extract_BrokenPdf_ReturnsNull()
    {
        Assert.Null(DocumentTextExtractor.Extract("a.pdf", null, [1, 2, 3], 100));
    }

    private static byte[] CreateDocx(string value)
    {
        using var stream = new MemoryStream();

        using (WordprocessingDocument document =
            WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            MainDocumentPart main = document.AddMainDocumentPart();
            main.Document = new Document(new Body(
                new Paragraph(new WRun(new WText(value)))));
        }

        return stream.ToArray();
    }

    private static byte[] CreateXlsx()
    {
        using var stream = new MemoryStream();

        using (SpreadsheetDocument document =
            SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook))
        {
            WorkbookPart workbook = document.AddWorkbookPart();
            workbook.Workbook = new Workbook();

            WorksheetPart worksheet = workbook.AddNewPart<WorksheetPart>();

            var row = new Row();
            row.Append(new Cell
            {
                CellValue = new CellValue("42"),
                DataType = CellValues.Number
            });
            row.Append(new Cell
            {
                CellValue = new CellValue("Текст"),
                DataType = CellValues.InlineString,
                InlineString = new InlineString(new XText("Текст"))
            });

            worksheet.Worksheet = new Worksheet(new SheetData(row));
        }

        return stream.ToArray();
    }
}
