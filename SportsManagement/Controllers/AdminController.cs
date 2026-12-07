using System.Globalization;
using System.Text;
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
        // EVENT APPROVALS (Pending / Approved / Rejected / Completed / Cancelled / All)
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
            var pct = PlatformService.GetCommission(_context);
            decimal collected = paid.Sum();

            ViewBag.TotalRegs = _context.EventRegistrations.Count();
            ViewBag.PaidCount = paid.Count;
            ViewBag.TotalCollected = collected;
            ViewBag.CommissionPercent = pct;
            ViewBag.PlatformEarnings = PlatformService.Share(collected, pct);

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
                    $"Your event \"{ev.Title}\" is approved and now visible to players.",
                    $"/Events/Details/{ev.Id}", "EventApproved");
                await NotifyPlayersNewEventAsync(ev);
            }
            catch { }

            TempData["Success"] = $"\"{ev.Title}\" approved. The organizer and players have been notified.";
            return RedirectToAction("Events");
        }

        private async Task NotifyPlayersNewEventAsync(Event ev)
        {
            if (ev.IsPrivate) return;
            var emails = _context.Players
                .Where(p => p.Email != null && p.Email != "")
                .Select(p => p.Email!)
                .Distinct()
                .ToList();
            if (!emails.Any(e => e.Equals("player@college.edu", StringComparison.OrdinalIgnoreCase)))
                emails.Add("player@college.edu");

            foreach (var em in emails)
            {
                await _notify.NotifyAsync(
                    em,
                    $"New {ev.Sport} Event Open",
                    $"\"{ev.Title}\" on {ev.EventDate:dd MMM yyyy} at {ev.Venue} is now open for registration.",
                    $"/PlayerEvents/Details/{ev.Id}",
                    "EventApproved",
                    $"ev-approved-{ev.Id}-{em.Trim().ToLowerInvariant()}");
            }
        }

        [HttpGet]
        public IActionResult EditEvent(int id)
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Home");
            var ev = _context.Events.FirstOrDefault(e => e.Id == id);
            if (ev == null) { TempData["Error"] = "Event not found."; return RedirectToAction("Events"); }
            ViewBag.Venues = _context.Venues.OrderBy(v => v.Name).ToList();
            return View(ev);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> EditEvent(int id, Event form)
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Home");
            var ev = _context.Events.FirstOrDefault(e => e.Id == id);
            if (ev == null) { TempData["Error"] = "Event not found."; return RedirectToAction("Events"); }

            ModelState.Remove("OrganizerEmail");
            ModelState.Remove("InviteCode");

            if (form.VenueId.HasValue)
            {
                var v = _context.Venues.FirstOrDefault(x => x.Id == form.VenueId.Value);
                if (v == null) ModelState.AddModelError("VenueId", "Selected venue was not found.");
                else
                {
                    form.Venue = string.IsNullOrWhiteSpace(v.City) ? $"{v.Name}, {v.Address}" : $"{v.Name}, {v.Address}, {v.City}";
                    ModelState.Remove("Venue");
                }
            }
            else
            {
                form.VenueId = null;
            }

            form.EventDate = form.EventDate.Date;
            var lastDay = (form.EndDate ?? form.EventDate).Date;
            if (lastDay < form.EventDate)
                ModelState.AddModelError("EndDate", "End date cannot be before the start date.");
            form.EndDate = lastDay.AddDays(1).AddSeconds(-1);
            form.RegistrationDeadline = form.RegistrationDeadline.Date.AddDays(1).AddSeconds(-1);

            if (form.RegistrationDeadline >= form.EventDate)
                ModelState.AddModelError("RegistrationDeadline", "Deadline must be before the event date.");

            if (form.VenueId.HasValue && form.EndDate > form.EventDate)
            {
                var clash = (from b in _context.VenueBookings
                             join e in _context.Events on b.EventId equals e.Id
                             where b.VenueId == form.VenueId.Value && e.Id != id
                                   && e.Status != "Rejected" && e.Status != "Cancelled"
                                   && b.StartTime < form.EndDate.Value && form.EventDate < b.EndTime
                             select e).FirstOrDefault();
                if (clash != null)
                    ModelState.AddModelError("VenueId", $"This venue is already booked for \"{clash.Title}\" ({clash.EventDate:dd MMM yyyy}).");
            }

            if (form.Format != "Knockout" && form.Format != "League") form.Format = "Single";
            if (form.ParticipationType == "Team")
            {
                if (form.MinTeamSize < 2) ModelState.AddModelError("MinTeamSize", "Minimum team size must be at least 2.");
                if (form.MaxTeamSize < form.MinTeamSize) ModelState.AddModelError("MaxTeamSize", "Max team size cannot be less than min.");
            }
            else
            {
                form.MinTeamSize = 0;
                form.MaxTeamSize = 0;
            }

            if (!ModelState.IsValid)
            {
                form.Id = id;
                form.OrganizerEmail = ev.OrganizerEmail;
                ViewBag.Venues = _context.Venues.OrderBy(v => v.Name).ToList();
                return View(form);
            }

            var oldStatus = ev.Status;
            bool scheduleChanged = ev.EventDate != form.EventDate || ev.Venue != form.Venue;

            ev.Title = form.Title;
            ev.Sport = form.Sport;
            ev.Venue = form.Venue;
            ev.VenueId = form.VenueId;
            ev.EventDate = form.EventDate;
            ev.EndDate = form.EndDate;
            ev.RegistrationDeadline = form.RegistrationDeadline;
            ev.MaxParticipants = form.MaxParticipants;
            ev.EntryFee = form.EntryFee;
            ev.ParticipationType = form.ParticipationType;
            ev.MinTeamSize = form.MinTeamSize;
            ev.MaxTeamSize = form.MaxTeamSize;
            ev.Format = form.Format;
            ev.ContactPhone = form.ContactPhone;
            ev.Prize = form.Prize;
            ev.Description = form.Description;
            ev.Rules = form.Rules;
            ev.IsPrivate = form.IsPrivate;
            if (!form.IsPrivate) ev.InviteCode = null;
            else if (!string.IsNullOrWhiteSpace(form.InviteCode)) ev.InviteCode = form.InviteCode.Trim().ToUpperInvariant();
            else if (string.IsNullOrWhiteSpace(ev.InviteCode)) ev.InviteCode = $"EVT{ev.Id:D3}";

            var allowedStatuses = new[] { "Pending", "Approved", "Rejected", "Completed", "Cancelled" };
            if (!string.IsNullOrWhiteSpace(form.Status) && allowedStatuses.Contains(form.Status))
                ev.Status = form.Status;

            await _context.SaveChangesAsync();

            var booking = _context.VenueBookings.FirstOrDefault(b => b.EventId == ev.Id);
            if (ev.VenueId == null)
            {
                if (booking != null) _context.VenueBookings.Remove(booking);
            }
            else
            {
                if (booking == null) { booking = new VenueBooking { EventId = ev.Id }; _context.VenueBookings.Add(booking); }
                booking.VenueId = ev.VenueId.Value;
                booking.StartTime = ev.EventDate;
                booking.EndTime = ev.EndDate ?? ev.EventDate.AddHours(2);
            }
            await _context.SaveChangesAsync();

            try
            {
                if (oldStatus != "Approved" && ev.Status == "Approved")
                    await NotifyPlayersNewEventAsync(ev);
                else if (ev.Status == "Approved" && scheduleChanged)
                {
                    foreach (var em in GetEventPlayerEmails(ev.Id))
                        await _notify.NotifyAsync(em, "Event Updated",
                            $"\"{ev.Title}\" schedule/venue updated: {ev.EventDate:dd MMM yyyy} at {ev.Venue}.",
                            $"/PlayerEvents/Details/{ev.Id}", "EventUpdated");
                }
            }
            catch { }

            TempData["Success"] = $"Event \"{ev.Title}\" updated.";
            return RedirectToAction("EventDetails", new { id = ev.Id });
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
        // EVENT DETAILS (registrations, team members, payments, commission)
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

            var pct = PlatformService.GetCommission(_context);
            decimal collected = regs.Where(r => r.PaymentStatus == "Paid").Select(r => r.AmountPaid).ToList().Sum();
            decimal platformShare = PlatformService.Share(collected, pct);

            ViewBag.Rows = rows;
            ViewBag.Registered = regs.Count;
            ViewBag.Collected = collected;
            ViewBag.PendingAmount = regs.Count(r => r.PaymentStatus == "Pending") * ev.EntryFee;
            ViewBag.CommissionPercent = pct;
            ViewBag.PlatformShare = platformShare;
            ViewBag.OrganizerShare = collected - platformShare;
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
        // PAYMENTS (sab events ka collection + commission)
        // =========================================================
        private List<AdminPaymentRow> BuildPaymentRows(decimal pct)
        {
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

                bool isPaid = r.PaymentStatus == "Paid";
                decimal amount = isPaid ? r.AmountPaid : ev.EntryFee;
                decimal commission = isPaid ? PlatformService.Share(amount, pct) : 0m;

                all.Add(new AdminPaymentRow
                {
                    EventId = ev.Id,
                    EventTitle = ev.Title,
                    Payer = payer,
                    Kind = kind,
                    Status = r.PaymentStatus,
                    Amount = amount,
                    Commission = commission,
                    OrganizerShare = isPaid ? amount - commission : 0m,
                    PaymentId = r.PaymentId,
                    Date = r.RegisteredAt
                });
            }
            return all;
        }

        public IActionResult Payments(string? status)
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Home");

            var filter = string.IsNullOrWhiteSpace(status) ? "All" : status;
            var pct = PlatformService.GetCommission(_context);
            var all = BuildPaymentRows(pct);

            ViewBag.Filter = filter;
            ViewBag.CommissionPercent = pct;
            ViewBag.TotalCollected = all.Where(x => x.Status == "Paid").Select(x => x.Amount).ToList().Sum();
            ViewBag.TotalCommission = all.Where(x => x.Status == "Paid").Select(x => x.Commission).ToList().Sum();
            ViewBag.TotalOrganizer = all.Where(x => x.Status == "Paid").Select(x => x.OrganizerShare).ToList().Sum();
            ViewBag.TotalPending = all.Where(x => x.Status == "Pending").Select(x => x.Amount).ToList().Sum();
            ViewBag.PaidCount = all.Count(x => x.Status == "Paid");
            ViewBag.PendingCount = all.Count(x => x.Status == "Pending");

            var shown = filter == "All" ? all : all.Where(x => x.Status == filter).ToList();
            return View(shown);
        }

        // =========================================================
        // REPORTS (real numbers) + CSV EXPORTS
        // =========================================================
        public IActionResult Reports()
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Home");

            AdminStats stats;
            try { stats = PlatformService.Build(_context); }
            catch { stats = new AdminStats(); }

            ViewBag.Stats = stats;
            return View();
        }

        public IActionResult ExportEvents()
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Home");

            var pct = PlatformService.GetCommission(_context);
            var events = _context.Events.OrderByDescending(e => e.CreatedAt).ToList();
            var regs = _context.EventRegistrations.ToList();

            var rows = new List<string[]>
            {
                new[] { "Id", "Title", "Sport", "Type", "Venue", "Event Date", "Entry Fee", "Status",
                        "Organizer", "Registrations", "Max", "Collected", "Platform Commission", "Organizer Share" }
            };

            foreach (var e in events)
            {
                var mine = regs.Where(r => r.EventId == e.Id).ToList();
                decimal col = mine.Where(r => r.PaymentStatus == "Paid").Sum(r => r.AmountPaid);
                decimal com = PlatformService.Share(col, pct);
                rows.Add(new[]
                {
                    e.Id.ToString(), e.Title, e.Sport, e.ParticipationType, e.Venue,
                    e.EventDate.ToString("yyyy-MM-dd HH:mm"), e.EntryFee.ToString("0.##", CultureInfo.InvariantCulture),
                    e.Status, e.OrganizerEmail, mine.Count.ToString(), e.MaxParticipants.ToString(),
                    col.ToString("0.##", CultureInfo.InvariantCulture),
                    com.ToString("0.##", CultureInfo.InvariantCulture),
                    (col - com).ToString("0.##", CultureInfo.InvariantCulture)
                });
            }
            return CsvFile("sportify-events.csv", rows);
        }

        public IActionResult ExportPayments()
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Home");

            var pct = PlatformService.GetCommission(_context);
            var list = BuildPaymentRows(pct);

            var rows = new List<string[]>
            {
                new[] { "Event", "Paid By", "Type", "Status", "Amount", "Platform Commission", "Organizer Share", "Payment ID", "Date" }
            };
            foreach (var p in list)
            {
                rows.Add(new[]
                {
                    p.EventTitle, p.Payer, p.Kind, p.Status,
                    p.Amount.ToString("0.##", CultureInfo.InvariantCulture),
                    p.Commission.ToString("0.##", CultureInfo.InvariantCulture),
                    p.OrganizerShare.ToString("0.##", CultureInfo.InvariantCulture),
                    p.PaymentId ?? "", p.Date.ToString("yyyy-MM-dd HH:mm")
                });
            }
            return CsvFile("sportify-payments.csv", rows);
        }

        public IActionResult ExportPlayers()
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Home");

            var rows = new List<string[]> { new[] { "Name", "Email", "Mobile", "Sport", "Role" } };
            foreach (var p in _context.Players.OrderBy(p => p.FullName).ToList())
                rows.Add(new[] { p.FullName ?? "", p.Email ?? "", p.Mobile ?? "", p.Sport ?? "", p.Role ?? "" });

            return CsvFile("sportify-players.csv", rows);
        }

        // CSV me koi bhi value formula na ban jaye (= + - @) aur comma/quote safe rahe
        private static string Csv(string? v)
        {
            var s = v ?? "";
            if (s.Length > 0 && (s[0] == '=' || s[0] == '+' || s[0] == '-' || s[0] == '@')) s = "'" + s;
            if (s.Contains('"') || s.Contains(',') || s.Contains('\n') || s.Contains('\r'))
                s = "\"" + s.Replace("\"", "\"\"") + "\"";
            return s;
        }

        private FileContentResult CsvFile(string fileName, List<string[]> rows)
        {
            var sb = new StringBuilder();
            foreach (var r in rows)
                sb.AppendLine(string.Join(",", r.Select(x => Csv(x))));

            // BOM taaki Excel mein hindi/special characters sahi dikhe
            var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
            return File(bytes, "text/csv", fileName);
        }

        // =========================================================
        // PREFERENCES (commission %)
        // =========================================================
        [HttpGet]
        public IActionResult Preferences()
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Home");

            ViewBag.Commission = PlatformService.GetCommission(_context);
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Preferences(decimal commission)
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Home");

            if (commission < 0 || commission > 100)
            {
                TempData["Error"] = "Commission must be between 0 and 100.";
                return RedirectToAction("Preferences");
            }

            try
            {
                PlatformService.SetCommission(_context, commission);
                TempData["Success"] = $"Platform commission saved: {commission:0.##}%.";
            }
            catch
            {
                TempData["Error"] = "Could not save. Please run Update-Database once, then try again.";
            }
            return RedirectToAction("Preferences");
        }

        // =========================================================
        // TEAMS (event teams jo captains ne banayi)
        // =========================================================
        public IActionResult Teams()
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Home");

            var teams = _context.Teams.OrderByDescending(t => t.TeamId).ToList();

            var eventIds = teams.Where(t => t.EventId != null).Select(t => t.EventId!.Value).Distinct().ToList();
            var events = _context.Events.Where(e => eventIds.Contains(e.Id)).ToList()
                .ToDictionary(e => e.Id);

            var teamIds = teams.Select(t => t.TeamId).ToList();
            var memberRows = _context.TeamMembers
                .Where(m => teamIds.Contains(m.TeamId))
                .ToList();

            var playerIds = memberRows.Select(m => m.PlayerId)
                .Concat(teams.Where(t => t.CaptainPlayerId != null).Select(t => t.CaptainPlayerId!.Value))
                .Distinct()
                .ToList();
            var players = _context.Players.Where(p => playerIds.Contains(p.PlayerId)).ToList()
                .ToDictionary(p => p.PlayerId);

            var payByTeam = _context.EventRegistrations
                .Where(r => r.TeamId != null && teamIds.Contains(r.TeamId.Value))
                .ToList()
                .GroupBy(r => r.TeamId!.Value)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.RegisteredAt).First().PaymentStatus);

            var rows = new List<AdminTeamRow>();
            foreach (var t in teams)
            {
                Event? ev = (t.EventId != null && events.TryGetValue(t.EventId.Value, out var evObj)) ? evObj : null;

                string lead = "";
                if (t.CaptainPlayerId != null && players.TryGetValue(t.CaptainPlayerId.Value, out var cap))
                    lead = (cap.FullName ?? "Player") + " (Captain)";
                else if (!string.IsNullOrWhiteSpace(t.CoachName))
                    lead = t.CoachName!;

                var roster = new List<TeamMemberVm>();
                var seenIds = new HashSet<int>();
                foreach (var m in memberRows.Where(x => x.TeamId == t.TeamId))
                {
                    if (!seenIds.Add(m.PlayerId)) continue;
                    players.TryGetValue(m.PlayerId, out var mp);
                    roster.Add(new TeamMemberVm
                    {
                        PlayerId = m.PlayerId,
                        FullName = mp?.FullName ?? $"Player #{m.PlayerId}",
                        Email = mp?.Email,
                        Mobile = mp?.Mobile,
                        Sport = mp?.Sport,
                        Role = mp?.Role,
                        IsCaptain = t.CaptainPlayerId == m.PlayerId
                    });
                }

                if (t.CaptainPlayerId != null && seenIds.Add(t.CaptainPlayerId.Value) &&
                    players.TryGetValue(t.CaptainPlayerId.Value, out var capOnly))
                {
                    roster.Insert(0, new TeamMemberVm
                    {
                        PlayerId = capOnly.PlayerId,
                        FullName = capOnly.FullName ?? $"Player #{capOnly.PlayerId}",
                        Email = capOnly.Email,
                        Mobile = capOnly.Mobile,
                        Sport = capOnly.Sport,
                        Role = capOnly.Role,
                        IsCaptain = true
                    });
                }

                roster = roster.OrderByDescending(r => r.IsCaptain).ThenBy(r => r.FullName).ToList();

                rows.Add(new AdminTeamRow
                {
                    TeamId = t.TeamId,
                    TeamName = t.TeamName,
                    EventId = t.EventId,
                    EventTitle = ev?.Title ?? "",
                    Sport = ev?.Sport ?? (roster.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.Sport))?.Sport ?? "General"),
                    PaymentStatus = payByTeam.TryGetValue(t.TeamId, out var ps) ? ps : null,
                    Lead = lead,
                    Members = roster.Count,
                    Roster = roster
                });
            }
            return View(rows);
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
        public decimal Commission { get; set; }
        public decimal OrganizerShare { get; set; }
        public string? PaymentId { get; set; }
        public DateTime Date { get; set; }
    }

    // Teams page ki ek row
    public class AdminTeamRow
    {
        public int TeamId { get; set; }
        public string TeamName { get; set; } = "";
        public int? EventId { get; set; }
        public string EventTitle { get; set; } = "";
        public string Sport { get; set; } = "";
        public string? PaymentStatus { get; set; }
        public string Lead { get; set; } = "";
        public int Members { get; set; }
        public List<TeamMemberVm> Roster { get; set; } = new();
    }
}
