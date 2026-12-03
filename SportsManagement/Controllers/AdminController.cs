using Microsoft.AspNetCore.Mvc;
using SportsManagement.Models;
using SportsManagement.Services;

namespace SportsManagement.Controllers
{
    public class AdminController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly INotificationService _notify;

        public AdminController(ApplicationDbContext context, INotificationService notify)
        {
            _context = context;
            _notify = notify;
        }

        // Sirf logged-in Admin hi in pages ko dekh sakta hai
        private bool IsAdmin()
        {
            return HttpContext.Session.GetString("Role") == "Admin";
        }

        // Event ke sab registered players ke emails (individual + team members)
        private List<string> GetEventPlayerEmails(int eventId)
        {
            var regs = _context.EventRegistrations.Where(r => r.EventId == eventId).ToList();

            var teamIds = regs.Where(r => r.TeamId != null).Select(r => r.TeamId!.Value).ToList();
            var memberIds = _context.TeamMembers
                .Where(m => teamIds.Contains(m.TeamId))
                .Select(m => m.PlayerId)
                .ToList();

            var playerIds = regs.Where(r => r.PlayerId != null).Select(r => r.PlayerId!.Value)
                .Concat(memberIds)
                .Distinct()
                .ToList();

            return _context.Players
                .Where(p => playerIds.Contains(p.PlayerId) && p.Email != null && p.Email != "")
                .Select(p => p.Email!)
                .ToList();
        }

        // =========================================================
        // EVENT APPROVALS (Pending / Approved / Rejected / Completed / All)
        // =========================================================
        public IActionResult Events(string? status)
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Home");

            var filter = string.IsNullOrWhiteSpace(status) ? "Pending" : status;

            var all = _context.Events.ToList();

            ViewBag.Filter = filter;
            ViewBag.CountAll = all.Count;
            ViewBag.CountPending = all.Count(e => e.Status == "Pending");
            ViewBag.CountApproved = all.Count(e => e.Status == "Approved");
            ViewBag.CountRejected = all.Count(e => e.Status == "Rejected");
            ViewBag.CountCompleted = all.Count(e => e.Status == "Completed");
            ViewBag.CountCancelled = all.Count(e => e.Status == "Cancelled");

            // Har event mein kitne registrations hain
            ViewBag.RegCounts = _context.EventRegistrations
                .Select(r => r.EventId)
                .ToList()
                .GroupBy(x => x)
                .ToDictionary(g => g.Key, g => g.Count());

            // Upar ki stats strip
            var paid = _context.EventRegistrations
                .Where(r => r.PaymentStatus == "Paid")
                .Select(r => r.AmountPaid)
                .ToList();
            ViewBag.TotalRegs = _context.EventRegistrations.Count();
            ViewBag.PaidCount = paid.Count;
            ViewBag.TotalCollected = paid.Sum();

            var list = filter == "All"
                ? all
                : all.Where(e => e.Status == filter).ToList();

            return View(list.OrderByDescending(e => e.CreatedAt).ToList());
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Approve(int id)
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Home");

            var ev = await _context.Events.FindAsync(id);
            if (ev == null)
            {
                TempData["Error"] = "Event not found.";
                return RedirectToAction("Events");
            }

            if (ev.Status != "Pending")
            {
                TempData["Error"] = "Only pending events can be approved.";
                return RedirectToAction("Events", new { status = "All" });
            }

            ev.Status = "Approved";
            await _context.SaveChangesAsync();

            try
            {
                await _notify.NotifyAsync(ev.OrganizerEmail, "Event Approved",
                    $"Your event \"{ev.Title}\" is approved and now visible to players.");
            }
            catch { }

            TempData["Success"] = $"\"{ev.Title}\" approved. The organizer has been notified.";
            return RedirectToAction("Events");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Reject(int id, string? reason)
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Home");

            var ev = await _context.Events.FindAsync(id);
            if (ev == null)
            {
                TempData["Error"] = "Event not found.";
                return RedirectToAction("Events");
            }

            if (ev.Status != "Pending")
            {
                TempData["Error"] = "Only pending events can be rejected.";
                return RedirectToAction("Events", new { status = "All" });
            }

            ev.Status = "Rejected";
            await _context.SaveChangesAsync();

            var why = string.IsNullOrWhiteSpace(reason) ? "No reason given." : reason.Trim();
            try
            {
                await _notify.NotifyAsync(ev.OrganizerEmail, "Event Rejected",
                    $"Your event \"{ev.Title}\" was rejected. Reason: {why}");
            }
            catch { }

            TempData["Success"] = $"\"{ev.Title}\" rejected. The organizer has been notified.";
            return RedirectToAction("Events");
        }

        // =========================================================
        // EVENT DETAILS (registrations, team members, payments)
        // =========================================================
        public IActionResult EventDetails(int id)
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Home");

            var ev = _context.Events.FirstOrDefault(e => e.Id == id);
            if (ev == null)
            {
                TempData["Error"] = "Event not found.";
                return RedirectToAction("Events");
            }

            var regs = _context.EventRegistrations
                .Where(r => r.EventId == id)
                .OrderBy(r => r.RegisteredAt)
                .ToList();

            var teamIds = regs.Where(r => r.TeamId != null).Select(r => r.TeamId!.Value).ToList();
            var teams = _context.Teams.Where(t => teamIds.Contains(t.TeamId)).ToList()
                .ToDictionary(t => t.TeamId);
            var members = _context.TeamMembers.Where(m => teamIds.Contains(m.TeamId)).ToList();

            var playerIds = regs.Where(r => r.PlayerId != null).Select(r => r.PlayerId!.Value)
                .Concat(members.Select(m => m.PlayerId))
                .Distinct()
                .ToList();
            var players = _context.Players.Where(p => playerIds.Contains(p.PlayerId)).ToList()
                .ToDictionary(p => p.PlayerId);

            var rows = new List<AdminRegistrationRow>();
            foreach (var r in regs)
            {
                var row = new AdminRegistrationRow
                {
                    PaymentStatus = r.PaymentStatus,
                    AmountPaid = r.AmountPaid,
                    PaymentId = r.PaymentId,
                    RegisteredAt = r.RegisteredAt
                };

                if (r.TeamId != null)
                {
                    teams.TryGetValue(r.TeamId.Value, out var team);
                    row.Kind = "Team";
                    row.Name = team?.TeamName ?? "Team";

                    foreach (var m in members.Where(x => x.TeamId == r.TeamId.Value))
                    {
                        players.TryGetValue(m.PlayerId, out var mp);
                        bool isCaptain = team != null && team.CaptainPlayerId == m.PlayerId;
                        row.Members.Add((mp?.FullName ?? "Player") + (isCaptain ? " (Captain)" : ""));
                        if (isCaptain) row.Email = mp?.Email;
                    }
                }
                else
                {
                    Player? p = null;
                    if (r.PlayerId != null) players.TryGetValue(r.PlayerId.Value, out p);
                    row.Kind = "Player";
                    row.Name = p?.FullName ?? "Player";
                    row.Email = p?.Email;
                }

                rows.Add(row);
            }

            ViewBag.Rows = rows;
            ViewBag.Registered = regs.Count;
            ViewBag.Collected = regs.Where(r => r.PaymentStatus == "Paid").Select(r => r.AmountPaid).ToList().Sum();
            ViewBag.PendingAmount = regs.Count(r => r.PaymentStatus == "Pending") * ev.EntryFee;
            return View(ev);
        }

        // =========================================================
        // MARK EVENT COMPLETED
        // =========================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Complete(int id)
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Home");

            var ev = await _context.Events.FindAsync(id);
            if (ev == null)
            {
                TempData["Error"] = "Event not found.";
                return RedirectToAction("Events");
            }

            if (ev.Status != "Approved")
            {
                TempData["Error"] = "Only approved events can be marked as completed.";
                return RedirectToAction("EventDetails", new { id });
            }

            ev.Status = "Completed";
            await _context.SaveChangesAsync();

            try
            {
                await _notify.NotifyAsync(ev.OrganizerEmail, "Event Completed",
                    $"Your event \"{ev.Title}\" has been marked as completed.");

                foreach (var em in GetEventPlayerEmails(id))
                    await _notify.NotifyAsync(em, "Event Completed",
                        $"\"{ev.Title}\" is completed. Thanks for participating!");
            }
            catch { }

            TempData["Success"] = $"\"{ev.Title}\" marked as completed.";
            return RedirectToAction("EventDetails", new { id });
        }

        // =========================================================
        // PAYMENTS (sab events ka collection)
        // =========================================================
        public IActionResult Payments(string? status)
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Home");

            var filter = string.IsNullOrWhiteSpace(status) ? "All" : status;

            var regs = _context.EventRegistrations
                .Where(r => r.PaymentStatus == "Paid" || r.PaymentStatus == "Pending")
                .OrderByDescending(r => r.RegisteredAt)
                .ToList();

            var evIds = regs.Select(r => r.EventId).Distinct().ToList();
            var events = _context.Events.Where(e => evIds.Contains(e.Id)).ToList()
                .ToDictionary(e => e.Id);

            var teamIds = regs.Where(r => r.TeamId != null).Select(r => r.TeamId!.Value).Distinct().ToList();
            var teams = _context.Teams.Where(t => teamIds.Contains(t.TeamId)).ToList()
                .ToDictionary(t => t.TeamId);

            var playerIds = regs.Where(r => r.PlayerId != null).Select(r => r.PlayerId!.Value).Distinct().ToList();
            var players = _context.Players.Where(p => playerIds.Contains(p.PlayerId)).ToList()
                .ToDictionary(p => p.PlayerId);

            var all = new List<AdminPaymentRow>();
            foreach (var r in regs)
            {
                if (!events.TryGetValue(r.EventId, out var ev)) continue;

                string payer;
                string kind;
                if (r.TeamId != null)
                {
                    teams.TryGetValue(r.TeamId.Value, out var t);
                    payer = t?.TeamName ?? "Team";
                    kind = "Team";
                }
                else
                {
                    Player? p = null;
                    if (r.PlayerId != null) players.TryGetValue(r.PlayerId.Value, out p);
                    payer = p?.FullName ?? "Player";
                    kind = "Player";
                }

                all.Add(new AdminPaymentRow
                {
                    EventId = ev.Id,
                    EventTitle = ev.Title,
                    Payer = payer,
                    Kind = kind,
                    Status = r.PaymentStatus,
                    Amount = r.PaymentStatus == "Paid" ? r.AmountPaid : ev.EntryFee,
                    PaymentId = r.PaymentId,
                    Date = r.RegisteredAt
                });
            }

            ViewBag.Filter = filter;
            ViewBag.TotalCollected = all.Where(x => x.Status == "Paid").Select(x => x.Amount).ToList().Sum();
            ViewBag.TotalPending = all.Where(x => x.Status == "Pending").Select(x => x.Amount).ToList().Sum();
            ViewBag.PaidCount = all.Count(x => x.Status == "Paid");
            ViewBag.PendingCount = all.Count(x => x.Status == "Pending");

            var shown = filter == "All" ? all : all.Where(x => x.Status == filter).ToList();
            return View(shown);
        }
    }

    // EventDetails page ki ek registration row
    public class AdminRegistrationRow
    {
        public string Kind { get; set; } = "";          // Player / Team
        public string Name { get; set; } = "";          // player ya team ka naam
        public string? Email { get; set; }              // player ya captain ka email
        public List<string> Members { get; set; } = new List<string>();
        public string PaymentStatus { get; set; } = "";
        public decimal AmountPaid { get; set; }
        public string? PaymentId { get; set; }
        public DateTime RegisteredAt { get; set; }
    }

    // Payments page ki ek row
    public class AdminPaymentRow
    {
        public int EventId { get; set; }
        public string EventTitle { get; set; } = "";
        public string Payer { get; set; } = "";
        public string Kind { get; set; } = "";
        public string Status { get; set; } = "";
        public decimal Amount { get; set; }
        public string? PaymentId { get; set; }
        public DateTime Date { get; set; }
    }
}