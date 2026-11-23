using System.Text;
using System.Text.Json;

namespace SportsManagement.Services
{
    // Real SMS OTP using Message Central "VerifyNow" API (India, free test credits on signup).
    // Message Central generates the OTP, sends the SMS, and checks the code the user types.
    public class MessageCentralClient
    {
        private const string BaseUrl = "https://cpaas.messagecentral.com";

        private readonly HttpClient _http;
        private readonly IConfiguration _cfg;
        private readonly ILogger<MessageCentralClient> _log;

        // Reason of the last failure (shown on the page while developing)
        public string? LastError { get; private set; }

        public MessageCentralClient(HttpClient http, IConfiguration cfg, ILogger<MessageCentralClient> log)
        {
            _http = http;
            _cfg = cfg;
            _log = log;
        }

        private string CustomerId => _cfg["MessageCentral:CustomerId"] ?? "";

        private static string Short(string body) =>
            body.Length > 180 ? body.Substring(0, 180) : body;

        private static string? Str(JsonElement e) => e.ValueKind switch
        {
            JsonValueKind.String => e.GetString(),
            JsonValueKind.Number => e.GetRawText(),
            _ => null
        };

        // 1) Login -> authToken
        private async Task<string?> GetTokenAsync()
        {
            var password = _cfg["MessageCentral:Password"] ?? "";
            var email = _cfg["MessageCentral:Email"] ?? "";

            if (string.IsNullOrWhiteSpace(CustomerId) || string.IsNullOrWhiteSpace(password))
            {
                LastError = "MessageCentral CustomerId or Password is empty (add them in Manage User Secrets)";
                return null;
            }
            var key = Convert.ToBase64String(Encoding.UTF8.GetBytes(password));

            var url = $"{BaseUrl}/auth/v1/authentication/token" +
                      $"?customerId={Uri.EscapeDataString(CustomerId)}" +
                      $"&key={Uri.EscapeDataString(key)}" +
                      $"&scope=NEW&country=91&email={Uri.EscapeDataString(email)}";

            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Add("accept", "*/*");

            var res = await _http.SendAsync(req);
            var body = await res.Content.ReadAsStringAsync();
            if (!res.IsSuccessStatusCode)
            {
                _log.LogError("MessageCentral token failed {Status}: {Body}", (int)res.StatusCode, body);
                LastError = $"Login to Message Central failed ({(int)res.StatusCode}). Check CustomerId, Password and Email. {Short(body)}";
                return null;
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.TryGetProperty("token", out var t) && Str(t) is string s1) return s1;
            if (root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object &&
                d.TryGetProperty("token", out var t2) && Str(t2) is string s2) return s2;

            _log.LogError("MessageCentral token missing in response: {Body}", body);
            LastError = "Message Central did not return a token. " + Short(body);
            return null;
        }

        // 2) Send OTP SMS -> verificationId
        public async Task<(bool ok, string? verificationId)> SendAsync(string mobile10Digit)
        {
            LastError = null;
            try
            {
                var token = await GetTokenAsync();
                if (token == null) return (false, null);

                var url = $"{BaseUrl}/verification/v3/send" +
                          $"?countryCode=91&customerId={Uri.EscapeDataString(CustomerId)}" +
                          $"&flowType=SMS&mobileNumber={mobile10Digit}";

                using var req = new HttpRequestMessage(HttpMethod.Post, url);
                req.Headers.Add("authToken", token);

                var res = await _http.SendAsync(req);
                var body = await res.Content.ReadAsStringAsync();
                if (!res.IsSuccessStatusCode)
                {
                    _log.LogError("MessageCentral send failed {Status}: {Body}", (int)res.StatusCode, body);
                    LastError = $"Message Central send failed ({(int)res.StatusCode}). {Short(body)}";
                    return (false, null);
                }

                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object &&
                    d.TryGetProperty("verificationId", out var v) && Str(v) is string vid)
                    return (true, vid);

                _log.LogError("MessageCentral send: no verificationId: {Body}", body);
                LastError = "Message Central did not accept the request. " + Short(body);
                return (false, null);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "MessageCentral send error");
                LastError = "Connection error: " + ex.Message;
                return (false, null);
            }
        }

        // 3) Check the code typed by the user
        public async Task<bool> ValidateAsync(string mobile10Digit, string verificationId, string code)
        {
            try
            {
                var token = await GetTokenAsync();
                if (token == null) return false;

                var url = $"{BaseUrl}/verification/v3/validateOtp" +
                          $"?countryCode=91&mobileNumber={mobile10Digit}" +
                          $"&verificationId={Uri.EscapeDataString(verificationId)}" +
                          $"&customerId={Uri.EscapeDataString(CustomerId)}" +
                          $"&code={Uri.EscapeDataString(code)}";

                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Add("authToken", token);

                var res = await _http.SendAsync(req);
                var body = await res.Content.ReadAsStringAsync();
                if (!res.IsSuccessStatusCode) return false;   // wrong / expired code

                using var doc = JsonDocument.Parse(body);
                return doc.RootElement.TryGetProperty("data", out var d) &&
                       d.ValueKind == JsonValueKind.Object &&
                       d.TryGetProperty("verificationStatus", out var st) &&
                       Str(st) == "VERIFICATION_COMPLETED";
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "MessageCentral validate error");
                return false;
            }
        }
    }
}