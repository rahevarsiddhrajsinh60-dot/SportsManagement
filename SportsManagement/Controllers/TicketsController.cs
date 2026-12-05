using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SportsManagement.Models;

namespace SportsManagement.Controllers
{
    public class TicketsController : Controller
    {
        private readonly ApplicationDbContext _context;

        public TicketsController(ApplicationDbContext context)
        {
            _context = context;
        }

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

        // Ticket ka code: SPT-<event>-<registration>-<player>
        public static string MakeCode(int eventId, int regId, int playerId)
            => $"SPT-{eventId:D3}-{regId:D4}-{playerId:D4}";

        // Google Maps link: venue ka apna link, warna address se search link
        private string? BuildMapLink(Event ev, Venue? venue)
        {
            var link = venue?.MapLink;
            if (!string.IsNullOrWhiteSpace(link)
                && Uri.TryCreate(link, UriKind.Absolute, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
                return link;

            var text = venue != null ? (venue.Name + " " + venue.Address + " " + venue.City) : ev.Venue;
            if (string.IsNullOrWhiteSpace(text)) return null;
            return "https://www.google.com/maps/search/?api=1&query=" + Uri.EscapeDataString(text.Trim());
        }

        // =========================================================
        // PLAYER: E-TICKET (event id se)
        // =========================================================
        [HttpGet]
        public async Task<IActionResult> Show(int id)
        {
            var player = GetCurrentPlayer();
            if (player == null) return RedirectToAction("Login", "Home");

            var ev = await _context.Events.FirstOrDefaultAsync(e => e.Id == id);
            if (ev == null)
            {
                TempData["Error"] = "Event not found.";
                return RedirectToAction("MyRegistrations", "PlayerEvents");
            }

            // Player ki registration: khud ki ya kisi team ke member ke roop mein
            var myTeamIds = await _context.TeamMembers
                .Where(m => m.PlayerId == player.PlayerId)
                .Select(m => m.TeamId)
                .ToListAsync();

            var reg = await _context.EventRegistrations.FirstOrDefaultAsync(r =>
                r.EventId == id &&
                (r.PlayerId == player.PlayerId || (r.TeamId != null && myTeamIds.Contains(r.TeamId.Value))));

            if (reg == null)
            {
                TempData["Error"] = "You are not registered for this event.";
                return RedirectToAction("Details", "PlayerEvents", new { id });
            }

            if (reg.PaymentStatus == "Pending")
            {
                TempData["Error"] = reg.TeamId != null
                    ? "Your team's payment is pending. The ticket opens after the captain pays."
                    : "Complete the payment to get your e-ticket.";
                return RedirectToAction("Details", "PlayerEvents", new { id });
            }

            Venue? venue = ev.VenueId != null
                ? await _context.Venues.FirstOrDefaultAsync(v => v.Id == ev.VenueId.Value)
                : null;

            Team? team = null;
            var members = new List<string>();
            if (reg.TeamId != null)
            {
                team = await _context.Teams.FirstOrDefaultAsync(t => t.TeamId == reg.TeamId.Value);
                var memberIds = await _context.TeamMembers
                    .Where(m => m.TeamId == reg.TeamId.Value)
                    .Select(m => m.PlayerId)
                    .ToListAsync();
                members = await _context.Players
                    .Where(p => memberIds.Contains(p.PlayerId))
                    .Select(p => p.FullName ?? "Player")
                    .ToListAsync();
            }

            string code = MakeCode(ev.Id, reg.Id, player.PlayerId);

            var vm = new TicketVm
            {
                Code = code,
                VerifyUrl = Url.Action("Verify", "Tickets", new { code }, Request.Scheme) ?? "",
                Event = ev,
                VenueName = venue?.Name ?? ev.Venue,
                VenueAddress = venue != null ? (venue.Address + (string.IsNullOrWhiteSpace(venue.City) ? "" : ", " + venue.City)) : null,
                MapLink = BuildMapLink(ev, venue),
                ParticipantName = player.FullName ?? "Player",
                ParticipantEmail = player.Email,
                TeamName = team?.TeamName,
                IsCaptain = team != null && team.CaptainPlayerId == player.PlayerId,
                Members = members,
                PaymentStatus = reg.PaymentStatus,
                AmountPaid = reg.AmountPaid,
                PaymentId = reg.PaymentId,
                RegisteredAt = reg.RegisteredAt
            };
            return View(vm);
        }

        // =========================================================
        // ORGANIZER / ADMIN: TICKET VERIFY (code se ya QR scan se)
        // =========================================================
        [HttpGet]
        public async Task<IActionResult> Verify(string? code)
        {
            var role = HttpContext.Session.GetString("Role");
            if (role != "Organizer" && role != "Admin")
                return RedirectToAction("Login", "Home");

            var vm = new VerifyVm { Code = (code ?? "").Trim().ToUpperInvariant() };
            if (vm.Code == "") return View(vm);

            vm.Searched = true;

            var m = Regex.Match(vm.Code, @"^SPT-(\d+)-(\d+)-(\d+)$");
            if (!m.Success)
            {
                vm.Message = "This is not a valid ticket code.";
                return View(vm);
            }

            int eventId = int.Parse(m.Groups[1].Value);
            int regId = int.Parse(m.Groups[2].Value);
            int playerId = int.Parse(m.Groups[3].Value);

            var ev = await _context.Events.FirstOrDefaultAsync(e => e.Id == eventId);
            var reg = await _context.EventRegistrations.FirstOrDefaultAsync(r => r.Id == regId && r.EventId == eventId);
            var player = await _context.Players.FirstOrDefaultAsync(p => p.PlayerId == playerId);

            if (ev == null || reg == null || player == null)
            {
                vm.Message = "No registration found for this ticket.";
                return View(vm);
            }

            // Organizer sirf apne event ka ticket verify kar sakta hai
            if (role == "Organizer")
            {
                var myEmail = HttpContext.Session.GetString("UserEmail") ?? "";
                if (!string.Equals(ev.OrganizerEmail, myEmail, StringComparison.OrdinalIgnoreCase))
                {
                    vm.Message = "This ticket belongs to an event that is not yours.";
                    return View(vm);
                }
            }

            // Ye player is registration ka hissa hona chahiye
            bool belongs = reg.PlayerId == playerId;
            Team? team = null;
            if (!belongs && reg.TeamId != null)
            {
                belongs = await _context.TeamMembers.AnyAsync(tm => tm.TeamId == reg.TeamId.Value && tm.PlayerId == playerId);
                team = await _context.Teams.FirstOrDefaultAsync(t => t.TeamId == reg.TeamId.Value);
            }
            else if (reg.TeamId != null)
            {
                team = await _context.Teams.FirstOrDefaultAsync(t => t.TeamId == reg.TeamId.Value);
            }

            if (!belongs)
            {
                vm.Message = "This player is not part of that registration.";
                return View(vm);
            }

            vm.EventTitle = ev.Title;
            vm.EventDate = ev.EventDate;
            vm.ParticipantName = player.FullName ?? "Player";
            vm.TeamName = team?.TeamName;
            vm.PaymentStatus = reg.PaymentStatus;
            vm.Amount = reg.AmountPaid;

            if (reg.PaymentStatus == "Pending")
            {
                vm.Message = "Payment is still pending. This ticket is not valid yet.";
                return View(vm);
            }
            if (ev.Status == "Cancelled" || ev.Status == "Rejected")
            {
                vm.Message = "This event was " + ev.Status.ToLower() + ". Ticket is not valid.";
                return View(vm);
            }

            vm.Valid = true;
            vm.Message = "Valid ticket.";
            return View(vm);
        }
    }

    // E-ticket page ka data
    public class TicketVm
    {
        public string Code { get; set; } = "";
        public string VerifyUrl { get; set; } = "";
        public Event Event { get; set; } = new Event();
        public string VenueName { get; set; } = "";
        public string? VenueAddress { get; set; }
        public string? MapLink { get; set; }
        public string ParticipantName { get; set; } = "";
        public string? ParticipantEmail { get; set; }
        public string? TeamName { get; set; }
        public bool IsCaptain { get; set; }
        public List<string> Members { get; set; } = new List<string>();
        public string PaymentStatus { get; set; } = "";
        public decimal AmountPaid { get; set; }
        public string? PaymentId { get; set; }
        public DateTime RegisteredAt { get; set; }
    }

    // Verify page ka data
    public class VerifyVm
    {
        public string Code { get; set; } = "";
        public bool Searched { get; set; }
        public bool Valid { get; set; }
        public string Message { get; set; } = "";
        public string EventTitle { get; set; } = "";
        public DateTime? EventDate { get; set; }
        public string ParticipantName { get; set; } = "";
        public string? TeamName { get; set; }
        public string PaymentStatus { get; set; } = "";
        public decimal Amount { get; set; }
    }
}
