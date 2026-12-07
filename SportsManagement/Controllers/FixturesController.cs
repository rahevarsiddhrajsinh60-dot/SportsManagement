using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SportsManagement.Models;
using SportsManagement.Services;

namespace SportsManagement.Controllers
{
    // Phase E: auto fixtures (round robin / knockout) + points table
    public class FixturesController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly INotificationService _notify;

        public FixturesController(ApplicationDbContext context, INotificationService notify)
        {
            _context = context;
            _notify = notify;
        }

        private string Role => HttpContext.Session.GetString("Role") ?? "";
        private string MyEmail => HttpContext.Session.GetString("UserEmail") ?? "";

        // Admin: har event. Organizer: sirf apna event.
        private bool CanManage(Event ev) =>
            Role == "Admin" ||
            (Role == "Organizer" && string.Equals(ev.OrganizerEmail, MyEmail, StringComparison.OrdinalIgnoreCase));

        // ------------------------------------------------------------------
        // PAGE: fixtures + bracket + standings
        // ------------------------------------------------------------------
        [HttpGet]
        public IActionResult Index(int? eventId, int? win, int? draw)
        {
            if (string.IsNullOrEmpty(Role)) return RedirectToAction("Login", "Home");

            var vm = new FixturesVm { Role = Role };

            // Event chuna nahi: events ki list dikhao
            if (eventId == null)
            {
                var q = _context.Events.AsNoTracking()
                    .Where(e => e.Status == "Approved" || e.Status == "Completed");
                if (Role == "Organizer") q = q.Where(e => e.OrganizerEmail == MyEmail);

                var events = q.OrderByDescending(e => e.EventDate).Take(50).ToList();
                var ids = events.Select(e => e.Id).ToList();
                var counts = _context.Matches.AsNoTracking()
                    .Where(m => m.EventId != null && ids.Contains(m.EventId.Value) && m.Stage != null)
                    .GroupBy(m => m.EventId!.Value)
                    .Select(g => new { Id = g.Key, Count = g.Count() })
                    .ToDictionary(x => x.Id, x => x.Count);

                vm.Picks = events.Select(e => new EventPick
                {
                    Event = e,
                    FixtureCount = counts.TryGetValue(e.Id, out var c) ? c : 0
                }).ToList();
                return View(vm);
            }

            var ev = _context.Events.AsNoTracking().FirstOrDefault(e => e.Id == eventId.Value);
            if (ev == null || (ev.Status != "Approved" && ev.Status != "Completed" && !CanManage(ev)))
            {
                TempData["Error"] = "Event not found.";
                return RedirectToAction("Index");
            }

            vm.Event = ev;
            vm.CanManage = CanManage(ev);
            vm.Teams = GetEventTeams(ev.Id);

            vm.Fixtures = _context.Matches.AsNoTracking()
                .Where(m => m.EventId == ev.Id && m.Stage != null)
                .OrderBy(m => m.RoundNo).ThenBy(m => m.MatchDate).ThenBy(m => m.Id)
                .ToList();
            vm.HasFixtures = vm.Fixtures.Any();
            vm.IsRoundRobin = vm.HasFixtures && FixtureService.IsRoundRobinStage(vm.Fixtures.First().Stage);

            // Points table: fixtures + is event ke baaki matches bhi
            var allEventMatches = _context.Matches.AsNoTracking().Where(m => m.EventId == ev.Id).ToList();
            vm.WinPts = Math.Clamp(win ?? FixtureService.DefaultWinPoints(ev.Sport), 0, 10);
            vm.DrawPts = Math.Clamp(draw ?? 1, 0, 10);
            vm.Standings = FixtureService.BuildStandings(allEventMatches, vm.Teams, vm.WinPts, vm.DrawPts, out var unrecorded);
            vm.UnrecordedCount = unrecorded;

            // Player apni team ko highlight dekhe
            vm.MyTeams = GetMyTeamNames(ev.Id);

            // Knockout: agla round / champion
            if (vm.HasFixtures && !vm.IsRoundRobin)
            {
                int last = vm.Fixtures.Max(m => m.RoundNo ?? 0);
                var lastRound = vm.Fixtures.Where(m => (m.RoundNo ?? 0) == last).ToList();
                vm.LastRound = last;

                bool allDone = lastRound.All(m => m.Status == "Completed" || m.Status == "Bye");
                bool undecided = lastRound.Any(m => m.Status == "Completed" && FixtureService.Outcome(m) is null or "D");

                if (lastRound.Count == 1 && lastRound[0].Stage == "Final")
                {
                    var f = lastRound[0];
                    if (f.Status == "Completed" && FixtureService.Outcome(f) is "A" or "B")
                        vm.Champion = FixtureService.Outcome(f) == "A" ? f.TeamA : f.TeamB;
                    vm.AdvanceBlockReason = "This is the Final.";
                }
                else if (!allDone) vm.AdvanceBlockReason = "Finish all matches of the current round first.";
                else if (undecided) vm.AdvanceBlockReason = "A match in this round has no winner (draw or missing result). Save the result with a winner.";
                else vm.CanAdvance = true;
            }

            vm.CanClear = vm.HasFixtures && !vm.Fixtures.Any(m => m.Status == "Live" || m.Status == "Completed");

            var nextStart = vm.Fixtures.Any() && vm.Fixtures.Any(m => m.MatchDate != null)
                ? vm.Fixtures.Max(m => m.MatchDate!.Value).Date.AddDays(1).Add(ev.EventDate.TimeOfDay)
                : ev.EventDate;
            vm.SuggestedStart = nextStart < DateTime.Now ? DateTime.Now.Date.AddDays(1).Add(ev.EventDate.TimeOfDay) : nextStart;
            return View(vm);
        }

        // ------------------------------------------------------------------
        // GENERATE
        // ------------------------------------------------------------------
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Generate(int eventId, string format, DateTime startAt, int gapMinutes = 90, int perDay = 4)
        {
            if (string.IsNullOrEmpty(Role)) return RedirectToAction("Login", "Home");

            var ev = _context.Events.FirstOrDefault(e => e.Id == eventId);
            if (ev == null) { TempData["Error"] = "Event not found."; return RedirectToAction("Index"); }
            if (!CanManage(ev)) return RedirectToAction("Login", "Home");

            if (ev.Status != "Approved")
            {
                TempData["Error"] = "Fixtures can only be created for an Approved event.";
                return RedirectToAction("Index", new { eventId });
            }
            if (_context.Matches.Any(m => m.EventId == eventId && m.Stage != null))
            {
                TempData["Error"] = "Fixtures already exist for this event. Clear them first to generate again.";
                return RedirectToAction("Index", new { eventId });
            }

            var teams = GetEventTeams(eventId);
            bool knockout = format == "Knockout";
            int max = knockout ? 64 : 16;
            if (teams.Count < 2)
            {
                TempData["Error"] = "At least 2 registered teams/players are needed.";
                return RedirectToAction("Index", new { eventId });
            }
            if (teams.Count > max)
            {
                TempData["Error"] = $"{(knockout ? "Knockout" : "Round robin")} supports up to {max} teams (you have {teams.Count}).";
                return RedirectToAction("Index", new { eventId });
            }

            if (startAt == default) startAt = ev.EventDate;
            gapMinutes = Math.Clamp(gapMinutes, 20, 600);
            perDay = Math.Clamp(perDay, 1, 12);

            var created = new List<Match>();
            Match Make(string a, string b, int round, string stage, DateTime when) => new Match
            {
                EventId = ev.Id,
                VenueId = ev.VenueId,
                TournamentName = ev.Title,
                Sport = ev.Sport,
                Venue = ev.Venue,
                TeamA = a,
                TeamB = b,
                MatchDate = when,
                Status = "Scheduled",
                Stage = stage,
                RoundNo = round
            };

            if (!knockout)
            {
                int i = 0;
                foreach (var (round, a, b) in FixtureService.RoundRobin(teams))
                    created.Add(Make(a, b, round, $"Round {round}", FixtureService.Slot(startAt, i++, gapMinutes, perDay)));
            }
            else
            {
                // Random draw
                var rnd = new Random();
                var shuffled = teams.OrderBy(_ => rnd.Next()).ToList();
                int size = FixtureService.NextPowerOfTwo(shuffled.Count);
                int byes = size - shuffled.Count;
                string stage = FixtureService.KnockoutStage(size);

                // Pehli `byes` teams seedha agle round me
                foreach (var t in shuffled.Take(byes))
                {
                    var bye = Make(t, FixtureService.ByeName, 1, stage, startAt);
                    bye.Status = "Bye";
                    bye.Winner = t;
                    bye.ResultDescription = "Bye: advances to the next round.";
                    created.Add(bye);
                }

                var playing = shuffled.Skip(byes).ToList();
                int i = 0;
                for (int k = 0; k + 1 < playing.Count; k += 2)
                    created.Add(Make(playing[k], playing[k + 1], 1, stage, FixtureService.Slot(startAt, i++, gapMinutes, perDay)));
            }

            _context.Matches.AddRange(created);
            await _context.SaveChangesAsync();

            await NotifyParticipantsAsync(ev, "Fixtures published",
                $"Fixtures for \"{ev.Title}\" are out. Check your match schedule.", $"FX-{ev.Id}-R1-{DateTime.Now:yyyyMMddHHmm}");

            TempData["Success"] = $"{created.Count(m => m.Status != "Bye")} matches created" +
                                  (knockout ? " (knockout)." : " (round robin).");
            return RedirectToAction("Index", new { eventId });
        }

        // ------------------------------------------------------------------
        // ADVANCE (knockout: agla round jeetne walon se)
        // ------------------------------------------------------------------
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Advance(int eventId, DateTime startAt, int gapMinutes = 90, int perDay = 4)
        {
            if (string.IsNullOrEmpty(Role)) return RedirectToAction("Login", "Home");

            var ev = _context.Events.FirstOrDefault(e => e.Id == eventId);
            if (ev == null) { TempData["Error"] = "Event not found."; return RedirectToAction("Index"); }
            if (!CanManage(ev)) return RedirectToAction("Login", "Home");

            var fixtures = _context.Matches.Where(m => m.EventId == eventId && m.Stage != null).ToList();
            if (!fixtures.Any() || FixtureService.IsRoundRobinStage(fixtures.First().Stage))
            {
                TempData["Error"] = "Next round is only for knockout fixtures.";
                return RedirectToAction("Index", new { eventId });
            }

            int last = fixtures.Max(m => m.RoundNo ?? 0);
            var lastRound = fixtures.Where(m => (m.RoundNo ?? 0) == last).OrderBy(m => m.Id).ToList();

            if (lastRound.Count == 1 && lastRound[0].Stage == "Final")
            {
                TempData["Error"] = "The Final is already created.";
                return RedirectToAction("Index", new { eventId });
            }
            if (lastRound.Any(m => m.Status != "Completed" && m.Status != "Bye"))
            {
                TempData["Error"] = "Finish all matches of the current round first.";
                return RedirectToAction("Index", new { eventId });
            }

            var winners = new List<string>();
            foreach (var m in lastRound)
            {
                var o = FixtureService.Outcome(m);
                if (o != "A" && o != "B")
                {
                    TempData["Error"] = $"\"{m.TeamA} vs {m.TeamB}\" has no winner. Save its result with a winner (no draw in knockout).";
                    return RedirectToAction("Index", new { eventId });
                }
                winners.Add(o == "A" ? m.TeamA! : m.TeamB!);
            }

            if (winners.Count < 2 || FixtureService.NextPowerOfTwo(winners.Count) != winners.Count)
            {
                TempData["Error"] = "Could not build the next round (unexpected number of winners).";
                return RedirectToAction("Index", new { eventId });
            }

            if (startAt == default) startAt = DateTime.Now.Date.AddDays(1).Add(ev.EventDate.TimeOfDay);
            gapMinutes = Math.Clamp(gapMinutes, 20, 600);
            perDay = Math.Clamp(perDay, 1, 12);

            string stage = FixtureService.KnockoutStage(winners.Count);
            int round = last + 1;
            var created = new List<Match>();
            int i = 0;
            for (int k = 0; k + 1 < winners.Count; k += 2)
            {
                created.Add(new Match
                {
                    EventId = ev.Id,
                    VenueId = ev.VenueId,
                    TournamentName = ev.Title,
                    Sport = ev.Sport,
                    Venue = ev.Venue,
                    TeamA = winners[k],
                    TeamB = winners[k + 1],
                    MatchDate = FixtureService.Slot(startAt, i++, gapMinutes, perDay),
                    Status = "Scheduled",
                    Stage = stage,
                    RoundNo = round
                });
            }
            _context.Matches.AddRange(created);
            await _context.SaveChangesAsync();

            await NotifyParticipantsAsync(ev, $"{stage} fixtures",
                $"{stage} of \"{ev.Title}\" is set. Check the bracket.", $"FX-{ev.Id}-R{round}");

            TempData["Success"] = $"{stage} created ({created.Count} match{(created.Count > 1 ? "es" : "")}).";
            return RedirectToAction("Index", new { eventId });
        }

        // ------------------------------------------------------------------
        // CLEAR (sirf jab koi match Live ya Completed na ho)
        // ------------------------------------------------------------------
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Clear(int eventId)
        {
            if (string.IsNullOrEmpty(Role)) return RedirectToAction("Login", "Home");

            var ev = _context.Events.FirstOrDefault(e => e.Id == eventId);
            if (ev == null) { TempData["Error"] = "Event not found."; return RedirectToAction("Index"); }
            if (!CanManage(ev)) return RedirectToAction("Login", "Home");

            var fixtures = _context.Matches.Where(m => m.EventId == eventId && m.Stage != null).ToList();
            if (fixtures.Any(m => m.Status == "Live" || m.Status == "Completed"))
            {
                TempData["Error"] = "Fixtures cannot be cleared after a match has started or finished.";
                return RedirectToAction("Index", new { eventId });
            }

            _context.Matches.RemoveRange(fixtures);
            await _context.SaveChangesAsync();
            TempData["Success"] = "Fixtures cleared. You can generate them again.";
            return RedirectToAction("Index", new { eventId });
        }

        // ------------------------------------------------------------------
        // GENERATE REMAINING (for newly registered teams without deleting completed/live matches)
        // ------------------------------------------------------------------
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> GenerateRemaining(int eventId, DateTime startAt, int gapMinutes = 90, int perDay = 4)
        {
            if (string.IsNullOrEmpty(Role)) return RedirectToAction("Login", "Home");

            var ev = _context.Events.FirstOrDefault(e => e.Id == eventId);
            if (ev == null) { TempData["Error"] = "Event not found."; return RedirectToAction("Index"); }
            if (!CanManage(ev)) return RedirectToAction("Login", "Home");

            if (ev.Status != "Approved")
            {
                TempData["Error"] = "Fixtures can only be created for an Approved event.";
                return RedirectToAction("Index", new { eventId });
            }

            var teams = GetEventTeams(eventId);
            if (teams.Count < 2)
            {
                TempData["Error"] = "At least 2 registered teams are required.";
                return RedirectToAction("Index", new { eventId });
            }

            var existingMatches = _context.Matches.Where(m => m.EventId == eventId).ToList();
            var existingPairs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var em in existingMatches)
            {
                if (!string.IsNullOrWhiteSpace(em.TeamA) && !string.IsNullOrWhiteSpace(em.TeamB))
                {
                    existingPairs.Add($"{em.TeamA.Trim()}|{em.TeamB.Trim()}");
                    existingPairs.Add($"{em.TeamB.Trim()}|{em.TeamA.Trim()}");
                }
            }

            if (startAt == default) startAt = DateTime.Now.Date.AddDays(1).Add(ev.EventDate.TimeOfDay);
            gapMinutes = Math.Clamp(gapMinutes, 20, 600);
            perDay = Math.Clamp(perDay, 1, 12);

            int maxRound = existingMatches.Any() ? existingMatches.Max(m => m.RoundNo ?? 0) : 0;
            var created = new List<Match>();
            int idx = 0;

            foreach (var (round, a, b) in FixtureService.RoundRobin(teams))
            {
                if (existingPairs.Contains($"{a.Trim()}|{b.Trim()}")) continue;
                int roundNo = Math.Max(round, maxRound + 1);
                created.Add(new Match
                {
                    EventId = ev.Id,
                    VenueId = ev.VenueId,
                    TournamentName = ev.Title,
                    Sport = ev.Sport,
                    Venue = ev.Venue,
                    TeamA = a,
                    TeamB = b,
                    MatchDate = FixtureService.Slot(startAt, idx++, gapMinutes, perDay),
                    Status = "Scheduled",
                    Stage = $"Round {roundNo}",
                    RoundNo = roundNo
                });
            }

            if (!created.Any())
            {
                TempData["Error"] = "All registered teams already have fixtures scheduled against each other.";
                return RedirectToAction("Index", new { eventId });
            }

            _context.Matches.AddRange(created);
            await _context.SaveChangesAsync();

            await NotifyParticipantsAsync(ev, "New fixtures added",
                $"{created.Count} new matches scheduled for \"{ev.Title}\".", $"FX-REM-{ev.Id}-{DateTime.Now:yyyyMMddHHmm}");

            TempData["Success"] = $"{created.Count} new match(es) added for newly registered teams!";
            return RedirectToAction("Index", new { eventId });
        }

        // ------------------------------------------------------------------
        // SCHEDULE SINGLE MATCH (pick Team A vs Team B manually inside event fixtures)
        // ------------------------------------------------------------------
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ScheduleSingleMatch(int eventId, string teamA, string teamB, DateTime matchDate, string? stage = null)
        {
            if (string.IsNullOrEmpty(Role)) return RedirectToAction("Login", "Home");

            var ev = _context.Events.FirstOrDefault(e => e.Id == eventId);
            if (ev == null) { TempData["Error"] = "Event not found."; return RedirectToAction("Index"); }
            if (!CanManage(ev)) return RedirectToAction("Login", "Home");

            teamA = (teamA ?? "").Trim();
            teamB = (teamB ?? "").Trim();
            if (string.IsNullOrEmpty(teamA) || string.IsNullOrEmpty(teamB))
            {
                TempData["Error"] = "Please select both Team A and Team B.";
                return RedirectToAction("Index", new { eventId });
            }
            if (string.Equals(teamA, teamB, StringComparison.OrdinalIgnoreCase))
            {
                TempData["Error"] = "Team A and Team B cannot be the same team.";
                return RedirectToAction("Index", new { eventId });
            }

            if (matchDate == default) matchDate = DateTime.Now.AddDays(1);

            var existingMatches = _context.Matches.Where(m => m.EventId == eventId).ToList();
            int nextRound = existingMatches.Any() ? Math.Max(1, existingMatches.Max(m => m.RoundNo ?? 0)) : 1;
            var cleanStage = string.IsNullOrWhiteSpace(stage) ? $"Round {nextRound}" : stage.Trim();

            var match = new Match
            {
                EventId = ev.Id,
                VenueId = ev.VenueId,
                TournamentName = ev.Title,
                Sport = ev.Sport,
                Venue = ev.Venue,
                TeamA = teamA,
                TeamB = teamB,
                MatchDate = matchDate,
                Status = "Scheduled",
                Stage = cleanStage,
                RoundNo = nextRound
            };
            _context.Matches.Add(match);
            await _context.SaveChangesAsync();

            await NotifyParticipantsAsync(ev, "New Match Scheduled",
                $"{teamA} vs {teamB} on {matchDate:dd MMM yyyy, hh:mm tt} in \"{ev.Title}\".",
                $"FX-MATCH-{match.Id}");

            TempData["Success"] = $"Match scheduled: {teamA} vs {teamB} ({cleanStage}).";
            return RedirectToAction("Index", new { eventId });
        }

        // ------------------------------------------------------------------
        // Helpers
        // ------------------------------------------------------------------

        // Registered teams (team event) ya players (individual event) ke naam. Duplicate naam par id jod dete hain.
        private List<string> GetEventTeams(int eventId)
        {
            var regs = _context.EventRegistrations.AsNoTracking().Where(r => r.EventId == eventId)
                .OrderBy(r => r.RegisteredAt).ToList();

            var teamIds = regs.Where(r => r.TeamId != null).Select(r => r.TeamId!.Value).ToList();
            var teamNames = _context.Teams.AsNoTracking().Where(t => teamIds.Contains(t.TeamId))
                .ToDictionary(t => t.TeamId, t => t.TeamName);

            var playerIds = regs.Where(r => r.TeamId == null && r.PlayerId != null).Select(r => r.PlayerId!.Value).ToList();
            var playerNames = _context.Players.AsNoTracking().Where(p => playerIds.Contains(p.PlayerId))
                .ToDictionary(p => p.PlayerId, p => p.FullName ?? "Player");

            var raw = new List<(string Name, int Key)>();
            foreach (var r in regs)
            {
                if (r.TeamId != null && teamNames.TryGetValue(r.TeamId.Value, out var tn)) raw.Add((tn, r.TeamId.Value));
                else if (r.TeamId == null && r.PlayerId != null)
                    raw.Add((playerNames.TryGetValue(r.PlayerId.Value, out var pn) ? pn : "Player", r.PlayerId.Value));
            }

            var dup = raw.GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)
                .Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return raw.Select(x => dup.Contains(x.Name) ? $"{x.Name} (#{x.Key})" : x.Name).ToList();
        }

        // Login hue player ki team/naam, taaki fixtures me "tum" highlight ho
        private HashSet<string> GetMyTeamNames(int eventId)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pid = HttpContext.Session.GetInt32("PlayerId");
            if (Role != "Player" || pid == null) return set;

            var me = _context.Players.AsNoTracking().FirstOrDefault(p => p.PlayerId == pid.Value);
            if (me?.FullName != null) set.Add(me.FullName);

            var tids = _context.TeamMembers.AsNoTracking().Where(m => m.PlayerId == pid.Value).Select(m => m.TeamId).ToList();
            foreach (var n in _context.Teams.AsNoTracking().Where(t => tids.Contains(t.TeamId)).Select(t => t.TeamName))
                set.Add(n);
            return set;
        }

        private async Task NotifyParticipantsAsync(Event ev, string title, string message, string key)
        {
            try
            {
                var regs = _context.EventRegistrations.AsNoTracking().Where(r => r.EventId == ev.Id).ToList();
                var teamIds = regs.Where(r => r.TeamId != null).Select(r => r.TeamId!.Value).Distinct().ToList();
                var memberIds = _context.TeamMembers.Where(m => teamIds.Contains(m.TeamId)).Select(m => m.PlayerId).ToList();
                var ids = regs.Where(r => r.PlayerId != null).Select(r => r.PlayerId!.Value).Concat(memberIds).Distinct().ToList();

                var emails = _context.Players.AsNoTracking()
                    .Where(p => ids.Contains(p.PlayerId) && p.Email != null && p.Email != "")
                    .Select(p => p.Email!).Distinct().ToList();

                foreach (var em in emails)
                    await _notify.NotifyAsync(em, title, message, $"/Fixtures/Index?eventId={ev.Id}", "Fixtures", key);
            }
            catch { /* notification fail ho to fixtures phir bhi bane rahenge */ }
        }
    }

    // ---------------- view models ----------------
    public class EventPick
    {
        public Event Event { get; set; } = new Event();
        public int FixtureCount { get; set; }
    }

    public class FixturesVm
    {
        public string Role { get; set; } = "";
        public Event? Event { get; set; }
        public bool CanManage { get; set; }
        public bool HasFixtures { get; set; }
        public bool IsRoundRobin { get; set; }
        public List<string> Teams { get; set; } = new List<string>();
        public List<Match> Fixtures { get; set; } = new List<Match>();
        public List<StandingRow> Standings { get; set; } = new List<StandingRow>();
        public int WinPts { get; set; }
        public int DrawPts { get; set; }
        public int UnrecordedCount { get; set; }
        public HashSet<string> MyTeams { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public int LastRound { get; set; }
        public bool CanAdvance { get; set; }
        public string? AdvanceBlockReason { get; set; }
        public string? Champion { get; set; }
        public bool CanClear { get; set; }
        public DateTime SuggestedStart { get; set; }
        public List<EventPick> Picks { get; set; } = new List<EventPick>();
    }
}
