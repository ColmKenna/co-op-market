using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Bob borrows Alice's ladder until 10 July, and something goes wrong with it.</summary>
public abstract class BorrowedLadderTests(SqlServerFixture sqlServer, Action<IServiceCollection>? configureServices = null)
    : LadderTests(sqlServer, configureServices)
{
    protected Guid ClaimId { get; } = Guid.NewGuid();

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await AskAsync(Bob);
        await AnswerAsync(Alice, accept: true);
    }

    protected static byte[] Photo()
    {
        using var bitmap = new SKBitmap(20, 10);
        using SKData photo = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return photo.ToArray();
    }

    protected static MultipartFormDataContent Form(string text, byte[][]? photos)
    {
        var form = new MultipartFormDataContent { { new StringContent(text), "text" } };
        foreach (byte[] photo in photos ?? [])
            form.Add(new ByteArrayContent(photo), "photos", "photo.png");
        return form;
    }

    protected async Task<HttpResponseMessage> TryRaiseAsync(
        string kind = "Damaged", Guid? id = null, HttpClient? client = null, byte[][]? photos = null, string text = " A rung broke ",
        string wanted = " Mend it ")
    {
        using MultipartFormDataContent form = Form(text, photos);
        form.Add(new StringContent(kind), "kind");
        form.Add(new StringContent(wanted), "wanted");
        return await (client ?? Alice).PutAsync($"/api/v1/exchanges/{RequestId}/claims/{id ?? ClaimId}", form);
    }

    protected Task<HttpStatusCode> RaiseAsync(
        string kind = "Damaged", Guid? id = null, HttpClient? client = null, byte[][]? photos = null) =>
        StatusOfAsync(TryRaiseAsync(kind, id, client, photos));

    protected async Task<HttpResponseMessage> TryDisputeAsync(HttpClient client, string text = "It was cracked before", byte[][]? photos = null)
    {
        using MultipartFormDataContent form = Form(text, photos);
        return await client.PutAsync($"/api/v1/claims/{ClaimId}/statements/{Guid.NewGuid()}", form);
    }

    protected Task<HttpStatusCode> DisputeAsync(HttpClient client, byte[][]? photos = null) =>
        StatusOfAsync(TryDisputeAsync(client, photos: photos));

    protected Task<HttpStatusCode> AskForAsync(HttpClient client, string wanted) =>
        StatusOfAsync(client.PutAsJsonAsync($"/api/v1/claims/{ClaimId}/wanted", new { wanted }));

    protected Task<HttpStatusCode> AcceptAsync(HttpClient client, Guid wantedId) =>
        StatusOfAsync(client.PostAsJsonAsync($"/api/v1/claims/{ClaimId}/acceptance", new { wantedId }));

    protected Task<HttpStatusCode> WithdrawAsync(HttpClient client) =>
        StatusOfAsync(client.PostAsync($"/api/v1/claims/{ClaimId}/withdrawal", null));

    protected Task<HttpStatusCode> GiveUpAsync(HttpClient client) =>
        StatusOfAsync(client.PostAsync($"/api/v1/exchanges/{RequestId}/giving-up", null));

    protected Task<HttpStatusCode> ReviewAsync(HttpClient client, string comment) =>
        StatusOfAsync(client.PutAsJsonAsync($"/api/v1/exchanges/{RequestId}/review", new { rating = 3, comment }));

    protected Task<JsonElement> ClaimAsync(HttpClient client) => client.GetFromJsonAsync<JsonElement>($"/api/v1/claims/{ClaimId}");

    protected async Task<Guid> WantedIdAsync() => (await ClaimAsync(Bob)).GetProperty("wantedId").GetGuid();

    protected async Task<string[]> PossibleAsync(HttpClient client) =>
        [.. (await ExchangeAsync(client)).GetProperty("possibleClaims").EnumerateArray().Select(kind => kind.GetString()!)];

    protected static string StatusOf(JsonElement claim) => claim.GetProperty("status").GetString()!;
}
