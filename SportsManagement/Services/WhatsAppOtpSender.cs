using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace SportsManagement.Services
{
    // Sends the OTP to the user's WhatsApp using Meta's WhatsApp Cloud API.
    // POST https://graph.facebook.com/{version}/{PHONE_NUMBER_ID}/messages
    public class WhatsAppOtpSender : ISmsSender
    {
        private readonly HttpClient _http;
        private readonly IConfiguration _cfg;
        private readonly ILogger<WhatsAppOtpSender> _log;

        public string? LastError { get; private set; }

        public WhatsAppOtpSender(HttpClient http, IConfiguration cfg, ILogger<WhatsAppOtpSender> log)
        {
            _http = http;
            _cfg = cfg;
            _log = log;
        }

        public async Task<bool> SendOtpAsync(string mobile10Digit, string otp)
        {
            LastError = null;
            var phoneNumberId = (_cfg["WhatsApp:PhoneNumberId"] ?? "").Trim().Trim('"', '\'');
            var token = (_cfg["WhatsApp:AccessToken"] ?? "").Trim().Trim('"', '\'');
            if (token.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                token = token.Substring(7).Trim();
            if (string.IsNullOrWhiteSpace(phoneNumberId) || string.IsNullOrWhiteSpace(token))
            {
                LastError = "WhatsApp PhoneNumberId or AccessToken is empty (add them in Manage User Secrets)";
                _log.LogError(LastError);
                return false;
            }

            if (!phoneNumberId.All(char.IsDigit))
            {
                LastError = "PhoneNumberId must be digits only: use the 'Phone number ID' from Meta API Setup, not your mobile number or a name";
                return false;
            }
            if (!token.StartsWith("EAA"))
            {
                LastError = "AccessToken does not look like a Meta token (it must start with EAA). Copy a fresh token from Meta API Setup";
                return false;
            }

            var version = _cfg["WhatsApp:ApiVersion"] ?? "v26.0";
            var templateName = _cfg["WhatsApp:TemplateName"] ?? "otp_login";
            var languageCode = _cfg["WhatsApp:LanguageCode"] ?? "en_US";
            var isAuthTemplate = _cfg.GetValue<bool>("WhatsApp:IsAuthenticationTemplate", true);

            // Body parameter = the OTP code
            var components = new List<object>
            {
                new { type = "body", parameters = new[] { new { type = "text", text = otp } } }
            };

            // Authentication templates (Copy code button) also need the same code in the button
            if (isAuthTemplate)
            {
                components.Add(new
                {
                    type = "button",
                    sub_type = "url",
                    index = "0",
                    parameters = new[] { new { type = "text", text = otp } }
                });
            }

            var payload = new
            {
                messaging_product = "whatsapp",
                to = "91" + mobile10Digit,
                type = "template",
                template = new
                {
                    name = templateName,
                    language = new { code = languageCode },
                    components
                }
            };

            try
            {
                using var req = new HttpRequestMessage(
                    HttpMethod.Post,
                    $"https://graph.facebook.com/{version}/{phoneNumberId}/messages");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

                var res = await _http.SendAsync(req);
                if (!res.IsSuccessStatusCode)
                {
                    // Do not log the request: it contains the OTP
                    var body = await res.Content.ReadAsStringAsync();
                    _log.LogError("WhatsApp send failed {Status}: {Body}", (int)res.StatusCode, body);
                    LastError = $"Meta error {(int)res.StatusCode}: {ExtractMessage(body)}";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "WhatsApp send error");
                LastError = "Connection error: " + ex.Message;
                return false;
            }
        }

        // Reads {"error":{"message":"..."}} from Meta's reply
        private static string ExtractMessage(string body)
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("error", out var e) &&
                    e.TryGetProperty("message", out var m))
                    return m.GetString() ?? body;
            }
            catch { }
            return body.Length > 200 ? body.Substring(0, 200) : body;
        }
    }
}