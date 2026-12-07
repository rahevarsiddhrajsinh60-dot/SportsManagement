using System.Text;
using Microsoft.AspNetCore.Mvc;
using SportsManagement.Models;
using SportsManagement.Services;

namespace SportsManagement.Controllers
{
    // ORGANIZER SIDE: create, edit, my events, event details (registrations), export, cancel event
    public class EventsController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly INotificationService _notify;

        public EventsController(ApplicationDbContext context, INotificationService notify)
        {
            _context = context;
            _notify = notify;
        }

        private bool IsOrganizer() => HttpContext.Session.GetString("Role") == "Organizer";
        private string MyEmail() => HttpContext.Session.GetString("UserEmail") ?? "";

        // Event sirf uska owner hi dekh/badal sakta hai
        private Event? GetMyEvent(int id)
        {
            var email = MyEmail();
            return _context.Events.FirstOrDefault(e => e.Id == id && e.OrganizerEmail == email);
        }

        // Event ke registered players ke emails (individual + team members)
        private List<string> GetEventPlayerEmails(int eventId)
        {
            var regs = _context.EventRegistrations.Where(r => r.EventId == eventId).ToList();
            var teamIds = regs.Where(r => r.TeamId != null).Select(r => r.TeamId!.Value).ToList();
            var memberIds = _context.TeamMembers.Where(m => teamIds.Contains(m.TeamId)).Select(m => m.PlayerId).ToList();
            var playerIds = regs.Where(r => r.PlayerId != null).Select(r => r.PlayerId!.Value)
                .Concat(memberIds).Distinct().ToList();

            return _context.Players
                .Where(p => playerIds.Contains(p.PlayerId) && p.Email != null && p.Email != "")
                .Select(p => p.Email!)
                .ToList();
        }

        // ------------------------------------------------------------------
        // Shared business rules (Create + Edit dono me same)
        // ------------------------------------------------------------------
        private void ValidateEvent(Event ev)
        {
            ModelState.Remove("OrganizerEmail");
            ModelState.Remove("Status");
            ModelState.Remove("InviteCode");

            // ---- Venue: master list se ya "Other" (text) ----
            if (ev.VenueId.HasValue && ev.VenueId.Value > 0)
            {
                var v = _context.Venues.FirstOrDefault(x => x.Id == ev.VenueId.Value);
                if (v == null) ModelState.AddModelError("VenueId", "Selected venue was not found.");
                else
                {
                    ev.Venue = string.IsNullOrWhiteSpace(v.City) ? $"{v.Name}, {v.Address}" : $"{v.Name}, {v.Address}, {v.City}";
                    ModelState.Remove("Venue");
                }
            }
            else
            {
                ev.VenueId = null;
            }

            // ---- Dates: ab sirf date aati hai (time nahi) ----
            // Event us din 00:00 se shuru hota hai. End date blank ho to wahi din.
            // End date aur Registration deadline us din ke end (23:59:59) tak maane jate hain,
            // taaki deadline wale din bhi registration khula rahe.
            ev.EventDate = ev.EventDate.Date;
            var lastDay = (ev.EndDate ?? ev.EventDate).Date;
            if (lastDay < ev.EventDate)
                ModelState.AddModelError("EndDate", "End date cannot be before the start date.");
            ev.EndDate = lastDay.AddDays(1).AddSeconds(-1);
            ev.RegistrationDeadline = ev.RegistrationDeadline.Date.AddDays(1).AddSeconds(-1);

            // ---- Venue slot clash ----
            if (ev.VenueId.HasValue && ev.EndDate > ev.EventDate)
            {
                var clash = FindClash(ev.VenueId.Value, ev.EventDate, ev.EndDate.Value, ev.Id);
                if (clash != null)
                    ModelState.AddModelError("VenueId",
                        $"This venue is already booked for \"{clash.Title}\" ({clash.EventDate:dd MMM yyyy} to {(clash.EndDate ?? clash.EventDate):dd MMM yyyy}). Pick another venue or date.");
            }

            // ---- Format ----
            if (ev.Format != "Knockout" && ev.Format != "League") ev.Format = "Single";

            // ---- Private event + invite code ----
            if (ev.IsPrivate)
            {
                var code = (ev.InviteCode ?? "").Trim().ToUpperInvariant();
                if (code == "") code = GenerateCode();
                else if (code.Length < 4 || code.Length > 12 || !code.All(char.IsLetterOrDigit))
                    ModelState.AddModelError("InviteCode", "Invite code must be 4 to 12 letters or digits.");
                else if (_context.Events.Any(e => e.InviteCode == code && e.Id != ev.Id))
                    ModelState.AddModelError("InviteCode", "This code is already used by another event. Try a different one.");
                ev.InviteCode = code;
            }
            else
            {
                ev.InviteCode = null;
            }

            if (ev.Id == 0 && ev.EventDate <= DateTime.Today)
                ModelState.AddModelError("EventDate", "Event date must be after today.");
            else if (ev.Id > 0 && ev.EventDate < DateTime.Today)
                ModelState.AddModelError("EventDate", "Event date cannot be in the past.");

            if (ev.RegistrationDeadline >= ev.EventDate)
                ModelState.AddModelError("RegistrationDeadline", "Deadline must be before the event date.");

            if (ev.ParticipationType == "Team")
            {
                if (ev.MinTeamSize < 2)
                    ModelState.AddModelError("MinTeamSize", "Minimum team size must be at least 2.");
                if (ev.MaxTeamSize < ev.MinTeamSize)
                    ModelState.AddModelError("MaxTeamSize", "Max team size cannot be less than min.");
            }
            else
            {
                ev.MinTeamSize = 0;
                ev.MaxTeamSize = 0;
            }
        }

        // Is venue par us time ke beech koi aur (Pending/Approved/Completed) event hai?
        private Event? FindClash(int venueId, DateTime start, DateTime end, int exceptEventId)
        {
            return (from b in _context.VenueBookings
                    join e in _context.Events on b.EventId equals e.Id
                    where b.VenueId == venueId && e.Id != exceptEventId
                          && e.Status != "Rejected" && e.Status != "Cancelled"
                          && b.StartTime < end && start < b.EndTime
                    select e).FirstOrDefault();
        }

        private string GenerateCode()
        {
            const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
            var rnd = new Random();
            string code;
            do { code = new string(Enumerable.Range(0, 6).Select(_ => chars[rnd.Next(chars.Length)]).ToArray()); }
            while (_context.Events.Any(e => e.InviteCode == code));
            return code;
        }

        // Event ke saath venue ka time slot (booking number) save/update karta hai
        private async Task SyncBookingAsync(Event ev)
        {
            var b = _context.VenueBookings.FirstOrDefault(x => x.EventId == ev.Id);
            if (ev.VenueId == null)
            {
                if (b != null) _context.VenueBookings.Remove(b);
            }
            else
            {
                if (b == null) { b = new VenueBooking { EventId = ev.Id }; _context.VenueBookings.Add(b); }
                b.VenueId = ev.VenueId.Value;
                b.StartTime = ev.EventDate;
                b.EndTime = ev.EndDate ?? ev.EventDate.AddHours(2);
            }
            await _context.SaveChangesAsync();
        }

        private void LoadVenues()
        {
            ViewBag.Venues = _context.Venues.OrderBy(v => v.Name).ToList();
        }

        // =========================================================
        // CREATE
        // =========================================================
        [HttpGet]
        public IActionResult Create()
        {
            if (!IsOrganizer()) return RedirectToAction("Login", "Home");
            LoadVenues();

            return View(new Event
            {
                EventDate = DateTime.Today.AddDays(14),
                RegistrationDeadline = DateTime.Today.AddDays(10),
                MaxParticipants = 16,
                MinTeamSize = 5,
                MaxTeamSize = 11
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(Event ev)
        {
            if (!IsOrganizer()) return RedirectToAction("Login", "Home");

            ValidateEvent(ev);
            if (!ModelState.IsValid) { LoadVenues(); return View(ev); }

            ev.Id = 0;
            ev.OrganizerEmail = MyEmail();
            ev.Status = "Pending";
            ev.CreatedAt = DateTime.Now;

            _context.Events.Add(ev);
            await _context.SaveChangesAsync();
            await SyncBookingAsync(ev);

            try
            {
                await _notify.NotifyAsync("admin@college.edu", "New Event Pending",
                    $"\"{ev.Title}\" is waiting for your approval.");
            }
            catch { }

            TempData["Success"] = "Event submitted! It will be visible to players after Admin approval.";
            return RedirectToAction("MyEvents");
        }

        // =========================================================
        // EDIT (Pending, Rejected ya Approved event edit karne ki suvidha)
        // Completed / Cancelled event edit nahi ho sakte.
        // =========================================================
        [HttpGet]
        public IActionResult Edit(int id)
        {
            if (!IsOrganizer()) return RedirectToAction("Login", "Home");

            var ev = GetMyEvent(id);
            if (ev == null) { TempData["Error"] = "Event not found."; return RedirectToAction("MyEvents"); }

            if (ev.Status == "Completed" || ev.Status == "Cancelled")
            {
                TempData["Error"] = "Completed or Cancelled events cannot be edited.";
                return RedirectToAction("Details", new { id });
            }
            LoadVenues();
            return View(ev);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(int id, Event form)
        {
            if (!IsOrganizer()) return RedirectToAction("Login", "Home");

            var ev = GetMyEvent(id);
            if (ev == null) { TempData["Error"] = "Event not found."; return RedirectToAction("MyEvents"); }

            if (ev.Status == "Completed" || ev.Status == "Cancelled")
            {
                TempData["Error"] = "Completed or Cancelled events cannot be edited.";
                return RedirectToAction("Details", new { id });
            }

            form.Id = id;           // clash check apne aap ko ignore kare
            ValidateEvent(form);
            if (!ModelState.IsValid) { form.Id = id; form.Status = ev.Status; LoadVenues(); return View(form); }

            bool wasRejected = ev.Status == "Rejected";
            bool wasApproved = ev.Status == "Approved";
            bool scheduleChanged = ev.EventDate != form.EventDate || ev.Venue != form.Venue;

            ev.Title = form.Title;
            ev.Sport = form.Sport;
            ev.Venue = form.Venue;
            ev.VenueId = form.VenueId;
            ev.EndDate = form.EndDate;
            ev.IsPrivate = form.IsPrivate;
            ev.InviteCode = form.InviteCode;
            ev.Format = form.Format;
            ev.ContactPhone = form.ContactPhone;
            ev.Prize = form.Prize;
            ev.Rules = form.Rules;
            ev.EventDate = form.EventDate;
            ev.RegistrationDeadline = form.RegistrationDeadline;
            ev.MaxParticipants = form.MaxParticipants;
            ev.EntryFee = form.EntryFee;
            ev.ParticipationType = form.ParticipationType;
            ev.MinTeamSize = form.MinTeamSize;
            ev.MaxTeamSize = form.MaxTeamSize;
            ev.Description = form.Description;
            ev.Status = wasRejected ? "Pending" : ev.Status;

            await _context.SaveChangesAsync();
            await SyncBookingAsync(ev);

            if (wasRejected)
            {
                try
                {
                    await _notify.NotifyAsync("admin@college.edu", "Event Resubmitted",
                        $"\"{ev.Title}\" was edited and resubmitted for approval.");
                }
                catch { }
            }
            else if (wasApproved && scheduleChanged)
            {
                try
                {
                    foreach (var em in GetEventPlayerEmails(id))
                        await _notify.NotifyAsync(em, "Event Updated",
                            $"\"{ev.Title}\" details updated: {ev.EventDate:dd MMM yyyy} at {ev.Venue}.",
                            $"/PlayerEvents/Details/{ev.Id}", "EventUpdated");
                }
                catch { }
            }

            TempData["Success"] = wasRejected
                ? "Event updated and sent for approval."
                : "Event updated successfully.";
            return RedirectToAction("Details", new { id = ev.Id });
        }

        // =========================================================
        // MY EVENTS (list with registrations + collection per event)
        // =========================================================
        public IActionResult MyEvents()
        {
            if (!IsOrganizer()) return RedirectToAction("Login", "Home");

            var email = MyEmail();
            var list = _context.Events
                .Where(e => e.OrganizerEmail == email)
                .OrderByDescending(e => e.CreatedAt)
                .ToList();

            var ids = list.Select(e => e.Id).ToList();
            var regs = _context.EventRegistrations.Where(r => ids.Contains(r.EventId)).ToList();

            ViewBag.RegCounts = regs.GroupBy(r => r.EventId).ToDictionary(g => g.Key, g => g.Count());
            ViewBag.Collected = regs.Where(r => r.PaymentStatus == "Paid")
                .GroupBy(r => r.EventId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.AmountPaid).ToList().Sum());

            return View(list);
        }

        // =========================================================
        // DETAILS (registrations list with team names + members + payment)
        // =========================================================
        public IActionResult Details(int id)
        {
            if (!IsOrganizer()) return RedirectToAction("Login", "Home");

            var ev = GetMyEvent(id);
            if (ev == null) { TempData["Error"] = "Event not found."; return RedirectToAction("MyEvents"); }

            var rows = BuildRows(ev);

            ViewBag.Rows = rows;
            ViewBag.Booking = _context.VenueBookings.FirstOrDefault(b => b.EventId == ev.Id);
            ViewBag.VenueObj = ev.VenueId == null ? null : _context.Venues.FirstOrDefault(v => v.Id == ev.VenueId);
            ViewBag.Registered = rows.Count;
            ViewBag.Collected = rows.Where(r => r.PaymentStatus == "Paid").Select(r => r.AmountPaid).ToList().Sum();
            ViewBag.PendingAmount = rows.Count(r => r.PaymentStatus == "Pending") * ev.EntryFee;
            return View(ev);
        }

        private List<OrganizerRegistrationRow> BuildRows(Event ev)
        {
            var regs = _context.EventRegistrations
                .Where(r => r.EventId == ev.Id)
                .OrderBy(r => r.RegisteredAt)
                .ToList();

            var teamIds = regs.Where(r => r.TeamId != null).Select(r => r.TeamId!.Value).ToList();
            var teams = _context.Teams.Where(t => teamIds.Contains(t.TeamId)).ToList().ToDictionary(t => t.TeamId);
            var members = _context.TeamMembers.Where(m => teamIds.Contains(m.TeamId)).ToList();

            var playerIds = regs.Where(r => r.PlayerId != null).Select(r => r.PlayerId!.Value)
                .Concat(members.Select(m => m.PlayerId)).Distinct().ToList();
            var players = _context.Players.Where(p => playerIds.Contains(p.PlayerId)).ToList()
                .ToDictionary(p => p.PlayerId);

            var rows = new List<OrganizerRegistrationRow>();
            foreach (var r in regs)
            {
                var row = new OrganizerRegistrationRow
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
                        bool cap = team != null && team.CaptainPlayerId == m.PlayerId;
                        row.Members.Add((mp?.FullName ?? "Player") + (cap ? " (Captain)" : ""));
                        if (cap) { row.Email = Privacy.MaskEmail(mp?.Email); row.Mobile = Privacy.MaskMobile(mp?.Mobile); }
                    }
                }
                else
                {
                    Player? p = null;
                    if (r.PlayerId != null) players.TryGetValue(r.PlayerId.Value, out p);
                    row.Kind = "Player";
                    row.Name = p?.FullName ?? "Player";
                    row.Email = Privacy.MaskEmail(p?.Email);
                    row.Mobile = Privacy.MaskMobile(p?.Mobile);
                }
                rows.Add(row);
            }
            return rows;
        }

        // =========================================================
        // EXPORT registrations to CSV (Excel me khulta hai)
        // =========================================================
        public IActionResult Export(int id)
        {
            if (!IsOrganizer()) return RedirectToAction("Login", "Home");

            var ev = GetMyEvent(id);
            if (ev == null) { TempData["Error"] = "Event not found."; return RedirectToAction("MyEvents"); }

            static string Csv(string? s)
            {
                s ??= "";
                return "\"" + s.Replace("\"", "\"\"") + "\"";
            }

            var sb = new StringBuilder();
            sb.AppendLine("No,Type,Name,Members,Email,Mobile,Payment,Amount,PaymentId,RegisteredOn");
            int i = 1;
            foreach (var r in BuildRows(ev))
            {
                sb.AppendLine(string.Join(",",
                    i++, Csv(r.Kind), Csv(r.Name), Csv(string.Join("; ", r.Members)),
                    Csv(r.Email), Csv(r.Mobile), Csv(r.PaymentStatus),
                    r.AmountPaid.ToString("0.##"), Csv(r.PaymentId),
                    Csv(r.RegisteredAt.ToString("dd-MMM-yyyy HH:mm"))));
            }

            var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
            var safe = new string(ev.Title.Where(char.IsLetterOrDigit).ToArray());
            return File(bytes, "text/csv", $"{(safe.Length == 0 ? "event" : safe)}_registrations.csv");
        }

        // =========================================================
        // CANCEL EVENT (Organizer apna event cancel kare, sab ko notification)
        // =========================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CancelEvent(int id)
        {
            if (!IsOrganizer()) return RedirectToAction("Login", "Home");

            var ev = GetMyEvent(id);
            if (ev == null) { TempData["Error"] = "Event not found."; return RedirectToAction("MyEvents"); }

            if (ev.Status == "Completed" || ev.Status == "Cancelled")
            {
                TempData["Error"] = "This event can no longer be cancelled.";
                return RedirectToAction("Details", new { id });
            }

            var emails = GetEventPlayerEmails(id);
            bool hadPaid = _context.EventRegistrations.Any(r => r.EventId == id && r.PaymentStatus == "Paid");

            ev.Status = "Cancelled";
            await _context.SaveChangesAsync();

            try
            {
                foreach (var em in emails)
                    await _notify.NotifyAsync(em, "Event Cancelled",
                        $"\"{ev.Title}\" has been cancelled by the organizer." + (hadPaid ? " If you paid, contact the organizer for a refund." : ""));
                await _notify.NotifyAsync("admin@college.edu", "Event Cancelled",
                    $"Organizer cancelled \"{ev.Title}\".");
            }
            catch { }

            TempData["Success"] = $"\"{ev.Title}\" cancelled. Registered players were notified.";
            return RedirectToAction("MyEvents");
        }

        // =========================================================
        // PARTICIPATING TEAMS (Organizer can inspect every team + player roster across their events)
        // =========================================================
        public IActionResult Teams(int? eventId = null)
        {
            if (!IsOrganizer()) return RedirectToAction("Login", "Home");

            var email = MyEmail();
            var myEvents = _context.Events
                .Where(e => e.OrganizerEmail == email)
                .OrderByDescending(e => e.EventDate)
                .ToList();

            var filteredEvents = eventId.HasValue
                ? myEvents.Where(e => e.Id == eventId.Value).ToList()
                : myEvents;

            var evIds = filteredEvents.Select(e => e.Id).ToList();
            var evLookup = filteredEvents.ToDictionary(e => e.Id);

            var regs = _context.EventRegistrations
                .Where(r => evIds.Contains(r.EventId) && r.TeamId != null)
                .OrderByDescending(r => r.RegisteredAt)
                .ToList();

            var regTeamIds = regs.Select(r => r.TeamId!.Value).Distinct().ToList();
            var teams = _context.Teams
                .Where(t => (t.EventId != null && evIds.Contains(t.EventId.Value)) || regTeamIds.Contains(t.TeamId))
                .OrderByDescending(t => t.TeamId)
                .ToList();

            var allTeamIds = teams.Select(t => t.TeamId).ToList();
            var memberRows = _context.TeamMembers
                .Where(m => allTeamIds.Contains(m.TeamId))
                .ToList();

            var playerIds = memberRows.Select(m => m.PlayerId)
                .Concat(teams.Where(t => t.CaptainPlayerId != null).Select(t => t.CaptainPlayerId!.Value))
                .Distinct()
                .ToList();
            var players = _context.Players.Where(p => playerIds.Contains(p.PlayerId)).ToList()
                .ToDictionary(p => p.PlayerId);

            var payLookup = regs
                .GroupBy(r => r.TeamId!.Value)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.RegisteredAt).First());

            var completedMatches = _context.Matches
                .Where(m => m.Status == "Completed")
                .ToList();

            var cards = new List<OrganizerTeamCardVm>();
            foreach (var t in teams)
            {
                Event? ev = null;
                if (t.EventId != null && evLookup.TryGetValue(t.EventId.Value, out var evA)) ev = evA;
                else if (payLookup.TryGetValue(t.TeamId, out var rA) && evLookup.TryGetValue(rA.EventId, out var evB)) ev = evB;
                if (ev == null) continue;

                var roster = new List<TeamMemberVm>();
                var seen = new HashSet<int>();
                foreach (var m in memberRows.Where(x => x.TeamId == t.TeamId))
                {
                    if (!seen.Add(m.PlayerId)) continue;
                    players.TryGetValue(m.PlayerId, out var mp);
                    roster.Add(new TeamMemberVm
                    {
                        PlayerId = m.PlayerId,
                        FullName = mp?.FullName ?? $"Player #{m.PlayerId}",
                        Email = Privacy.MaskEmail(mp?.Email),
                        Mobile = Privacy.MaskMobile(mp?.Mobile),
                        Sport = mp?.Sport ?? ev.Sport,
                        Role = mp?.Role,
                        IsCaptain = t.CaptainPlayerId == m.PlayerId
                    });
                }

                if (t.CaptainPlayerId != null && seen.Add(t.CaptainPlayerId.Value) &&
                    players.TryGetValue(t.CaptainPlayerId.Value, out var cap))
                {
                    roster.Insert(0, new TeamMemberVm
                    {
                        PlayerId = cap.PlayerId,
                        FullName = cap.FullName ?? $"Player #{cap.PlayerId}",
                        Email = Privacy.MaskEmail(cap.Email),
                        Mobile = Privacy.MaskMobile(cap.Mobile),
                        Sport = cap.Sport ?? ev.Sport,
                        Role = cap.Role,
                        IsCaptain = true
                    });
                }

                roster = roster.OrderByDescending(r => r.IsCaptain).ThenBy(r => r.FullName).ToList();

                int played = completedMatches.Count(m =>
                    (m.EventId == null || m.EventId == ev.Id) &&
                    (string.Equals(m.TeamA, t.TeamName, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(m.TeamB, t.TeamName, StringComparison.OrdinalIgnoreCase)));
                int wins = completedMatches.Count(m =>
                    (m.EventId == null || m.EventId == ev.Id) &&
                    string.Equals(m.Winner, t.TeamName, StringComparison.OrdinalIgnoreCase));

                payLookup.TryGetValue(t.TeamId, out var reg);
                cards.Add(new OrganizerTeamCardVm
                {
                    TeamId = t.TeamId,
                    TeamName = t.TeamName,
                    EventId = ev.Id,
                    EventTitle = ev.Title,
                    Sport = ev.Sport,
                    EventDate = ev.EventDate,
                    PaymentStatus = reg?.PaymentStatus ?? (ev.EntryFee == 0 ? "Free" : "Pending"),
                    AmountPaid = reg?.AmountPaid ?? 0,
                    MatchesPlayed = played,
                    Wins = wins,
                    Roster = roster
                });
            }

            ViewBag.MyEvents = myEvents;
            ViewBag.SelectedEventId = eventId;
            return View(cards);
        }
    }

    public class OrganizerTeamCardVm
    {
        public int TeamId { get; set; }
        public string TeamName { get; set; } = "";
        public int EventId { get; set; }
        public string EventTitle { get; set; } = "";
        public string Sport { get; set; } = "";
        public DateTime EventDate { get; set; }
        public string PaymentStatus { get; set; } = "";
        public decimal AmountPaid { get; set; }
        public int MatchesPlayed { get; set; }
        public int Wins { get; set; }
        public List<TeamMemberVm> Roster { get; set; } = new();
    }

    public class OrganizerRegistrationRow
    {
        public string Kind { get; set; } = "";
        public string Name { get; set; } = "";
        public string? Email { get; set; }
        public string? Mobile { get; set; }
        public List<string> Members { get; set; } = new List<string>();
        public string PaymentStatus { get; set; } = "";
        public decimal AmountPaid { get; set; }
        public string? PaymentId { get; set; }
        public DateTime RegisteredAt { get; set; }
    }
}