using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using ExcelDataReader;
using Microsoft.AspNetCore.Http;
using QualiTrack.Controllers;
using Xunit.Abstractions;

namespace QualiTrack.Tests;

[Collection("Performance benchmarks")]
public class SpcImportPerformanceTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(10)]
    [InlineData(1000)]
    [InlineData(10000)]
    public void ExcelImport_MatchesDataSetAndMeasuresResources(int rowCount)
    {
        var workbook = CreateWorkbook(rowCount);
        var file = FormFile(workbook);
        var expected = ParseWithDataSet(file);
        var actual = ParseCurrent(file);
        Assert.Equal(expected, actual);
        Assert.Equal(rowCount, actual.Count);

        for (var i = 0; i < 3; i++)
        {
            ParseWithDataSet(file);
            ParseCurrent(file);
        }

        var baseline = Measure(() => ParseWithDataSet(file));
        var current = Measure(() => ParseCurrent(file));
        output.WriteLine($"SPC rows={rowCount} workbookBytes={workbook.Length} baselineMs={baseline.ElapsedMs:F2} baselineAllocatedBytes={baseline.AllocatedBytes} currentMs={current.ElapsedMs:F2} currentAllocatedBytes={current.AllocatedBytes}");
    }

    [Fact]
    public void ExcelImport_PreservesHeaderFallbackAndEmptyCells()
    {
        var file = FormFile(CreateWorkbook(3, valueHeader: "Other", mixedRows: true));
        Assert.Equal(ParseWithDataSet(file), ParseCurrent(file));
        Assert.Equal(new[] { 0.25, 2.25 }, ParseCurrent(file));
    }

    [Fact]
    public void ExcelImport_PreservesMixedValuesAndNoNumericDataError()
    {
        var mixed = FormFile(CreateWorkbook(6, mixedRows: true));
        Assert.Equal(ParseWithDataSet(mixed), ParseCurrent(mixed));
        Assert.Equal(new[] { 0.25, 2.25, 3.25, 4.25 }, ParseCurrent(mixed));

        var empty = FormFile(CreateWorkbook(0));
        Assert.Equal(Record.Exception(() => ParseWithDataSet(empty))?.Message,
            Record.Exception(() => ParseCurrent(empty))?.Message);
    }

    [Fact]
    public void LegacyXlsImport_MatchesDataSet()
    {
        var file = FormFile(LegacyWorkbook());
        Assert.Equal(new[] { 1.25, 2.25, 3.25 }, ParseWithDataSet(file));
        Assert.Equal(ParseWithDataSet(file), ParseCurrent(file));
    }

    [Fact]
    public void ExcelImport_PreservesDateCellConversion()
    {
        var file = FormFile(CreateWorkbook(7, mixedRows: true, dateRow: true));
        Assert.Equal(ParseWithDataSet(file), ParseCurrent(file));
        Assert.Equal(new[] { 0.25, 2.25, 3.25, 4.25 }, ParseCurrent(file));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Label")]
    [InlineData("Column0")]
    [InlineData(" value ")]
    [InlineData("VALUE")]
    public void ExcelImport_PreservesHeaderVariants(string header)
    {
        var file = FormFile(CreateWorkbook(5, valueHeader: header));
        Assert.Equal(ParseWithDataSet(file), ParseCurrent(file));
    }

    [Fact]
    public void ExcelImport_PreservesFirstWorksheetSelection()
    {
        using var stream = new MemoryStream();

        stream.Write(CreateWorkbook(5));
        stream.Position = 0;

        using (var zip = new ZipArchive(
            stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            string Read(string path)
            {
                using var reader = new StreamReader(
                    zip.GetEntry(path)!.Open());
                return reader.ReadToEnd();
            }

            void Write(string path, string content)
            {
                zip.GetEntry(path)?.Delete();
                using var writer = new StreamWriter(
                    zip.CreateEntry(path).Open());
                writer.Write(content);
            }

            var workbook = Read("xl/workbook.xml");
            Write("xl/workbook.xml", workbook.Replace(
                "</sheets>",
                "<sheet name=\"Second\" sheetId=\"2\" r:id=\"rId3\"/></sheets>"));

            var rels = Read("xl/_rels/workbook.xml.rels");
            Write("xl/_rels/workbook.xml.rels", rels.Replace(
                "</Relationships>",
                "<Relationship Id=\"rId3\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet2.xml\"/></Relationships>"));

            var types = Read("[Content_Types].xml");
            Write("[Content_Types].xml", types.Replace(
                "</Types>",
                "<Override PartName=\"/xl/worksheets/sheet2.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/></Types>"));

            Write("xl/worksheets/sheet2.xml",
                Read("xl/worksheets/sheet1.xml")
                    .Replace("0.25", "999.25"));
        }

        var file = FormFile(stream.ToArray());
        Assert.Equal(ParseWithDataSet(file), ParseCurrent(file));
        Assert.Equal(5, ParseCurrent(file).Count);
        Assert.Equal(0.25, ParseCurrent(file)[0]);
    }

    internal static byte[] LegacyWorkbook()
    {
        using var resource = typeof(SpcImportPerformanceTests).Assembly.GetManifestResourceStream(
            "QualiTrack.Tests.Fixtures.spc-values.xls")!;
        using var output = new MemoryStream();
        resource.CopyTo(output);
        return output.ToArray();
    }

    private static (double ElapsedMs, long AllocatedBytes) Measure(Func<List<double>> action)
    {
        var elapsed = new List<double>();
        var allocated = new List<long>();
        for (var i = 0; i < 7; i++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            var timer = Stopwatch.StartNew();
            action();
            timer.Stop();
            elapsed.Add(timer.Elapsed.TotalMilliseconds);
            allocated.Add(GC.GetAllocatedBytesForCurrentThread() - before);
        }
        elapsed.Sort();
        allocated.Sort();
        return (elapsed[3], allocated[3]);
    }

    private static List<double> ParseCurrent(IFormFile file)
    {
        var method = typeof(SpcController).GetMethod("ParseExcel", BindingFlags.NonPublic | BindingFlags.Static)!;
        try { return (List<double>)method.Invoke(null, [file])!; }
        catch (TargetInvocationException ex) { throw ex.InnerException!; }
    }

    private static List<double> ParseWithDataSet(IFormFile file)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var stream = file.OpenReadStream();
        using var reader = ExcelReaderFactory.CreateReader(stream);
        var dataSet = reader.AsDataSet(new ExcelDataSetConfiguration
        {
            ConfigureDataTable = _ => new ExcelDataTableConfiguration { UseHeaderRow = true }
        });
        if (dataSet.Tables.Count == 0) throw new Exception("File Excel kosong");
        var table = dataSet.Tables[0];
        var valueCol = table.Columns.Cast<System.Data.DataColumn>().FirstOrDefault(c =>
            c.ColumnName.Trim().Equals("Value", StringComparison.OrdinalIgnoreCase));
        var colIndex = valueCol?.Ordinal ?? table.Columns.Count - 1;
        var data = new List<double>();
        foreach (System.Data.DataRow row in table.Rows)
        {
            var cell = row[colIndex];
            if (cell == null || cell == DBNull.Value) continue;
            if (cell is double d) data.Add(d);
            else if (double.TryParse(cell.ToString(), System.Globalization.NumberStyles.Float,
                         System.Globalization.CultureInfo.InvariantCulture, out var value)) data.Add(value);
        }
        if (data.Count == 0) throw new Exception("Tidak ada data numerik ditemukan di kolom pertama");
        return data;
    }

    private static IFormFile FormFile(byte[] bytes)
    {
        var stream = new MemoryStream(bytes);
        return new FormFile(stream, 0, bytes.Length, "file", "fixture.xlsx");
    }

    internal static byte[] CreateWorkbook(int rowCount, string valueHeader = "Value", bool mixedRows = false, bool dateRow = false)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/><Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/><Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/></Types>");
            Add("_rels/.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
            Add("xl/workbook.xml", "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"Data\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
            Add("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/><Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/></Relationships>");
            Add("xl/styles.xml", "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><cellXfs count=\"2\"><xf numFmtId=\"0\"/><xf numFmtId=\"14\" applyNumberFormat=\"1\"/></cellXfs></styleSheet>");
            var sheet = zip.CreateEntry("xl/worksheets/sheet1.xml");
            using var writer = new StreamWriter(sheet.Open(), Encoding.UTF8);
            writer.Write("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData><row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>Label</t></is></c><c r=\"B1\" t=\"inlineStr\"><is><t>");
            writer.Write(valueHeader);
            writer.Write("</t></is></c></row>");
            for (var i = 0; i < rowCount; i++)
            {
                var row = i + 2;
                writer.Write($"<row r=\"{row}\"><c r=\"A{row}\" t=\"inlineStr\"><is><t>item</t></is></c>");
                if (!mixedRows || i != 1)
                {
                    if (dateRow && i == 6)
                        writer.Write($"<c r=\"B{row}\" s=\"1\"><v>45000</v></c>");
                    else if (mixedRows && i == 5)
                        writer.Write($"<c r=\"B{row}\" t=\"inlineStr\"><is><t>invalid</t></is></c>");
                    else if (mixedRows && i == 3)
                        writer.Write($"<c r=\"B{row}\" t=\"inlineStr\"><is><t>3.25</t></is></c>");
                    else
                        writer.Write($"<c r=\"B{row}\"><v>{i}.25</v></c>");
                }
                writer.Write("</row>");
            }
            writer.Write("</sheetData></worksheet>");

            void Add(string path, string content)
            {
                using var entryWriter = new StreamWriter(zip.CreateEntry(path).Open(), Encoding.UTF8);
                entryWriter.Write(content);
            }
        }
        return output.ToArray();
    }
}
