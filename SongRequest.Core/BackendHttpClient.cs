using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace SongRequestDesktopV2Rewrite;

/// <summary>
/// Builds HTTP clients for the **SongRequest backend** so that every request
/// carries the same identifying <c>User-Agent</c>
/// (<c>SongRequest Desktop v&lt;version&gt; (&lt;platform&gt;)</c>) and the configured bearer token.
///
/// The backend uses the User-Agent to tell which app/version/platform is talking
/// to it, so it must be present on every backend call (the WPF app set it; this
/// keeps the Photino/interop paths consistent with it).
/// </summary>
internal static class BackendHttpClient
{
    /// <summary>The identifying User-Agent sent with every backend request.</summary>
    public static string UserAgent => $"SongRequest Desktop v{AppInfo.version} ({Platform})";

    /// <summary>Runtime identifier-style platform string, e.g. <c>linux-x64</c>.</summary>
    private static string Platform
    {
        get
        {
            var rid = RuntimeInformation.RuntimeIdentifier;
            return string.IsNullOrWhiteSpace(rid) ? RuntimeInformation.OSDescription : rid;
        }
    }

    /// <summary>Applies the identifying User-Agent to an existing client (best effort).</summary>
    public static void ApplyUserAgent(HttpClient client)
    {
        if (client == null) return;
        try
        {
            client.DefaultRequestHeaders.UserAgent.Clear();
            client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        }
        catch
        {
            // A malformed version must never break backend requests.
        }
    }

    /// <summary>Applies the identifying User-Agent and the configured bearer token.</summary>
    public static void ApplyHeaders(HttpClient client, Config? config)
    {
        ApplyUserAgent(client);

        if (string.IsNullOrWhiteSpace(config?.BearerToken)) return;
        try
        {
            client.DefaultRequestHeaders.Remove("Authorization");
            client.DefaultRequestHeaders.Add("Authorization", config!.BearerToken);
        }
        catch
        {
            // Header already present in an incompatible form; keep going.
        }
    }

    /// <summary>
    /// Shared connection pool. Creating a fresh <see cref="HttpClient"/> (and
    /// handler) for every request exhausted sockets/TIME_WAIT entries after
    /// enough polling cycles and made later requests fail with connection
    /// errors. Handlers are shared; each client wrapper carries its own headers
    /// and timeout and is safe to dispose.
    /// </summary>
    private static readonly SocketsHttpHandler SharedHandler = new()
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(3),
        PooledConnectionIdleTimeout = TimeSpan.FromMinutes(1),
        ConnectTimeout = TimeSpan.FromSeconds(8),
        AutomaticDecompression = DecompressionMethods.All,
    };

    /// <summary>Creates a client for the backend with the identifying User-Agent.</summary>
    /// <param name="config">Supplies the optional bearer token.</param>
    /// <param name="timeout">Optional request timeout.</param>
    public static HttpClient Create(Config? config, TimeSpan? timeout = null)
    {
        var client = new HttpClient(SharedHandler, disposeHandler: false);
        if (timeout is { } value) client.Timeout = value;
        ApplyHeaders(client, config);
        return client;
    }

    /// <summary>Creates a pooled wrapper client for one backend call or fetch cycle.</summary>
    public static HttpClient CreateShared(Config? config, TimeSpan? timeout = null)
        => Create(config, timeout);

    private static readonly TimeSpan[] RetryDelays =
    {
        TimeSpan.FromMilliseconds(150),
        TimeSpan.FromMilliseconds(400),
    };

    private static bool IsTransientStatus(HttpStatusCode status)
    {
        var code = (int)status;
        return code == 408 || code == 425 || code == 429 || code >= 500;
    }

    private static bool IsTransientException(Exception ex, CancellationToken callerToken)
    {
        if (callerToken.IsCancellationRequested) return false;
        return ex is HttpRequestException or IOException or TimeoutException ||
               ex is TaskCanceledException or OperationCanceledException;
    }

    /// <summary>
    /// Sends a backend request with a bounded per-attempt timeout and retries
    /// transient network/timeout/5xx failures with exponential backoff. Returns
    /// the response body on success; throws the last error (wrapped with the
    /// usual <c>Request failed:</c> prefix by callers) after the final attempt.
    /// </summary>
    public static async Task<string> SendStringWithRetryAsync(
        HttpClient client,
        Func<HttpRequestMessage> requestFactory,
        TimeSpan attemptTimeout,
        int maxAttempts = 3,
        CancellationToken cancellationToken = default)
    {
        if (attemptTimeout <= TimeSpan.Zero) attemptTimeout = TimeSpan.FromSeconds(15);
        if (maxAttempts < 1) maxAttempts = 1;

        Exception? lastError = null;
        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var request = requestFactory();
                using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                attemptCts.CancelAfter(attemptTimeout);

                using var response = await client.SendAsync(
                    request,
                    HttpCompletionOption.ResponseContentRead,
                    attemptCts.Token).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    if (IsTransientStatus(response.StatusCode) && attempt + 1 < maxAttempts)
                    {
                        lastError = new HttpRequestException(
                            $"Response status code does not indicate success: {(int)response.StatusCode} ({response.ReasonPhrase}).",
                            null,
                            response.StatusCode);
                    }
                    else
                    {
                        var body = string.Empty;
                        try { body = await response.Content.ReadAsStringAsync(attemptCts.Token).ConfigureAwait(false); } catch { }
                        var message = $"Response status code does not indicate success: {(int)response.StatusCode} ({response.ReasonPhrase}).";
                        if (!string.IsNullOrWhiteSpace(body))
                            message += " " + body.Trim();
                        throw new HttpRequestException(message, null, response.StatusCode);
                    }
                }
                else
                {
                    return await response.Content.ReadAsStringAsync(attemptCts.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (ex is HttpRequestException httpError &&
                    httpError.StatusCode is { } status && !IsTransientStatus(status))
                    throw;
                if (!IsTransientException(ex, cancellationToken))
                    throw;

                lastError = ex is OperationCanceledException
                    ? new TimeoutException($"The request timed out after {attemptTimeout.TotalSeconds:0.#} seconds.", ex)
                    : ex;

                if (attempt + 1 >= maxAttempts) break;
            }

            var delay = RetryDelays[Math.Min(attempt, RetryDelays.Length - 1)];
            try { await Task.Delay(delay, cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
        }

        if (lastError is TimeoutException) throw lastError;
        throw lastError ?? new HttpRequestException("The request failed.");
    }
}
