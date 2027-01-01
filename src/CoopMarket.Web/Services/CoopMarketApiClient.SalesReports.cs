using System.Net;
using Polly;

namespace CoopMarket.Web.Services;

public sealed partial class CoopMarketApiClient
{
    public Task<ApiResult<SalesTeamReportDto>> GetSalesTeamReportAsync(
        DateOnly? from, DateOnly? to, CancellationToken cancellationToken)
    {
        string path = BuildReportPath("/api/v1/commerce/reports/sales-team", from, to);
        return SendAsync<SalesTeamReportDto>(token => httpClient.GetAsync(path, token), cancellationToken);
    }

    public Task<ApiResult<SalespersonDrillDownDto>> GetSalespersonReportAsync(
        Guid salespersonId, DateOnly? from, DateOnly? to, CancellationToken cancellationToken)
    {
        string path = BuildReportPath($"/api/v1/commerce/reports/sales-team/{salespersonId}", from, to);
        return SendAsync<SalespersonDrillDownDto>(token => httpClient.GetAsync(path, token), cancellationToken);
    }

    public Task<ApiResult<string>> AddCoachingNoteAsync(
        Guid salespersonId, string note, CancellationToken cancellationToken) =>
        PostJsonRawAsync($"/api/v1/commerce/reports/sales-team/{salespersonId}/coaching-notes", new AddCoachingNoteInput(note), cancellationToken);

    public async Task<ApiResult<byte[]>> ExportSalesTeamReportCsvAsync(
        DateOnly? from, DateOnly? to, CancellationToken cancellationToken)
    {
        string path = BuildReportPath("/api/v1/commerce/reports/sales-team/export", from, to);
        try
        {
            using HttpResponseMessage response = await httpClient.GetAsync(path, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return new ApiResult<byte[]>(response.StatusCode, null);
            byte[] bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            return new ApiResult<byte[]>(HttpStatusCode.OK, bytes);
        }
        catch (Exception error) when (error is HttpRequestException or ExecutionRejectedException)
        {
            return new ApiResult<byte[]>(null, null);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ApiResult<byte[]>(null, null);
        }
    }

    public Task<ApiResult<OutOfTerritoryReportDto>> GetOutOfTerritoryReportAsync(
        DateOnly? from, DateOnly? to, CancellationToken cancellationToken)
    {
        string path = BuildReportPath("/api/v1/commerce/reports/out-of-territory", from, to);
        return SendAsync<OutOfTerritoryReportDto>(token => httpClient.GetAsync(path, token), cancellationToken);
    }

    public async Task<ApiResult<byte[]>> ExportOutOfTerritoryCsvAsync(
        DateOnly? from, DateOnly? to, CancellationToken cancellationToken)
    {
        string path = BuildReportPath("/api/v1/commerce/reports/out-of-territory/export", from, to);
        try
        {
            using HttpResponseMessage response = await httpClient.GetAsync(path, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return new ApiResult<byte[]>(response.StatusCode, null);
            byte[] bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            return new ApiResult<byte[]>(HttpStatusCode.OK, bytes);
        }
        catch (Exception error) when (error is HttpRequestException or ExecutionRejectedException)
        {
            return new ApiResult<byte[]>(null, null);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ApiResult<byte[]>(null, null);
        }
    }

    private static string BuildReportPath(string basePath, DateOnly? from, DateOnly? to)
    {
        var query = new List<string>(2);
        if (from is { } f)
            query.Add($"from={f:yyyy-MM-dd}");
        if (to is { } t)
            query.Add($"to={t:yyyy-MM-dd}");
        return query.Count == 0 ? basePath : $"{basePath}?{string.Join('&', query)}";
    }
}
