using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace EquinoxCompanion;

internal sealed record ShoppingExchange(ShoppingReply? Reply, string Error = "");

public sealed partial class CompanionSync
{
    internal async Task<ShoppingExchange> ShareShoppingLists(string key, ShoppingRequest batch)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post,
                "https://equinoxjournal.pages.dev/api/companion/shopping-lists");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            AddInstallationHeader(request);
            request.Content = JsonContent.Create(batch, options: Json);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return new(null, response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => "Check the Journal pairing key",
                HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed =>
                    "Shopping lists need Journal 7.11.346 or later",
                HttpStatusCode.Conflict => "Lists changed during sync. Retrying",
                _ => $"Shopping sync paused (HTTP {(int)response.StatusCode})"
            });
            var body = await ReadProfileBody(response, 8_000_000, cancel.Token).ConfigureAwait(false);
            return new(JsonSerializer.Deserialize<ShoppingReply>(body, Json));
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or
                                        IOException or ProfileReadException or ObjectDisposedException)
        {
            return new(null, ProfileFailure("Shopping sync", ex));
        }
    }
}
