using System.Net.Http.Headers;
using System.Text;

namespace BlueTrack.Api.Notifications.Webhooks;

/// <summary>D-432: one webhook POST, behind an interface so tests can see what would be posted.</summary>
public interface IWebhookPoster
{
    /// <summary>Posts the JSON body; throws <see cref="WebhookPostException"/> when it isn't accepted (any status but 2xx).</summary>
    Task PostAsync(Uri url, string json, CancellationToken cancellationToken = default);
}

/// <summary>Why a post failed, worded so it never contains the URL (which carries the webhook's key).</summary>
public sealed class WebhookPostException(string message, Exception? inner = null) : Exception(message, inner);

public sealed class HttpWebhookPoster(IHttpClientFactory httpClientFactory) : IWebhookPoster
{
    public const string HttpClientName = "NotificationWebhooks";

    public async Task PostAsync(Uri url, string json, CancellationToken cancellationToken = default)
    {
        var client = httpClientFactory.CreateClient(HttpClientName);
        using var content = new StringContent(json, Encoding.UTF8);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        HttpResponseMessage response;
        try
        {
            response = await client.PostAsync(url, content, cancellationToken);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new WebhookPostException("The webhook didn't answer within 15 seconds.", ex);
        }
        catch (HttpRequestException ex)
        {
            // The message names the host at most (e.g. "No such host is known. (hooks.example.com:443)"), never the path.
            throw new WebhookPostException($"Couldn't reach the webhook's server: {ex.Message}", ex);
        }

        using (response)
        {
            if (response.IsSuccessStatusCode) return;
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            body = new string(body.Take(200).Where(c => !char.IsControl(c)).ToArray()).Trim();
            throw new WebhookPostException($"The webhook answered HTTP {(int)response.StatusCode}{(body.Length > 0 ? $": {body}" : "")}.");
        }
    }
}
