using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace SportsManagement.Services
{
    // Sends the OTP as an SMS using the Fast2SMS "OTP" route (India).
    // The SMS reads:  Your OTP: 123456
    // Our app creates and checks the OTP itself; Fast2SMS only delivers the SMS.
    public class Fast2SmsOtpSender : ISmsSender
    {
        private readonly HttpClient _http;
        private readonly IConfiguration _cfg;
        private readonly ILogger<Fast2SmsOtpSender> _log;

        public string? LastError { get; private set; }

        public Fast2SmsOtpSender(HttpClient http, IConfiguration cfg, ILogger<Fast2SmsOtpSender> log)
        {
            _http = http;
            _cfg = cfg;
            _log = log;
        }

        private static string Short(string s) => s.Length > 180 ? s.Substring(0, 180) : s;

        public async Task<bool> SendOtpAsync(string mobile10Digit, string otp)
        {
            LastError = null;

            var apiKey = (_cfg["Fast2Sms:ApiKey"] ?? "").Trim().Trim('"', '\'');
            if (apiKey.Length == 0 || apiKey.StartsWith("PASTE", StringComparison.OrdinalIgnoreCase))
            {
                LastError = "Fast2Sms ApiKey is empty (add it in Manage User Secrets)";
                return false;
            }

            // Fast2Sms:Route = "otp" (needs website verification in the Fast2SMS panel)
            //               or "q"   (Quick SMS: no DLT template, free text, usually costs more per SMS)
            var route = (_cfg["Fast2Sms:Route"] ?? "otp").Trim().ToLowerInvariant();

            object payload = route == "q"
                ? new
                {
                    route = "q",
                    message = $"Your SPORTIFY login OTP is {otp}. Valid for 5 minutes.",
                    language = "english",
                    flash = 0,
                    numbers = mobile10Digit
                }
                : new
                {
                    route = "otp",
                    variables_values = otp,
                    numbers = mobile10Digit
                };

            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, "https://www.fast2sms.com/dev/bulkV2");
                req.Headers.TryAddWithoutValidation("authorization", apiKey);
                req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

                var res = await _http.SendAsync(req);
                var body = await res.Content.ReadAsStringAsync();

                bool ok = false;
                string? message = null;
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    var root = doc.RootElement;
                    if (root.TryGetProperty("return", out var r))
                        ok = r.ValueKind == JsonValueKind.True;
                    if (root.TryGetProperty("message", out var m))
                        message = m.ValueKind == JsonValueKind.Array
                            ? string.Join(" ", m.EnumerateArray().Select(x => x.ToString()))
                            : m.ToString();
                }
                catch { /* body was not JSON */ }

                if (res.IsSuccessStatusCode && ok)
                {
                    _log.LogInformation("Fast2SMS accepted the OTP request for {Mobile}. Reply: {Body}", mobile10Digit, Short(body));
                    return true;
                }

                LastError = $"Fast2SMS error {(int)res.StatusCode}: {message ?? Short(body)}";
                _log.LogError("Fast2SMS send failed: {Error}", LastError);
                return false;
            }
            catch (Exception ex)
            {
                LastError = "Connection error: " + ex.Message;
                _log.LogError(ex, "Fast2SMS send error");
                return false;
            }
        }
    }
}