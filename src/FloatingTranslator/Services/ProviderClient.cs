using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using FloatingTranslator.Platform;

namespace FloatingTranslator.Services;

public sealed class ProviderClient(HttpClient http)
{
    public static Uri Endpoint(string? baseUrl, string suffix = "", string query = "")
    {
        if (!Uri.TryCreate(baseUrl?.Trim(), UriKind.Absolute, out var address) ||
            (address.Scheme != "https" && !(address.Scheme == "http" && address.IsLoopback)) ||
            address.UserInfo.Length != 0 || address.Fragment.Length != 0 || address.Query.Length != 0)
            throw new OperationError(UiText.Get("HttpsRequired"));

        return new UriBuilder(address)
        {
            Path = address.AbsolutePath.TrimEnd('/') + suffix,
            Query = query
        }.Uri;
    }

    public static string Key(ProviderOptions options, Uri address, bool localOptional = false, string? missingMessage = null)
    {
        string key;
        try { key = Dpapi.Unprotect(options.EncryptedKey); }
        catch (Exception exception) when (exception is CryptographicException or FormatException)
        {
            throw new OperationError(UiText.Get("UnreadableKey"));
        }

        if (key.Length == 0 && !(localOptional && address.IsLoopback))
            throw new OperationError(missingMessage ?? UiText.Get("MissingTranslationKey"));
        return key;
    }

    public static string Model(ProviderOptions options) =>
        !string.IsNullOrWhiteSpace(options.Model) ? options.Model.Trim()
            : throw new OperationError(UiText.Get("MissingModel"));

    public static HttpRequestMessage Json(Uri address, object payload) =>
        new(HttpMethod.Post, address) { Content = JsonContent.Create(payload) };

    public static void Bearer(HttpRequestMessage request, string key)
    {
        if (key.Length != 0)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
    }

    public async Task<JsonDocument> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            using var response = await http.SendAsync(request, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var seconds = response.Headers.RetryAfter?.Delta?.TotalSeconds;
                var date = response.Headers.RetryAfter?.Date;
                if (seconds is null && date is not null)
                    seconds = (date.Value - DateTimeOffset.UtcNow).TotalSeconds;
                throw new OperationError(response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                        UiText.Format("AccessDenied", (int)response.StatusCode),
                    HttpStatusCode.TooManyRequests when seconds is > 0 =>
                        UiText.Format("RetryAfter", Math.Ceiling(seconds.Value)),
                    HttpStatusCode.TooManyRequests => UiText.Get("RateLimited"),
                    HttpStatusCode.BadRequest or HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity =>
                        UiText.Format("RequestRejected", (int)response.StatusCode),
                    HttpStatusCode.ServiceUnavailable => UiText.Get("ServiceUnavailable"),
                    _ => UiText.Format("HttpError", (int)response.StatusCode)
                }, response.StatusCode);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            return await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new OperationError(UiText.Get("ProviderTimeout"));
        }
        catch (HttpRequestException)
        {
            throw new OperationError(UiText.Get("ProviderNetworkError"));
        }
        catch (JsonException)
        {
            throw InvalidResponse();
        }
    }

    public static T Read<T>(JsonDocument data, Func<JsonElement, T> parse)
    {
        try { return parse(data.RootElement); }
        catch (Exception exception) when (exception is KeyNotFoundException or InvalidOperationException
            or IndexOutOfRangeException or ArgumentOutOfRangeException or JsonException)
        {
            throw InvalidResponse();
        }
    }

    private static OperationError InvalidResponse() => new(UiText.Get("ProviderResponseError"));
}
