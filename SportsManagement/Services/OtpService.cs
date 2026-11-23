using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using SportsManagement.Models;

namespace SportsManagement.Services
{
    public class OtpService
    {
        private readonly ApplicationDbContext _db;
        private readonly ISmsSender _sender;
        private readonly MessageCentralClient _mc;
        private readonly string _key;
        private readonly string _provider;   // MessageCentral | WhatsApp | Demo
        private readonly bool _useProvider;  // MessageCentral generates + checks the OTP itself
        private readonly bool _isDev;
        private readonly bool _showDemoCode;

        public OtpService(ApplicationDbContext db, ISmsSender sender, MessageCentralClient mc,
                          IConfiguration cfg, IWebHostEnvironment env)
        {
            _db = db;
            _sender = sender;
            _mc = mc;
            _key = cfg["Otp:HashKey"] ?? "";
            _provider = (cfg["Otp:Provider"] ?? "Demo").Trim();
            _useProvider = _provider.Equals("MessageCentral", StringComparison.OrdinalIgnoreCase);
            _isDev = env.IsDevelopment();
            _showDemoCode = _isDev
                            && _provider.Equals("Demo", StringComparison.OrdinalIgnoreCase)
                            && cfg.GetValue<bool>("Otp:DemoMode");
        }

        private string Hash(string mobile, string code)
        {
            using var h = new HMACSHA256(Encoding.UTF8.GetBytes(_key));
            return Convert.ToHexString(h.ComputeHash(Encoding.UTF8.GetBytes(mobile + ":" + code)));
        }

        public async Task<(bool ok, string message, string? demoCode)> SendAsync(string mobile)
        {
            // Only these providers exist
            var known = new[] { "MessageCentral", "WhatsApp", "Demo" };
            if (!known.Contains(_provider, StringComparer.OrdinalIgnoreCase))
                return (false, $"Unknown Otp:Provider '{_provider}'. Use MessageCentral, WhatsApp or Demo.", null);

            // Demo mode is never allowed outside Development
            if (_provider.Equals("Demo", StringComparison.OrdinalIgnoreCase) && !_isDev)
                return (false, "OTP service is not configured.", null);

            // 30-second cooldown between OTP requests for the same number
            var last = await _db.OtpRequests
                .Where(o => o.Mobile == mobile)
                .OrderByDescending(o => o.CreatedAt)
                .FirstOrDefaultAsync();

            if (last != null && (DateTime.UtcNow - last.CreatedAt).TotalSeconds < 30)
                return (false, "Please wait 30 seconds before requesting a new OTP.", null);

            // ---------- Message Central: it generates, sends and checks the OTP ----------
            if (_useProvider)
            {
                var (ok, verificationId) = await _mc.SendAsync(mobile);
                if (!ok || verificationId == null)
                {
                    var why = _isDev ? $"Could not send OTP: {_mc.LastError ?? "unknown error"}" : "Could not send OTP. Please try again.";
                    return (false, why, null);
                }

                _db.OtpRequests.Add(new OtpRequest
                {
                    Mobile = mobile,
                    CodeHash = verificationId,
                    CreatedAt = DateTime.UtcNow,
                    ExpiresAt = DateTime.UtcNow.AddMinutes(5)
                });
                await _db.SaveChangesAsync();
                return (true, _isDev ? "OTP sent via MessageCentral." : "OTP sent to your phone.", null);
            }

            // ---------- WhatsApp / Demo: we generate the OTP, the sender delivers it ----------
            var code = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
            var entry = new OtpRequest
            {
                Mobile = mobile,
                CodeHash = Hash(mobile, code),
                CreatedAt = DateTime.UtcNow,
                ExpiresAt = DateTime.UtcNow.AddMinutes(5)
            };
            _db.OtpRequests.Add(entry);
            await _db.SaveChangesAsync();

            var sent = await _sender.SendOtpAsync(mobile, code);
            if (!sent)
            {
                // Sending failed: remove the record so the user can retry immediately
                _db.OtpRequests.Remove(entry);
                await _db.SaveChangesAsync();

                // The reason is shown only while developing on your own computer (never the OTP itself)
                var reason = _isDev ? $"Could not send OTP: {_sender.LastError ?? "unknown error"}" : "Could not send OTP. Please try again.";
                return (false, reason, null);
            }

            if (_showDemoCode)
                return (true, $"DEMO MODE - your OTP is: {code}", code);

            // While developing, the message names the provider that really sent it
            return (true, _isDev ? $"OTP sent via {_provider}." : "OTP sent to your phone.", null);
        }

        public async Task<bool> VerifyAsync(string mobile, string code)
        {
            var otp = await _db.OtpRequests
                .Where(o => o.Mobile == mobile && !o.IsUsed && o.ExpiresAt > DateTime.UtcNow)
                .OrderByDescending(o => o.CreatedAt)
                .FirstOrDefaultAsync();

            // No valid OTP, or too many wrong attempts
            if (otp == null || otp.Attempts >= 5) return false;

            otp.Attempts++;

            bool match;
            if (_useProvider)
            {
                match = await _mc.ValidateAsync(mobile, otp.CodeHash, code);
            }
            else
            {
                match = CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(otp.CodeHash),
                    Encoding.UTF8.GetBytes(Hash(mobile, code)));
            }

            if (match) otp.IsUsed = true;

            await _db.SaveChangesAsync();
            return match;
        }
    }
}