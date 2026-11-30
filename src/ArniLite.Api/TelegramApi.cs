using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ArniLite.Core;
using Newtonsoft.Json.Linq;

namespace ArniLite.Api
{
    public interface ITelegramDelivery
    {
        Task<TelegramState> BindingAsync(CancellationToken cancellationToken);
        Task<TelegramState> StartAsync(CancellationToken cancellationToken);
        Task<TelegramState> ConfirmAsync(string linkId, CancellationToken cancellationToken);
        Task UnlinkAsync(CancellationToken cancellationToken);
        Task<TelegramSendResult> DeliverAsync(string runId, string bindingId, string text, CancellationToken cancellationToken);
    }

    public sealed class TelegramState
    {
        public string Status { get; set; } = string.Empty;
        public string LinkId { get; set; } = string.Empty;
        public string BindingId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
    }

    public sealed class TelegramSendResult
    {
        public string Status { get; set; } = string.Empty;
        public int RetryAfter { get; set; }
        public string Error { get; set; } = string.Empty;
    }

    public sealed class TelegramApi : ITelegramDelivery
    {
        private readonly HttpClient _http;
        private readonly Func<string> _token;

        public TelegramApi(HttpClient http, Func<string> token)
        {
            _http = http ?? throw new ArgumentNullException(nameof(http));
            _token = token ?? (() => string.Empty);
        }

        public Task<TelegramState> BindingAsync(CancellationToken cancellationToken)
        {
            return SendAsync(HttpMethod.Get, "/api/telegram/binding", null, cancellationToken);
        }

        public Task<TelegramState> StartAsync(CancellationToken cancellationToken)
        {
            return SendAsync(HttpMethod.Post, "/api/telegram/link", new JObject(), cancellationToken);
        }

        public Task<TelegramState> ConfirmAsync(string linkId, CancellationToken cancellationToken)
        {
            return SendAsync(HttpMethod.Post, "/api/telegram/binding/confirm", new JObject { ["linkId"] = linkId ?? string.Empty }, cancellationToken);
        }

        public async Task UnlinkAsync(CancellationToken cancellationToken)
        {
            await SendAsync(HttpMethod.Delete, "/api/telegram/binding", null, cancellationToken).ConfigureAwait(false);
        }

        public async Task<TelegramSendResult> DeliverAsync(string runId, string bindingId, string text, CancellationToken cancellationToken)
        {
            var body = new JObject { ["runId"] = runId ?? string.Empty, ["bindingId"] = bindingId ?? string.Empty, ["text"] = text ?? string.Empty };
            using var request = Build(HttpMethod.Post, "/api/telegram/deliveries", body);
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var payload = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new ApiCallException((int)response.StatusCode, ApiErrorText.FromBody(payload, (int)response.StatusCode));
            }

            var json = JObject.Parse(payload);
            return new TelegramSendResult
            {
                Status = Text(json["status"]),
                RetryAfter = json["retryAfter"] == null ? 0 : (int)json["retryAfter"],
                Error = Text(json["error"]),
            };
        }

        private async Task<TelegramState> SendAsync(HttpMethod method, string path, JObject body, CancellationToken cancellationToken)
        {
            using var request = Build(method, path, body);
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var payload = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new ApiCallException((int)response.StatusCode, ApiErrorText.FromBody(payload, (int)response.StatusCode));
            }

            var json = string.IsNullOrWhiteSpace(payload) ? new JObject() : JObject.Parse(payload);
            return new TelegramState
            {
                Status = Text(json["status"]),
                LinkId = Text(json["linkId"]),
                BindingId = Text(json["bindingId"]),
                Name = Text(json["name"]),
                Url = Text(json["url"]),
            };
        }

        private HttpRequestMessage Build(HttpMethod method, string path, JObject body)
        {
            var token = _token() ?? string.Empty;
            if (token.Length == 0)
            {
                throw new ApiCallException(401, "Sign in first.");
            }

            var request = new HttpRequestMessage(method, ArniEndpoints.ApiOrigin + path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.TryAddWithoutValidation("X-Arni-Client", "arni");
            if (body != null)
            {
                request.Content = new StringContent(body.ToString(), Encoding.UTF8, "application/json");
            }

            return request;
        }

        private static string Text(JToken value)
        {
            return value == null || value.Type == JTokenType.Null ? string.Empty : value.ToString();
        }
    }
}
