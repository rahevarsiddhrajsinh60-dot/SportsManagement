using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SportsManagement.Models;
using SportsManagement.Services;
using Stripe.Checkout;   // NOTE: "using Stripe;" mat likhna, uska Event class hamare Event se takrata hai

namespace SportsManagement.Controllers
{
    // Stripe Checkout (test mode): player Stripe ke secure page par jata hai, paisa wahan hota hai.
    // Wapas aane par hum Stripe se poochte hain "payment sach mein hui?" aur tabhi Paid mark karte hain.
    public class PaymentsController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly INotificationService _notify;
        private readonly IConfiguration _config;
        private readonly ILogger<PaymentsController> _logger;

        public PaymentsController(ApplicationDbContext context, INotificationService notify,
                                  IConfiguration config, ILogger<PaymentsController> logger)
        {
            _context = context;
            _notify = notify;
            _config = config;
            _logger = logger;
        }

        // ---------- Settings (user-secrets / appsettings se) ----------
        private string? SecretKey => _config["Stripe:SecretKey"];
        private string Currency => (_config["Stripe:Currency"] ?? "inr").Trim().ToLowerInvariant();
        private bool StripeReady => !string.IsNullOrWhiteSpace(SecretKey);

        private Stripe.StripeClient NewClient() => new Stripe.StripeClient(SecretKey);

        // Rupees -> paise (Stripe chhote unit mein leta hai)
        private static long ToMinorUnits(decimal amount) => (long)Math.Round(amount * 100m, MidpointRounding.AwayFromZero);

        // ---------- Helpers ----------
        private Player? GetCurrentPlayer()
        {
            if (HttpContext.Session.GetString("Role") != "Player") return null;

            var pid = HttpContext.Session.GetInt32("PlayerId");
            if (pid != null)
            {
                var byId = _context.Players.FirstOrDefault(p => p.PlayerId == pid.Value);
                if (byId != null) return byId;
            }

            var email = HttpContext.Session.GetString("UserEmail") ?? "";
            if (email == "") return null;
            return _context.Players.FirstOrDefault(p => p.Email == email);
        }

        // Jis registration ka payment ye player karega (individual player ya team captain)
        private EventRegistration? GetPayableRegistration(int eventId, int playerId)
        {
            var ind = _context.EventRegistrations
                .FirstOrDefault(r => r.EventId == eventId && r.PlayerId == playerId);
            if (ind != null) return ind;

            return (from r in _context.EventRegistrations
                    join t in _context.Teams on r.TeamId equals (int?)t.TeamId
                    where r.EventId == eventId && t.CaptainPlayerId == playerId
                    select r).FirstOrDefault();
        }

        private string? CheckCanPay(Event? ev, EventRegistration? reg)
        {
            if (ev == null || ev.Status != "Approved") return "Event not found.";
            if (reg == null) return "Only the player (or the team captain) can pay for this registration.";
            if (reg.PaymentStatus == "Paid") return "Payment already completed.";
            if (ev.EntryFee <= 0 || reg.PaymentStatus == "Free") return "This event is free. No payment needed.";
            if (ev.EntryFee < 1) return "Entry fee is too small for online payment.";
            return null;
        }

        // =========================================================
        // 1) CHECKOUT: Stripe ka secure payment page banata hai aur wahan bhej deta hai
        // =========================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Checkout(int id)
        {
            var player = GetCurrentPlayer();
            if (player == null) return RedirectToAction("Login", "Home");

            var ev = await _context.Events.FirstOrDefaultAsync(e => e.Id == id);
            var reg = GetPayableRegistration(id, player.PlayerId);

            var problem = CheckCanPay(ev, reg);
            if (problem != null)
            {
                TempData["Error"] = problem;
                return RedirectToAction("Details", "PlayerEvents", new { id });
            }

            if (!StripeReady)
            {
                TempData["Error"] = "Online payment is not set up yet.";
                return RedirectToAction("Pay", "PlayerEvents", new { id });
            }

            string? teamName = reg!.TeamId != null
                ? await _context.Teams.Where(t => t.TeamId == reg.TeamId).Select(t => t.TeamName).FirstOrDefaultAsync()
                : null;

            string who = teamName != null ? "Team " + teamName : (player.FullName ?? "Player");

            string successBase = Url.Action("Success", "Payments", new { id }, Request.Scheme)!;
            string cancelUrl = Url.Action("Cancelled", "Payments", new { id }, Request.Scheme)!;

            var options = new SessionCreateOptions
            {
                Mode = "payment",
                ClientReferenceId = reg.Id.ToString(),
                CustomerEmail = string.IsNullOrWhiteSpace(player.Email) ? null : player.Email,
                // {CHECKOUT_SESSION_ID} ko Stripe khud asli id se badal deta hai
                SuccessUrl = successBase + "?session_id={CHECKOUT_SESSION_ID}",
                CancelUrl = cancelUrl,
                LineItems = new List<SessionLineItemOptions>
                {
                    new SessionLineItemOptions
                    {
                        Quantity = 1,
                        PriceData = new SessionLineItemPriceDataOptions
                        {
                            Currency = Currency,
                            UnitAmount = ToMinorUnits(ev!.EntryFee),
                            ProductData = new SessionLineItemPriceDataProductDataOptions
                            {
                                Name = ev.Title,
                                Description = "Sportify entry fee - " + who
                            }
                        }
                    }
                },
                PaymentIntentData = new SessionPaymentIntentDataOptions
                {
                    Description = $"Sportify entry fee: {ev.Title} (registration #{reg.Id})"
                },
                Metadata = new Dictionary<string, string>
                {
                    ["registrationId"] = reg.Id.ToString(),
                    ["eventId"] = ev.Id.ToString(),
                    ["playerId"] = player.PlayerId.ToString()
                }
            };

            try
            {
                var session = await NewClient().V1.Checkout.Sessions.CreateAsync(options);
                if (string.IsNullOrEmpty(session.Url))
                {
                    TempData["Error"] = "Could not open the payment page. Please try again.";
                    return RedirectToAction("Pay", "PlayerEvents", new { id });
                }
                return Redirect(session.Url);
            }
            catch (Stripe.StripeException ex)
            {
                _logger.LogError(ex, "Stripe checkout creation failed");
                TempData["Error"] = "Payment could not be started: " + (ex.StripeError?.Message ?? "please try again.");
                return RedirectToAction("Pay", "PlayerEvents", new { id });
            }
        }

        // =========================================================
        // 2) SUCCESS: Stripe se wapas aane par payment ko VERIFY karke Paid mark karta hai
        // =========================================================
        [HttpGet]
        public async Task<IActionResult> Success(int id, string? session_id)
        {
            var player = GetCurrentPlayer();
            if (player == null) return RedirectToAction("Login", "Home");

            var ev = await _context.Events.FirstOrDefaultAsync(e => e.Id == id);
            var reg = GetPayableRegistration(id, player.PlayerId);

            if (ev == null || reg == null)
            {
                TempData["Error"] = "Registration not found.";
                return RedirectToAction("MyRegistrations", "PlayerEvents");
            }

            // Page refresh karne par bhi dobara kuch nahi hoga
            if (reg.PaymentStatus == "Paid")
                return RedirectToAction("Show", "Tickets", new { id });

            if (!StripeReady || string.IsNullOrWhiteSpace(session_id))
            {
                TempData["Error"] = "Payment could not be verified.";
                return RedirectToAction("Pay", "PlayerEvents", new { id });
            }

            Session session;
            try
            {
                session = await NewClient().V1.Checkout.Sessions.GetAsync(session_id);
            }
            catch (Stripe.StripeException ex)
            {
                _logger.LogError(ex, "Stripe session lookup failed");
                TempData["Error"] = "Payment could not be verified. If money was deducted, contact the organizer with your Stripe receipt.";
                return RedirectToAction("Pay", "PlayerEvents", new { id });
            }

            // Sab kuch match hona chahiye: paid, isi registration ki, sahi amount, sahi currency
            bool isPaid = session.PaymentStatus == "paid";
            bool sameReg = session.Metadata != null
                           && session.Metadata.TryGetValue("registrationId", out var rid)
                           && rid == reg.Id.ToString();
            bool amountOk = session.AmountTotal == ToMinorUnits(ev.EntryFee);
            bool currencyOk = string.Equals(session.Currency, Currency, StringComparison.OrdinalIgnoreCase);

            if (!isPaid || !sameReg || !amountOk || !currencyOk)
            {
                TempData["Error"] = "Payment was not completed. No money has been recorded for this registration.";
                return RedirectToAction("Pay", "PlayerEvents", new { id });
            }

            string paymentRef = session.PaymentIntentId ?? session.Id;

            // Ek hi Stripe payment do registrations par use na ho
            bool alreadyUsed = await _context.EventRegistrations
                .AnyAsync(r => r.PaymentId == paymentRef && r.Id != reg.Id);
            if (alreadyUsed)
            {
                TempData["Error"] = "This payment was already used for another registration.";
                return RedirectToAction("MyRegistrations", "PlayerEvents");
            }

            reg.PaymentStatus = "Paid";
            reg.AmountPaid = ev.EntryFee;
            reg.PaymentId = paymentRef;
            await _context.SaveChangesAsync();

            string who = reg.TeamId != null
                ? "Team \"" + _context.Teams.Where(t => t.TeamId == reg.TeamId).Select(t => t.TeamName).FirstOrDefault() + "\""
                : (player.FullName ?? "A player");

            try
            {
                if (!string.IsNullOrEmpty(player.Email))
                    await _notify.NotifyAsync(player.Email, "Payment successful",
                        $"Rs {ev.EntryFee:0.##} paid for \"{ev.Title}\". Your e-ticket is ready.",
                        $"/Tickets/Show/{ev.Id}", "payment");

                await _notify.NotifyAsync(ev.OrganizerEmail, "Payment received",
                    $"{who} paid Rs {ev.EntryFee:0.##} for \"{ev.Title}\".",
                    $"/Events/Details/{ev.Id}", "payment");
            }
            catch { }

            TempData["Success"] = "Payment successful! Your e-ticket is ready.";
            return RedirectToAction("Show", "Tickets", new { id });
        }

        // =========================================================
        // 3) CANCELLED: player ne Stripe page se wapas aa gaya
        // =========================================================
        [HttpGet]
        public IActionResult Cancelled(int id)
        {
            TempData["Error"] = "Payment cancelled. No money was charged. You can try again.";
            return RedirectToAction("Pay", "PlayerEvents", new { id });
        }
    }
}