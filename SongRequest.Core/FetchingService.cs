using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SongRequestDesktopV2Rewrite;

    class FetchingService
    {
        private readonly HttpClient _httpClient;
        private readonly string _baseUrl;
        private readonly string _secretKey;

        /// <summary>Maximum time for one attempt; retries stay below the UI request timeout.</summary>
        private static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(15);

        public const int MaxAttempts = 3;

        public FetchingService(string secretKey)
            : this(secretKey, BackendHttpClient.CreateShared(ConfigService.Instance.Current))
        {
        }

        /// <summary>Creates the service with an explicit HTTP client (used by tests).</summary>
        internal FetchingService(string secretKey, HttpClient httpClient)
        {
            _httpClient = httpClient;
            // Identify the app/version to the requests web server.
            BackendHttpClient.ApplyUserAgent(_httpClient);
            _secretKey = secretKey;
            var address = (ConfigService.Instance.Current?.Address ?? "http://127.0.0.1:5000").Trim();
            _baseUrl = address.TrimEnd('/') + "/fetch?method=";
        }

        public Task<string> SendRequest(string action, string? ytid2 = null, string? SecondArg = null)
            => SendRequest(action, ytid2, SecondArg, CancellationToken.None);

        public async Task<string> SendRequest(
            string action, string? ytid2, string? SecondArg, CancellationToken cancellationToken)
        {
            try
            {
                var url = _baseUrl + action;
                return await BackendHttpClient.SendStringWithRetryAsync(
                    _httpClient,
                    () => BuildRequest(url, action, ytid2, SecondArg),
                    AttemptTimeout,
                    MaxAttempts,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new Exception($"Request failed: {ex.Message}", ex);
            }
        }

        private HttpRequestMessage BuildRequest(string url, string action, string? ytid2, string? secondArg)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, url);
            if (!string.IsNullOrWhiteSpace(_secretKey))
            {
                request.Headers.TryAddWithoutValidation("Authorization", _secretKey);
            }
            var content = new MultipartFormDataContent();
            if (action == "add-bad-word" || action == "delete-bad-word")
            {
                if (ytid2 != null)
                {
                    content.Add(new StringContent(ytid2), "word");
                }
            }
            else if (action == "set-sendin-allowed")
            {
                if (ytid2 != null)
                {
                    content.Add(new StringContent(ytid2), "sendin-allowed");
                }
            }
            else if (action == "set-now-playing")
            {
                if (ytid2 != null)
                {
                    string artist = (secondArg ?? string.Empty).Replace(" - Topic", "");
                    content.Add(new StringContent(ytid2), "now-playing-title");
                    content.Add(new StringContent(artist), "now-playing-artist");
                }
            }
            else
            {
                if (ytid2 != null)
                {
                    content.Add(new StringContent(ytid2), "ytid");
                }
            }
            request.Content = content;
            return request;
        }




        private JObject CreateRequestBody(string ytid2)
        {
            var body = new JObject
            {
                ["secretKey"] = _secretKey
            };

            if (!string.IsNullOrEmpty(ytid2))
            {
                body.Add("ytid", ytid2);
            }

            System.Diagnostics.Debug.WriteLine(body.ToString());

            return body;
        }

        private JArray ParseDatabaseResponse(string responseContent)
        {
            JArray parsedResponse = JArray.Parse(responseContent);
            return parsedResponse;
        }
    }
