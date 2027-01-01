using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace EquinoxCompanion;

public sealed partial class CompanionSync
{
    internal async Task<LibraryResult> ExchangePlans(string pairing, LibraryRequest batch)
    {
        const string upgrade = "Shared plans need Journal 7.11.349 or later.";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post,
                "https://equinoxjournal.pages.dev/api/companion/plan-library");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", pairing);
            AddInstallationHeader(request);
            request.Content = JsonContent.Create(batch, options: Json);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return new(null, response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => "Check the Journal pairing key.",
                HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed => upgrade,
                HttpStatusCode.Conflict => "This version changed. Refreshing shared lists.",
                HttpStatusCode.UnprocessableEntity => "Shared storage is full. Remove unused lists first.",
                HttpStatusCode.RequestEntityTooLarge => "This saved list is too large to share.",
                _ => $"Shared lists paused (HTTP {(int)response.StatusCode})."
            }, response.StatusCode == HttpStatusCode.Conflict);
            var body = await ReadProfileBody(response, 6_000_000, cancel.Token).ConfigureAwait(false);
            var result = JsonSerializer.Deserialize<LibraryReply>(body, Json);
            return result != null && PlanLibrary.Valid(batch,result)
                ? new(result) : new(null, "Could not verify the shared library response.");
        }
        catch (JsonException) { return new(null, upgrade); }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or
                                        IOException or ProfileReadException or ObjectDisposedException)
        {
            return new(null, ProfileFailure("Shared plans",ex));
        }
    }
}
