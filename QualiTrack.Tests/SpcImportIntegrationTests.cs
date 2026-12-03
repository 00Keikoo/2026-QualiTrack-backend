using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace QualiTrack.Tests;

[Collection("Performance benchmarks")]
public class SpcImportIntegrationTests : BaseIntegrationTest
{
    [Fact]
    public async Task Analyze_PreservesResponseCalculationsAndPersistedValues()
    {
        AuthenticateAs(TestAuthHelper.GenerateAdminToken(Factory.TestAdminId));
        using var form = BuildForm(SpcImportPerformanceTests.CreateWorkbook(6, mixedRows: true));
        using var response = await Client.PostAsync("/api/spc/analyze", form);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var result = json.RootElement;
        var expectedData = new[] { 0.25, 2.25, 3.25, 4.25 };
        Assert.Equal(expectedData, result.GetProperty("data").EnumerateArray().Select(x => x.GetDouble()));
        Assert.Equal(expectedData.Length, result.GetProperty("dataCount").GetInt32());
        Assert.Equal("Fixture", result.GetProperty("parameterName").GetString());

        var mean = expectedData.Average();
        var stdDev = Math.Sqrt(expectedData.Sum(x => Math.Pow(x - mean, 2)) / (expectedData.Length - 1));
        var expectedCpk = Math.Min((10 - mean) / (3 * stdDev), (mean - 0) / (3 * stdDev));
        Assert.Equal(Math.Round(mean, 4), result.GetProperty("mean").GetDouble());
        Assert.Equal(Math.Round(stdDev, 4), result.GetProperty("standardDeviation").GetDouble());
        Assert.Equal(Math.Round(expectedCpk, 4), result.GetProperty("cpk").GetDouble());

        var id = result.GetProperty("id").GetGuid();
        DbContext.ChangeTracker.Clear();
        var persisted = await DbContext.SpcAnalyses.SingleAsync(x => x.Id == id);
        Assert.Equal(expectedData, persisted.DataPoints);
        Assert.Equal(result.GetProperty("mean").GetDouble(), persisted.Mean);
        Assert.Equal(result.GetProperty("standardDeviation").GetDouble(), persisted.StandardDeviation);
        Assert.Equal(result.GetProperty("cpk").GetDouble(), persisted.Cpk);
    }

    [Fact]
    public async Task Analyze_EmptyWorkbookKeepsErrorAndDoesNotWrite()
    {
        AuthenticateAs(TestAuthHelper.GenerateAdminToken(Factory.TestAdminId));
        using var form = BuildForm(SpcImportPerformanceTests.CreateWorkbook(0));
        using var response = await Client.PostAsync("/api/spc/analyze", form);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Gagal membaca file Excel: Tidak ada data numerik ditemukan di kolom pertama",
            json.RootElement.GetProperty("message").GetString());
        Assert.Equal(0, await DbContext.SpcAnalyses.CountAsync());
    }

    [Fact]
    public async Task Analyze_LegacyXlsWorkbookPreservesSupportedFormat()
    {
        AuthenticateAs(TestAuthHelper.GenerateAdminToken(Factory.TestAdminId));
        using var form = BuildForm(SpcImportPerformanceTests.LegacyWorkbook(), "fixture.xls");
        using var response = await Client.PostAsync("/api/spc/analyze", form);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(new[] { 1.25, 2.25, 3.25 },
            json.RootElement.GetProperty("data").EnumerateArray().Select(x => x.GetDouble()));
    }

    private static MultipartFormDataContent BuildForm(byte[] workbook, string fileName = "fixture.xlsx")
    {
        var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(workbook), "file", fileName);
        form.Add(new StringContent("0"), "lsl");
        form.Add(new StringContent("10"), "usl");
        form.Add(new StringContent("Fixture"), "productName");
        return form;
    }
}
