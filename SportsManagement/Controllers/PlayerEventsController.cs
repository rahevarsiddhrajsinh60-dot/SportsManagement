using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SportsManagement.Models;
using SportsManagement.Services;

namespace SportsManagement.Controllers
{
    public class PlayerEventsController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly INotificationService _notify;

        public PlayerEventsController(ApplicationDbContext context, INotificationService notify)
        {
            _context = context;
            _notify = notify;
        }

        // =========================================================
        // HELPERS
        // =========================================================

        // ---- Private event: invite code unlock (session me yaad rehta hai) ----
        private const string UnlockKey = "UnlockedEvents";

        private bool IsUnlocked(int eventId)
        {
            var s = HttpContext.Session.GetString(UnlockKey) ?? "";
            return s.Split(',', StringSplitOptions.RemoveEmptyEntries).Contains(eventId.ToString());
        }

        private void Unlock(int eventId)
        {
            var list = (HttpContext.Session.GetString(UnlockKey) ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (!list.Contains(eventId.ToString())) list.Add(eventId.ToString());
            HttpContext.Session.SetString(UnlockKey, string.Join(",", list));
        }

        // Galat code 5 baar -> 10 minute ka lock (player email ke hisaab se)
        private static readonly Dictionary<string, (int Fails, DateTime LockedUntil)> _codeTries = new();
        private static readonly object _codeLock = new();

        // Login hua player nikalta hai:
        // 1) session ke PlayerId se  2) email se  3) demo player ke liye record bana deta hai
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

            var byEmail = _context.Players.FirstOrDefault(p => p.Email == email);
            if (byEmail != null) return byEmail;

            // Demo player (player@college.edu) database mein nahi hota, isliye ek baar bana dete hain
            if (email == "player@college.edu")
            {
                var demo = new Player
                {
                    FullName = "Demo Player",
                    Email = email,
                    Role = "Player"
                };
                _context.Players.Add(demo);
                _context.SaveChanges();
                HttpContext.Session.SetInt32("PlayerId", demo.PlayerId);
                return demo;
            }

            return null;
        }

        // Player ki wo sab team ids jisme wo member hai
        private List<int> MyTeamIds(int playerId)
        {
            return _context.TeamMembers
                .Where(m => m.PlayerId == playerId)
                .Select(m => m.TeamId)
                .ToList();
        }

        // Player is event mein registered hai? (individual ya kisi team ke member ke roop mein)
        private bool IsPlayerRegistered(int eventId, int playerId)
        {
            var myTeamIds = MyTeamIds(playerId);
            return _context.EventRegistrations.Any(r =>
                r.EventId == eventId &&
                (r.PlayerId == playerId || (r.TeamId != null && myTeamIds.Contains(r.TeamId.Value))));
        }

        // Wo registration jiska payment/cancel ye player karega (individual player ya team captain)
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

        // Join/Team banane se pehle common checks. null = sab theek.
        private string? CheckCanRegister(Event ev, Player me)
        {
            if (ev.Status != "Approved") return "This event is not open for registration.";
            if (ev.IsPrivate && !IsUnlocked(ev.Id)) return "This is a private event. Enter the invite code on the Browse page first.";
            if (DateTime.Now > ev.RegistrationDeadline) return "Registration is closed for this event.";
            if (IsPlayerRegistered(ev.Id, me.PlayerId)) return "You are already registered for this event.";
            if (_context.EventRegistrations.Count(r => r.EventId == ev.Id) >= ev.MaxParticipants)
                return "Sorry, all seats are full.";
            return null;
        }

        // =========================================================
        // BROWSE
        // =========================================================
        public IActionResult Browse(string? sport)
        {
            var player = GetCurrentPlayer();
            if (player == null) return RedirectToAction("Login", "Home");

            // Private events Browse me nahi dikhte (sirf invite code se milte hain)
            var q = _context.Events.Where(e => e.Status == "Approved" && !e.IsPrivate);
            if (!string.IsNullOrEmpty(sport))
                q = q.Where(e => e.Sport == sport);

            var events = q.OrderBy(e => e.EventDate).ToList();
            var ids = events.Select(e => e.Id).ToList();

            ViewBag.Filled = _context.EventRegistrations
                .Where(r => ids.Contains(r.EventId))
                .Select(r => r.EventId)
                .ToList()
                .GroupBy(x => x)
                .ToDictionary(g => g.Key, g => g.Count());

            var myTeamIds = MyTeamIds(player.PlayerId);
            ViewBag.JoinedIds = _context.EventRegistrations
                .Where(r => r.PlayerId == player.PlayerId ||
                            (r.TeamId != null && myTeamIds.Contains(r.TeamId.Value)))
                .Select(r => r.EventId)
                .ToList()
                .ToHashSet();

            ViewBag.Sports = _context.Events
                .Where(e => e.Status == "Approved" && !e.IsPrivate)
                .Select(e => e.Sport)
                .Distinct()
                .OrderBy(s => s)
                .ToList();

            ViewBag.SelectedSport = sport ?? "";
            return View(events);
        }

        // =========================================================
        // DETAILS
        // =========================================================
        public IActionResult Details(int id)
        {
            var player = GetCurrentPlayer();
            if (player == null) return RedirectToAction("Login", "Home");

            var ev = _context.Events.FirstOrDefault(e => e.Id == id && e.Status == "Approved");
            if (ev == null) return NotFound();

            // Private event: sirf code daalne wale ya already registered player dekh sakte hain
            if (ev.IsPrivate && !IsUnlocked(id) && !IsPlayerRegistered(id, player.PlayerId))
            {
                TempData["Error"] = "This is a private event. Use \"Join with code\" to open it.";
                return RedirectToAction("Browse");
            }

            // Venue + map
            var venue = ev.VenueId == null ? null : _context.Venues.FirstOrDefault(v => v.Id == ev.VenueId);
            ViewBag.VenueObj = venue;
            string mapQuery = Uri.EscapeDataString(venue != null ? $"{venue.Name} {venue.Address} {venue.City}" : ev.Venue);
            ViewBag.MapLink = !string.IsNullOrWhiteSpace(venue?.MapLink)
                ? venue!.MapLink
                : $"https://www.google.com/maps/search/?api=1&query={mapQuery}";
            ViewBag.MapEmbed = $"https://maps.google.com/maps?q={mapQuery}&output=embed";

            ViewBag.Filled = _context.EventRegistrations.Count(r => r.EventId == id);
            ViewBag.AlreadyJoined = IsPlayerRegistered(id, player.PlayerId);

            // Individual player ya team captain hi pay/cancel kar sakta hai
            var payable = GetPayableRegistration(id, player.PlayerId);
            ViewBag.CanPay = payable != null && payable.PaymentStatus == "Pending" && ev.EntryFee > 0;
            ViewBag.CanCancel = payable != null && payable.PaymentStatus != "Paid" && DateTime.Now <= ev.RegistrationDeadline;
            ViewBag.PaymentId = payable?.PaymentId;

            // Kisi bhi roop mein (player ya team member) registration ka payment status
            var myTeamIds = MyTeamIds(player.PlayerId);
            ViewBag.RegStatus = _context.EventRegistrations
                .Where(r => r.EventId == id &&
                            (r.PlayerId == player.PlayerId ||
                             (r.TeamId != null && myTeamIds.Contains(r.TeamId.Value))))
                .Select(r => r.PaymentStatus)
                .FirstOrDefault();

            // Team event mein apni team ka naam
            ViewBag.MyTeamName = (from r in _context.EventRegistrations
                                  join t in _context.Teams on r.TeamId equals (int?)t.TeamId
                                  join m in _context.TeamMembers on t.TeamId equals m.TeamId
                                  where r.EventId == id && m.PlayerId == player.PlayerId
                                  select t.TeamName).FirstOrDefault();
            return View(ev);
        }

        // =========================================================
        // JOIN WITH INVITE CODE (private events)
        // =========================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult JoinByCode(string? code)
        {
            var player = GetCurrentPlayer();
            if (player == null) return RedirectToAction("Login", "Home");

            string key = (HttpContext.Session.GetString("UserEmail") ?? "").ToLowerInvariant();
            code = (code ?? "").Trim().ToUpperInvariant();

            lock (_codeLock)
            {
                if (_codeTries.TryGetValue(key, out var t) && t.LockedUntil > DateTime.Now)
                {
                    var mins = (int)Math.Ceiling((t.LockedUntil - DateTime.Now).TotalMinutes);
                    TempData["Error"] = $"Too many wrong codes. Try again in {mins} minute(s).";
                    return RedirectToAction("Browse");
                }
            }

            if (code.Length == 0)
            {
                TempData["Error"] = "Please enter an invite code.";
                return RedirectToAction("Browse");
            }

            var ev = _context.Events.FirstOrDefault(e => e.InviteCode == code && e.IsPrivate && e.Status == "Approved");
            if (ev == null)
            {
                lock (_codeLock)
                {
                    _codeTries.TryGetValue(key, out var t);
                    int fails = t.Fails + 1;
                    if (fails >= 5) { _codeTries[key] = (0, DateTime.Now.AddMinutes(10)); TempData["Error"] = "Too many wrong codes. Locked for 10 minutes."; }
                    else { _codeTries[key] = (fails, t.LockedUntil); TempData["Error"] = $"Invalid code. {5 - fails} attempt(s) left."; }
                }
                return RedirectToAction("Browse");
            }

            lock (_codeLock) { _codeTries.Remove(key); }
            Unlock(ev.Id);
            TempData["Success"] = $"Code accepted. Welcome to \"{ev.Title}\".";
            return RedirectToAction("Details", new { id = ev.Id });
        }

        // =========================================================
        // JOIN (Individual)
        // =========================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Join(int id)
        {
            var player = GetCurrentPlayer();
            if (player == null) return RedirectToAction("Login", "Home");

            var ev = _context.Events.FirstOrDefault(e => e.Id == id);
            if (ev == null || ev.Status != "Approved") return NotFound();

            if (ev.ParticipationType != "Individual")
            {
                TempData["Error"] = "This is a team event. Please create a team to join.";
                return RedirectToAction("Details", new { id });
            }

            var problem = CheckCanRegister(ev, player);
            if (problem != null)
            {
                TempData["Error"] = problem;
                return RedirectToAction("Details", new { id });
            }

            bool isFree = ev.EntryFee <= 0;

            _context.EventRegistrations.Add(new EventRegistration
            {
                EventId = id,
                PlayerId = player.PlayerId,
                AmountPaid = 0,
                PaymentStatus = isFree ? "Free" : "Pending",
                RegisteredAt = DateTime.Now
            });
            await _context.SaveChangesAsync();

            try
            {
                if (!string.IsNullOrEmpty(player.Email))
                {
                    await _notify.NotifyAsync(player.Email, "Event Joined",
                        $"You joined \"{ev.Title}\" on {ev.EventDate:dd MMM yyyy}." +
                        (isFree ? "" : $" Please pay Rs {ev.EntryFee:0.##} to confirm."));
                }

                await _notify.NotifyAsync(ev.OrganizerEmail, "New Registration",
                    $"{player.FullName ?? "A player"} joined \"{ev.Title}\".");
            }
            catch { }

            TempData["Success"] = isFree
                ? "You have joined the event!"
                : "Seat reserved! Please complete the payment.";
            return RedirectToAction("Details", new { id });
        }

        // =========================================================
        // JOIN TEAM (Captain team banata hai)
        // =========================================================
        private void FillTeamForm(Event ev, Player me, IEnumerable<int>? selected, string? teamName)
        {
            // Jo players is event mein pehle se kisi team mein hain, unhe list se hata do
            var takenIds = (from t in _context.Teams
                            join m in _context.TeamMembers on t.TeamId equals m.TeamId
                            where t.EventId == ev.Id
                            select m.PlayerId).ToList();

            ViewBag.Players = _context.Players
                .Where(p => p.PlayerId != me.PlayerId && !takenIds.Contains(p.PlayerId))
                .OrderBy(p => p.FullName)
                .ToList();
            ViewBag.Selected = new HashSet<int>(selected ?? new List<int>());
            ViewBag.TeamName = teamName ?? "";
        }

        [HttpGet]
        public IActionResult JoinTeam(int id)
        {
            var player = GetCurrentPlayer();
            if (player == null) return RedirectToAction("Login", "Home");

            var ev = _context.Events.FirstOrDefault(e => e.Id == id);
            if (ev == null || ev.Status != "Approved") return NotFound();

            if (ev.ParticipationType != "Team")
            {
                TempData["Error"] = "This is an individual event.";
                return RedirectToAction("Details", new { id });
            }

            var problem = CheckCanRegister(ev, player);
            if (problem != null)
            {
                TempData["Error"] = problem;
                return RedirectToAction("Details", new { id });
            }

            FillTeamForm(ev, player, null, null);
            return View(ev);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> JoinTeam(int id, string? teamName, List<int>? memberIds)
        {
            var player = GetCurrentPlayer();
            if (player == null) return RedirectToAction("Login", "Home");

            var ev = _context.Events.FirstOrDefault(e => e.Id == id);
            if (ev == null || ev.Status != "Approved") return NotFound();

            if (ev.ParticipationType != "Team")
            {
                TempData["Error"] = "This is an individual event.";
                return RedirectToAction("Details", new { id });
            }

            var problem = CheckCanRegister(ev, player);
            if (problem != null)
            {
                TempData["Error"] = problem;
                return RedirectToAction("Details", new { id });
            }

            teamName = (teamName ?? "").Trim();
            var ids = (memberIds ?? new List<int>())
                .Distinct()
                .Where(x => x != player.PlayerId)
                .ToList();

            string? error = null;

            if (teamName.Length < 2 || teamName.Length > 60)
                error = "Team name must be between 2 and 60 characters.";
            else if (_context.Teams.Any(t => t.EventId == id && t.TeamName == teamName))
                error = "A team with this name already exists in this event. Choose another name.";

            int size = ids.Count + 1; // +1 = captain
            if (error == null && (size < ev.MinTeamSize || size > ev.MaxTeamSize))
                error = $"Team size must be between {ev.MinTeamSize} and {ev.MaxTeamSize} players (you selected {size}, including you).";

            if (error == null)
            {
                var found = _context.Players.Where(p => ids.Contains(p.PlayerId)).ToList();
                if (found.Count != ids.Count)
                    error = "Some selected players were not found.";
            }

            if (error == null)
            {
                var takenIds = (from t in _context.Teams
                                join m in _context.TeamMembers on t.TeamId equals m.TeamId
                                where t.EventId == id
                                select m.PlayerId).ToList();
                if (ids.Any(x => takenIds.Contains(x)))
                    error = "One of the selected players is already in another team for this event.";
            }

            if (error != null)
            {
                ViewBag.Error = error;
                FillTeamForm(ev, player, ids, teamName);
                return View(ev);
            }

            bool isFree = ev.EntryFee <= 0;

            // Team + members + registration ek saath save hon, warna kuch nahi
            using (var tx = await _context.Database.BeginTransactionAsync())
            {
                var team = new Team
                {
                    TeamName = teamName,
                    CoachName = player.FullName,      // captain ka naam
                    EventId = id,
                    CaptainPlayerId = player.PlayerId
                };
                _context.Teams.Add(team);
                await _context.SaveChangesAsync();   // TeamId milne ke liye

                _context.TeamMembers.Add(new TeamMember { TeamId = team.TeamId, PlayerId = player.PlayerId });
                foreach (var pid in ids)
                    _context.TeamMembers.Add(new TeamMember { TeamId = team.TeamId, PlayerId = pid });

                _context.EventRegistrations.Add(new EventRegistration
                {
                    EventId = id,
                    TeamId = team.TeamId,
                    AmountPaid = 0,
                    PaymentStatus = isFree ? "Free" : "Pending",
                    RegisteredAt = DateTime.Now
                });

                await _context.SaveChangesAsync();
                await tx.CommitAsync();
            }

            // Notifications (fail ho to bhi page na toote)
            try
            {
                if (!string.IsNullOrEmpty(player.Email))
                {
                    await _notify.NotifyAsync(player.Email, "Team Registered",
                        $"Your team \"{teamName}\" is registered for \"{ev.Title}\"." +
                        (isFree ? "" : $" Please pay Rs {ev.EntryFee:0.##} to confirm."));
                }

                var memberEmails = _context.Players
                    .Where(p => ids.Contains(p.PlayerId) && p.Email != null && p.Email != "")
                    .Select(p => p.Email!)
                    .ToList();
                foreach (var em in memberEmails)
                {
                    await _notify.NotifyAsync(em, "Added to Team",
                        $"{player.FullName ?? "Your captain"} added you to team \"{teamName}\" for \"{ev.Title}\".");
                }

                await _notify.NotifyAsync(ev.OrganizerEmail, "New Team Registration",
                    $"Team \"{teamName}\" ({size} players) registered for \"{ev.Title}\".");
            }
            catch { }

            TempData["Success"] = isFree
                ? $"Team \"{teamName}\" registered!"
                : $"Team \"{teamName}\" saved! Please complete the payment.";
            return RedirectToAction("Details", new { id });
        }

        // =========================================================
        // PAYMENT (demo - asli paisa nahi katta)
        // =========================================================
        private static readonly string[] PayMethods = { "UPI", "Card", "Net Banking" };

        // Pay karne se pehle checks. null = sab theek.
        private string? CheckCanPay(Event? ev, EventRegistration? reg)
        {
            if (ev == null || ev.Status != "Approved") return "Event not found.";
            if (reg == null) return "Only the player (or the team captain) can pay for this registration.";
            if (reg.PaymentStatus == "Paid") return "Payment already completed.";
            if (ev.EntryFee <= 0 || reg.PaymentStatus == "Free") return "This event is free. No payment needed.";
            return null;
        }

        [HttpGet]
        public IActionResult Pay(int id)
        {
            var player = GetCurrentPlayer();
            if (player == null) return RedirectToAction("Login", "Home");

            var ev = _context.Events.FirstOrDefault(e => e.Id == id);
            var reg = GetPayableRegistration(id, player.PlayerId);

            var problem = CheckCanPay(ev, reg);
            if (problem != null)
            {
                TempData["Error"] = problem;
                return ev == null
                    ? RedirectToAction("Browse")
                    : RedirectToAction("Details", new { id });
            }

            ViewBag.TeamName = reg!.TeamId != null
                ? _context.Teams.Where(t => t.TeamId == reg.TeamId).Select(t => t.TeamName).FirstOrDefault()
                : null;
            ViewBag.Methods = PayMethods;
            return View(ev);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Pay(int id, string? method)
        {
            var player = GetCurrentPlayer();
            if (player == null) return RedirectToAction("Login", "Home");

            var ev = _context.Events.FirstOrDefault(e => e.Id == id);
            var reg = GetPayableRegistration(id, player.PlayerId);

            var problem = CheckCanPay(ev, reg);
            if (problem != null)
            {
                TempData["Error"] = problem;
                return RedirectToAction("Details", new { id });
            }

            if (string.IsNullOrEmpty(method) || !PayMethods.Contains(method))
            {
                TempData["Error"] = "Please select a payment method.";
                return RedirectToAction("Pay", new { id });
            }

            reg!.PaymentStatus = "Paid";
            reg.AmountPaid = ev!.EntryFee;
            reg.PaymentId = "SPY-" + DateTime.Now.ToString("yyMMddHHmmss") + "-" + Random.Shared.Next(1000, 9999);
            await _context.SaveChangesAsync();

            string who = reg.TeamId != null
                ? "Team \"" + _context.Teams.Where(t => t.TeamId == reg.TeamId).Select(t => t.TeamName).FirstOrDefault() + "\""
                : (player.FullName ?? "A player");

            try
            {
                if (!string.IsNullOrEmpty(player.Email))
                {
                    await _notify.NotifyAsync(player.Email, "Payment Successful",
                        $"Rs {ev.EntryFee:0.##} paid for \"{ev.Title}\" via {method}. Payment ID: {reg.PaymentId}");
                }

                await _notify.NotifyAsync(ev.OrganizerEmail, "Payment Received",
                    $"{who} paid Rs {ev.EntryFee:0.##} for \"{ev.Title}\".");
            }
            catch { }

            TempData["Success"] = $"Payment successful! Payment ID: {reg.PaymentId}";
            return RedirectToAction("Details", new { id });
        }

        // =========================================================
        // MY REGISTRATIONS
        // =========================================================
        public IActionResult MyRegistrations()
        {
            var player = GetCurrentPlayer();
            if (player == null) return RedirectToAction("Login", "Home");

            var myTeamIds = MyTeamIds(player.PlayerId);

            var regs = _context.EventRegistrations
                .Where(r => r.PlayerId == player.PlayerId ||
                            (r.TeamId != null && myTeamIds.Contains(r.TeamId.Value)))
                .OrderByDescending(r => r.RegisteredAt)
                .ToList();

            var evIds = regs.Select(r => r.EventId).Distinct().ToList();
            var events = _context.Events.Where(e => evIds.Contains(e.Id)).ToList()
                .ToDictionary(e => e.Id);

            var teamIds = regs.Where(r => r.TeamId != null).Select(r => r.TeamId!.Value).Distinct().ToList();
            var teams = _context.Teams.Where(t => teamIds.Contains(t.TeamId)).ToList()
                .ToDictionary(t => t.TeamId);

            var rows = new List<MyRegistrationRow>();
            foreach (var r in regs)
            {
                if (!events.TryGetValue(r.EventId, out var ev)) continue;

                Team? team = null;
                if (r.TeamId != null) teams.TryGetValue(r.TeamId.Value, out team);

                bool isOwner = r.TeamId == null || (team != null && team.CaptainPlayerId == player.PlayerId);

                rows.Add(new MyRegistrationRow
                {
                    EventId = ev.Id,
                    Title = ev.Title,
                    Sport = ev.Sport,
                    EventDate = ev.EventDate,
                    ParticipationType = ev.ParticipationType,
                    TeamName = team?.TeamName,
                    IsCaptain = team != null && team.CaptainPlayerId == player.PlayerId,
                    EntryFee = ev.EntryFee,
                    PaymentStatus = r.PaymentStatus,
                    AmountPaid = r.AmountPaid,
                    PaymentId = r.PaymentId,
                    CanPay = isOwner && r.PaymentStatus == "Pending" && ev.EntryFee > 0 && ev.Status == "Approved",
                    CanCancel = isOwner && r.PaymentStatus != "Paid" && DateTime.Now <= ev.RegistrationDeadline
                });
            }

            return View(rows);
        }

        // =========================================================
        // CANCEL REGISTRATION (paid na ho aur deadline se pehle)
        // =========================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Cancel(int id)
        {
            var player = GetCurrentPlayer();
            if (player == null) return RedirectToAction("Login", "Home");

            var ev = _context.Events.FirstOrDefault(e => e.Id == id);
            var reg = GetPayableRegistration(id, player.PlayerId);

            if (ev == null || reg == null)
            {
                TempData["Error"] = "Only the player (or the team captain) can cancel this registration.";
                return RedirectToAction("MyRegistrations");
            }
            if (reg.PaymentStatus == "Paid")
            {
                TempData["Error"] = "Paid registrations cannot be cancelled online. Please contact the organizer.";
                return RedirectToAction("MyRegistrations");
            }
            if (DateTime.Now > ev.RegistrationDeadline)
            {
                TempData["Error"] = "Registration deadline has passed. Cancellation is not allowed now.";
                return RedirectToAction("MyRegistrations");
            }

            string label = player.FullName ?? "A player";
            var memberEmails = new List<string>();

            using (var tx = await _context.Database.BeginTransactionAsync())
            {
                if (reg.TeamId != null)
                {
                    int tid = reg.TeamId.Value;
                    var team = _context.Teams.FirstOrDefault(t => t.TeamId == tid);
                    if (team != null) label = "Team \"" + team.TeamName + "\"";

                    var members = _context.TeamMembers.Where(m => m.TeamId == tid).ToList();
                    var memberIds = members.Select(m => m.PlayerId).ToList();
                    memberEmails = _context.Players
                        .Where(p => memberIds.Contains(p.PlayerId) && p.PlayerId != player.PlayerId
                                    && p.Email != null && p.Email != "")
                        .Select(p => p.Email!)
                        .ToList();

                    _context.TeamMembers.RemoveRange(members);
                    if (team != null) _context.Teams.Remove(team);
                }

                _context.EventRegistrations.Remove(reg);
                await _context.SaveChangesAsync();
                await tx.CommitAsync();
            }

            try
            {
                await _notify.NotifyAsync(ev.OrganizerEmail, "Registration Cancelled",
                    $"{label} cancelled registration for \"{ev.Title}\".");

                foreach (var em in memberEmails)
                    await _notify.NotifyAsync(em, "Team Registration Cancelled",
                        $"Your team's registration for \"{ev.Title}\" was cancelled by the captain.");
            }
            catch { }

            TempData["Success"] = "Registration cancelled.";
            return RedirectToAction("MyRegistrations");
        }
    }

    // MyRegistrations page ke liye ek row
    public class MyRegistrationRow
    {
        public int EventId { get; set; }
        public string Title { get; set; } = "";
        public string Sport { get; set; } = "";
        public DateTime EventDate { get; set; }
        public string ParticipationType { get; set; } = "";
        public string? TeamName { get; set; }
        public bool IsCaptain { get; set; }
        public decimal EntryFee { get; set; }
        public string PaymentStatus { get; set; } = "";
        public decimal AmountPaid { get; set; }
        public string? PaymentId { get; set; }
        public bool CanPay { get; set; }
        public bool CanCancel { get; set; }
    }
}