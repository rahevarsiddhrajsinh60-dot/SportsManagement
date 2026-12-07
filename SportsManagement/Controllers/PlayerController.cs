using Microsoft.AspNetCore.Mvc;
using SportsManagement.Models;
using Microsoft.EntityFrameworkCore;

namespace SportsManagement.Controllers
{
    public class PlayerController : Controller
    {
        private readonly ApplicationDbContext _context;

        public PlayerController(ApplicationDbContext context)
        {
            _context = context;
        }

        // =========================================================
        // HELPERS
        // =========================================================

        // Login hua player: 1) session PlayerId  2) email  3) demo player ka record bana deta hai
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

            if (email == "player@college.edu")
            {
                var demo = new Player { FullName = "Demo Player", Email = email, Role = "Player" };
                _context.Players.Add(demo);
                _context.SaveChanges();
                HttpContext.Session.SetInt32("PlayerId", demo.PlayerId);
                return demo;
            }
            return null;
        }

        // Event-teams jisme player member hai
        private List<int> EventTeamIds(int playerId)
        {
            return _context.TeamMembers
                .Where(m => m.PlayerId == playerId)
                .Select(m => m.TeamId)
                .ToList();
        }

        // Event-teams + purani direct team (Player.TeamId)
        private List<int> AllTeamIds(Player me)
        {
            var ids = EventTeamIds(me.PlayerId);
            if (me.TeamId != null) ids.Add(me.TeamId.Value);
            return ids.Distinct().ToList();
        }

        private List<string> MyTeamNames(Player me)
        {
            var ids = AllTeamIds(me);
            return _context.Teams
                .Where(t => ids.Contains(t.TeamId))
                .Select(t => t.TeamName)
                .ToList();
        }

        private static bool IsMyMatch(Match m, List<string> names)
        {
            return names.Any(n =>
                string.Equals(n, m.TeamA, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(n, m.TeamB, StringComparison.OrdinalIgnoreCase));
        }

        // =========================================================
        // DASHBOARD
        // =========================================================
        public IActionResult Dashboard()
        {
            var me = GetCurrentPlayer();
            if (me == null) return RedirectToAction("Login", "Home");

            var now = DateTime.Now;
            var eventTeamIds = EventTeamIds(me.PlayerId);

            // ---- meri registrations ----
            var regs = _context.EventRegistrations
                .Where(r => r.PlayerId == me.PlayerId ||
                            (r.TeamId != null && eventTeamIds.Contains(r.TeamId.Value)))
                .ToList();

            var evIds = regs.Select(r => r.EventId).Distinct().ToList();
            var myEvents = _context.Events.Where(e => evIds.Contains(e.Id)).ToList()
                .ToDictionary(e => e.Id);

            var teamIds = regs.Where(r => r.TeamId != null).Select(r => r.TeamId!.Value).Distinct().ToList();
            var teams = _context.Teams.Where(t => teamIds.Contains(t.TeamId)).ToList()
                .ToDictionary(t => t.TeamId);

            var upcoming = new List<PlayerEventRow>();
            var history = new List<PlayerEventRow>();
            int pendingCount = 0;
            decimal pendingAmount = 0;
            int activeCount = 0;

            foreach (var r in regs)
            {
                if (!myEvents.TryGetValue(r.EventId, out var ev)) continue;

                Team? team = null;
                if (r.TeamId != null) teams.TryGetValue(r.TeamId.Value, out team);
                bool isOwner = r.TeamId == null || (team != null && team.CaptainPlayerId == me.PlayerId);

                bool isActive = ev.Status == "Approved";
                if (isActive) activeCount++;

                bool canPay = isOwner && r.PaymentStatus == "Pending" && ev.EntryFee > 0 && isActive;
                if (canPay)
                {
                    pendingCount++;
                    pendingAmount += ev.EntryFee;
                }

                if (isActive && ev.EventDate >= now)
                {
                    upcoming.Add(new PlayerEventRow
                    {
                        EventId = ev.Id,
                        Title = ev.Title,
                        Sport = ev.Sport,
                        Venue = ev.Venue,
                        EventDate = ev.EventDate,
                        Deadline = ev.RegistrationDeadline,
                        ParticipationType = ev.ParticipationType,
                        EntryFee = ev.EntryFee,
                        TeamName = team?.TeamName,
                        PaymentStatus = r.PaymentStatus,
                        CanPay = canPay
                    });
                }
                else if (ev.Status == "Completed" || ev.Status == "Cancelled" || (isActive && ev.EventDate < now))
                {
                    // Purane events: ho chuke, cancel hue ya date nikal gayi
                    history.Add(new PlayerEventRow
                    {
                        EventId = ev.Id,
                        Title = ev.Title,
                        Sport = ev.Sport,
                        Venue = ev.Venue,
                        EventDate = ev.EventDate,
                        Deadline = ev.RegistrationDeadline,
                        ParticipationType = ev.ParticipationType,
                        EntryFee = ev.EntryFee,
                        TeamName = team?.TeamName,
                        PaymentStatus = r.PaymentStatus,
                        EventStatus = ev.Status == "Approved" ? "Played" : ev.Status
                    });
                }
            }
            upcoming = upcoming.OrderBy(x => x.EventDate).ToList();
            history = history.OrderByDescending(x => x.EventDate).Take(5).ToList();

            // ---- recommended events ----
            var open = _context.Events
                .Where(e => e.Status == "Approved" && e.RegistrationDeadline > now)
                .ToList();
            var openIds = open.Select(e => e.Id).ToList();
            var filled = _context.EventRegistrations
                .Where(r => openIds.Contains(r.EventId))
                .Select(r => r.EventId)
                .ToList()
                .GroupBy(x => x)
                .ToDictionary(g => g.Key, g => g.Count());
            var joinedIds = new HashSet<int>(evIds);

            var recommended = open
                .Where(e => !joinedIds.Contains(e.Id) &&
                            (filled.ContainsKey(e.Id) ? filled[e.Id] : 0) < e.MaxParticipants)
                .OrderByDescending(e => string.Equals(e.Sport, me.Sport, StringComparison.OrdinalIgnoreCase))
                .ThenBy(e => e.EventDate)
                .Take(4)
                .Select(e => new PlayerEventRow
                {
                    EventId = e.Id,
                    Title = e.Title,
                    Sport = e.Sport,
                    Venue = e.Venue,
                    EventDate = e.EventDate,
                    Deadline = e.RegistrationDeadline,
                    ParticipationType = e.ParticipationType,
                    EntryFee = e.EntryFee,
                    Filled = filled.ContainsKey(e.Id) ? filled[e.Id] : 0,
                    Max = e.MaxParticipants,
                    MatchesMySport = string.Equals(e.Sport, me.Sport, StringComparison.OrdinalIgnoreCase)
                })
                .ToList();

            // ---- matches / results meri teams ke ----
            var names = MyTeamNames(me);
            var myMatches = _context.Matches.ToList().Where(m => IsMyMatch(m, names)).ToList();

            var liveMatches = myMatches
                .Where(m => m.Status == "Live")
                .OrderBy(m => m.MatchDate ?? DateTime.MaxValue)
                .ToList();

            var upcomingMatches = myMatches
                .Where(m => m.Status != "Completed" && m.Status != "Live")
                .OrderBy(m => m.MatchDate ?? DateTime.MaxValue)
                .Take(3)
                .ToList();
            var recentResults = myMatches
                .Where(m => m.Status == "Completed")
                .OrderByDescending(m => m.MatchDate ?? DateTime.MinValue)
                .Take(3)
                .ToList();

            // ---- meri performance (MatchPlayerStat se) ----
            var myStats = _context.MatchPlayerStats
                .Where(s => s.PlayerId == me.PlayerId && s.StatName != "Out")
                .ToList();
            var statTotals = myStats
                .GroupBy(s => s.StatName)
                .ToDictionary(g => g.Key, g => g.Sum(x => x.StatValue));
            int matchesPlayed = myStats.Select(s => s.MatchId)
                .Concat(myMatches.Where(m => m.Status == "Completed").Select(m => m.Id))
                .Distinct().Count();

            var lastStats = myStats.OrderByDescending(s => s.CreatedAt).Take(5).ToList();
            var logMatchIds = lastStats.Select(s => s.MatchId).Distinct().ToList();
            var logMatches = _context.Matches.Where(m => logMatchIds.Contains(m.Id)).ToList()
                .ToDictionary(m => m.Id);
            var statLog = lastStats.Select(s => new PlayerStatLogRow
            {
                MatchId = s.MatchId,
                MatchTitle = logMatches.TryGetValue(s.MatchId, out var lm) ? (lm.TeamA + " vs " + lm.TeamB) : "Match",
                StatName = s.StatName,
                StatValue = s.StatValue,
                Date = s.CreatedAt
            }).ToList();

            var vm = new PlayerDashboardVm
            {
                Me = me,
                LiveMatches = liveMatches,
                Stats = statTotals,
                MatchesPlayed = matchesPlayed,
                StatLog = statLog,
                History = history,
                ActiveRegistrations = activeCount,
                UpcomingCount = upcoming.Count,
                PendingPayCount = pendingCount,
                PendingPayAmount = pendingAmount,
                TeamsCount = AllTeamIds(me).Count,
                Upcoming = upcoming.Take(4).ToList(),
                Recommended = recommended,
                UpcomingMatches = upcomingMatches,
                RecentResults = recentResults,
                MyTeamNames = names,
                Notifications = _context.Notifications
                    .Where(n => n.UserEmail == (me.Email ?? ""))
                    .OrderByDescending(n => n.CreatedAt)
                    .Take(3)
                    .ToList()
            };
            return View(vm);
        }

        // =========================================================
        // MY TEAMS
        // =========================================================
        public IActionResult MyTeams()
        {
            var me = GetCurrentPlayer();
            if (me == null) return RedirectToAction("Login", "Home");

            var ids = AllTeamIds(me);
            var teams = _context.Teams.Where(t => ids.Contains(t.TeamId)).ToList();

            var members = _context.TeamMembers.Where(m => ids.Contains(m.TeamId)).ToList();
            var legacyPlayers = _context.Players.Where(p => p.TeamId != null && ids.Contains(p.TeamId.Value)).ToList();

            var allPlayerIds = members.Select(m => m.PlayerId).Distinct().ToList();
            var players = _context.Players.Where(p => allPlayerIds.Contains(p.PlayerId)).ToList()
                .ToDictionary(p => p.PlayerId);

            var evIds = teams.Where(t => t.EventId != null).Select(t => t.EventId!.Value).Distinct().ToList();
            var events = _context.Events.Where(e => evIds.Contains(e.Id)).ToList()
                .ToDictionary(e => e.Id);

            var payStatus = _context.EventRegistrations
                .Where(r => r.TeamId != null && ids.Contains(r.TeamId.Value))
                .ToList()
                .GroupBy(r => r.TeamId!.Value)
                .ToDictionary(g => g.Key, g => g.First().PaymentStatus);

            var cards = new List<PlayerTeamCard>();
            foreach (var t in teams)
            {
                var card = new PlayerTeamCard
                {
                    TeamId = t.TeamId,
                    TeamName = t.TeamName,
                    IsCaptain = t.CaptainPlayerId == me.PlayerId,
                    EventId = t.EventId
                };

                if (t.EventId != null && events.TryGetValue(t.EventId.Value, out var ev))
                {
                    card.EventTitle = ev.Title;
                    card.Sport = ev.Sport;
                    card.EventDate = ev.EventDate;
                }
                if (payStatus.TryGetValue(t.TeamId, out var ps)) card.PaymentStatus = ps;

                foreach (var m in members.Where(x => x.TeamId == t.TeamId))
                {
                    players.TryGetValue(m.PlayerId, out var p);
                    bool cap = t.CaptainPlayerId == m.PlayerId;
                    card.Members.Add((p?.FullName ?? "Player") + (cap ? " (Captain)" : ""));
                }
                foreach (var p in legacyPlayers.Where(x => x.TeamId == t.TeamId))
                {
                    var label = p.FullName ?? "Player";
                    if (!card.Members.Any(x => x.StartsWith(label)))
                        card.Members.Add(label);
                }
                if (card.Members.Count == 0 && !string.IsNullOrEmpty(t.CoachName))
                    card.Members.Add(t.CoachName + " (Captain)");

                cards.Add(card);
            }

            return View(cards.OrderBy(c => c.EventDate ?? DateTime.MaxValue).ToList());
        }

        // =========================================================
        // MATCHES & RESULTS
        // =========================================================
        public IActionResult Matches(string? scope)
        {
            var me = GetCurrentPlayer();
            if (me == null) return RedirectToAction("Login", "Home");

            var names = MyTeamNames(me);
            bool all = scope == "all";

            var list = _context.Matches.ToList()
                .Where(m => m.Status != "Completed")
                .Where(m => all || IsMyMatch(m, names))
                .OrderBy(m => m.MatchDate ?? DateTime.MaxValue)
                .ToList();

            var matchIds = list.Select(m => m.Id).ToList();
            var myStats = _context.MatchPlayerStats
                .Where(s => s.PlayerId == me.PlayerId && s.StatName != "Out" && matchIds.Contains(s.MatchId))
                .ToList()
                .GroupBy(s => s.MatchId)
                .ToDictionary(g => g.Key, g => g.ToList());

            return View(new PlayerMatchesVm
            {
                Items = list,
                All = all,
                MyTeamNames = names,
                MyStatsByMatch = myStats
            });
        }

        public IActionResult Results(string? scope)
        {
            var me = GetCurrentPlayer();
            if (me == null) return RedirectToAction("Login", "Home");

            var names = MyTeamNames(me);
            bool all = scope == "all";

            var list = _context.Matches.ToList()
                .Where(m => m.Status == "Completed")
                .Where(m => all || IsMyMatch(m, names))
                .OrderByDescending(m => m.MatchDate ?? DateTime.MinValue)
                .ToList();

            var matchIds = list.Select(m => m.Id).ToList();
            var myStats = _context.MatchPlayerStats
                .Where(s => s.PlayerId == me.PlayerId && s.StatName != "Out" && matchIds.Contains(s.MatchId))
                .ToList()
                .GroupBy(s => s.MatchId)
                .ToDictionary(g => g.Key, g => g.ToList());

            var allMatchStatCounts = _context.MatchPlayerStats
                .Where(s => matchIds.Contains(s.MatchId))
                .Select(s => s.MatchId)
                .ToList()
                .GroupBy(id => id)
                .ToDictionary(g => g.Key, g => g.Count());

            return View(new PlayerMatchesVm
            {
                Items = list,
                All = all,
                MyTeamNames = names,
                MyStatsByMatch = myStats,
                MatchStatCounts = allMatchStatCounts
            });
        }

        // =========================================================
        // PLAYER SEARCH + OTHER PLAYER'S PROFILE
        // Email / mobile / DOB / password are never shared.
        // =========================================================
        private Dictionary<int, string> TeamLabels(List<Player> players)
        {
            var ids = players.Select(p => p.PlayerId).ToList();
            var members = _context.TeamMembers.Where(m => ids.Contains(m.PlayerId)).ToList();
            var teamIds = members.Select(m => m.TeamId)
                .Concat(players.Where(p => p.TeamId != null).Select(p => p.TeamId!.Value))
                .Distinct().ToList();
            var names = _context.Teams.Where(t => teamIds.Contains(t.TeamId))
                .ToDictionary(t => t.TeamId, t => t.TeamName);

            var result = new Dictionary<int, string>();
            foreach (var pl in players)
            {
                var tids = members.Where(m => m.PlayerId == pl.PlayerId).Select(m => m.TeamId).ToList();
                if (pl.TeamId != null) tids.Add(pl.TeamId.Value);
                var list = tids.Distinct().Where(i => names.ContainsKey(i)).Select(i => names[i]).ToList();
                if (list.Any()) result[pl.PlayerId] = string.Join(", ", list.Take(2));
            }
            return result;
        }

        // JSON used by the search box on the Dashboard
        [HttpGet]
        public IActionResult Search(string? q)
        {
            var me = GetCurrentPlayer();
            if (me == null) return Unauthorized();

            q = (q ?? "").Trim();
            if (q.Length == 0) return Json(new List<PlayerSearchItem>());

            var teamIds = _context.Teams.Where(t => t.TeamName.Contains(q)).Select(t => t.TeamId).ToList();
            var byTeam = _context.TeamMembers.Where(m => teamIds.Contains(m.TeamId)).Select(m => m.PlayerId).ToList();

            var found = _context.Players
                .Where(p => (p.FullName != null && p.FullName.Contains(q))
                         || (p.Sport != null && p.Sport.Contains(q))
                         || (p.TeamId != null && teamIds.Contains(p.TeamId.Value))
                         || byTeam.Contains(p.PlayerId))
                .OrderBy(p => p.FullName)
                .Take(30)
                .ToList();

            var labels = TeamLabels(found);
            var items = found.Select(p => new PlayerSearchItem
            {
                Id = p.PlayerId,
                Name = string.IsNullOrWhiteSpace(p.FullName) ? "Unnamed player" : p.FullName!,
                Sport = p.Sport,
                Team = labels.TryGetValue(p.PlayerId, out var t) ? t : null,
                IsMe = p.PlayerId == me.PlayerId
            }).ToList();

            return Json(items);
        }

        // Read-only profile of any player: /Player/ViewProfile/5
        [HttpGet]
        public IActionResult ViewProfile(int id)
        {
            var role = HttpContext.Session.GetString("Role") ?? "";
            if (string.IsNullOrEmpty(role)) return RedirectToAction("Login", "Home");

            var me = role == "Player" ? GetCurrentPlayer() : null;
            if (role == "Player" && me == null) return RedirectToAction("Login", "Home");

            var player = _context.Players.FirstOrDefault(p => p.PlayerId == id);
            if (player == null) return NotFound();

            var eventTeamIds = EventTeamIds(id);
            var eventsJoined = _context.EventRegistrations
                .Where(r => r.PlayerId == id || (r.TeamId != null && eventTeamIds.Contains(r.TeamId.Value)))
                .Select(r => r.EventId)
                .Distinct()
                .Count();

            var statRows = _context.MatchPlayerStats
                .Where(s => s.PlayerId == id)
                .OrderByDescending(s => s.CreatedAt)
                .ToList();

            var statTotals = statRows
                .Where(s => !string.Equals(s.StatName, "Out", StringComparison.OrdinalIgnoreCase))
                .GroupBy(s => s.StatName)
                .ToDictionary(g => g.Key, g => g.Sum(x => x.StatValue));

            var matchIds = statRows.Select(s => s.MatchId).Distinct().ToList();
            var matchLookup = _context.Matches
                .Where(m => matchIds.Contains(m.Id))
                .ToList()
                .ToDictionary(m => m.Id);

            var statLog = statRows.Select(s =>
            {
                matchLookup.TryGetValue(s.MatchId, out var mt);
                return new PlayerStatLogRow
                {
                    MatchId = s.MatchId,
                    MatchTitle = mt != null ? $"{mt.TeamA} vs {mt.TeamB}" : $"Match #{s.MatchId}",
                    StatName = s.StatName,
                    StatValue = s.StatValue,
                    Date = mt?.MatchDate ?? s.CreatedAt
                };
            }).ToList();

            // Doosre player ka profile: email, mobile, DOB, password kabhi nahi bhejte (view kuch bhi print kare)
            var vm = new PlayerPublicVm
            {
                P = new Player
                {
                    PlayerId = player.PlayerId,
                    FullName = player.FullName,
                    Sport = player.Sport,
                    Role = player.Role,
                    Gender = player.Gender,
                    TeamId = player.TeamId,
                    TotalRuns = player.TotalRuns,
                    TotalWickets = player.TotalWickets,
                    MatchesPlayed = player.MatchesPlayed
                },
                IsMe = me != null && player.PlayerId == me.PlayerId,
                EventsJoined = eventsJoined,
                StatTotals = statTotals,
                StatLog = statLog
            };
            if (TeamLabels(new List<Player> { player }).TryGetValue(id, out var names))
                vm.Teams = names.Split(", ", StringSplitOptions.RemoveEmptyEntries).ToList();

            return View(vm);
        }

        // =========================================================
        // PLAYER DIRECTORY: search + filters (koi contact detail nahi)
        // =========================================================
        [HttpGet]
        public IActionResult Directory(string? q, string? sport, string? role, string? team, string? sort, int page = 1)
        {
            var me = GetCurrentPlayer();
            if (me == null) return RedirectToAction("Login", "Home");

            q = (q ?? "").Trim();
            sport = (sport ?? "").Trim();
            role = (role ?? "").Trim();
            team = (team ?? "").Trim();
            sort = (sort ?? "name").Trim().ToLower();
            if (page < 1) page = 1;

            var query = _context.Players.AsNoTracking()
                .Where(p => p.FullName != null && p.FullName != "");

            if (q.Length > 0) query = query.Where(p => p.FullName!.Contains(q));
            if (sport.Length > 0) query = query.Where(p => p.Sport == sport);
            if (role.Length > 0) query = query.Where(p => p.Role == role);
            if (team.Length > 0)
            {
                var tIds = _context.Teams.Where(t => t.TeamName == team).Select(t => t.TeamId).ToList();
                var byMember = _context.TeamMembers.Where(m => tIds.Contains(m.TeamId)).Select(m => m.PlayerId).ToList();
                query = query.Where(p => (p.TeamId != null && tIds.Contains(p.TeamId.Value)) || byMember.Contains(p.PlayerId));
            }

            query = sort == "runs" ? query.OrderByDescending(p => p.TotalRuns).ThenBy(p => p.FullName)
                  : sort == "wickets" ? query.OrderByDescending(p => p.TotalWickets).ThenBy(p => p.FullName)
                  : query.OrderBy(p => p.FullName);

            const int pageSize = 12;
            int total = query.Count();
            int pages = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
            if (page > pages) page = pages;

            var found = query.Skip((page - 1) * pageSize).Take(pageSize).ToList();
            var labels = TeamLabels(found);

            var vm = new PlayerDirectoryVm
            {
                Q = q, Sport = sport, Role = role, Team = team, Sort = sort,
                Page = page, Pages = pages, Total = total,
                Items = found.Select(p => new PlayerDirectoryCard
                {
                    Id = p.PlayerId,
                    Name = p.FullName!,
                    Sport = p.Sport,
                    Role = p.Role,
                    Teams = labels.TryGetValue(p.PlayerId, out var tl) ? tl : null,
                    Runs = p.TotalRuns,
                    Wickets = p.TotalWickets,
                    IsMe = p.PlayerId == me.PlayerId
                }).ToList(),
                Sports = _context.Players.Where(p => p.Sport != null && p.Sport != "")
                    .Select(p => p.Sport!).Distinct().OrderBy(s => s).ToList(),
                Roles = _context.Players.Where(p => p.Role != null && p.Role != "")
                    .Select(p => p.Role!).Distinct().OrderBy(s => s).ToList(),
                Teams = _context.Teams.Select(t => t.TeamName).Distinct().OrderBy(s => s).Take(100).ToList()
            };
            return View(vm);
        }

        // =========================================================
        // PROFILE
        // =========================================================
        [HttpGet]
        public IActionResult Profile()
        {
            var me = GetCurrentPlayer();
            if (me == null) return RedirectToAction("Login", "Home");

            FillProfileStats(me);
            return View(me);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Profile(string? fullName, string? sport, string? role, string? gender, DateTime? dob)
        {
            var me = GetCurrentPlayer();
            if (me == null) return RedirectToAction("Login", "Home");

            fullName = (fullName ?? "").Trim();
            if (fullName.Length < 2 || fullName.Length > 80)
            {
                TempData["Error"] = "Name must be between 2 and 80 characters.";
                return RedirectToAction("Profile");
            }
            if (dob != null && (dob.Value > DateTime.Today || dob.Value.Year < 1950))
            {
                TempData["Error"] = "Please enter a valid date of birth.";
                return RedirectToAction("Profile");
            }

            me.FullName = fullName;
            me.Sport = string.IsNullOrWhiteSpace(sport) ? null : sport.Trim();
            me.Role = string.IsNullOrWhiteSpace(role) ? "Player" : role.Trim();
            me.Gender = string.IsNullOrWhiteSpace(gender) ? null : gender.Trim();
            me.DateOfBirth = dob;
            _context.SaveChanges();

            HttpContext.Session.SetString("PlayerName", fullName);
            TempData["Success"] = "Profile updated.";
            return RedirectToAction("Profile");
        }

        private void FillProfileStats(Player me)
        {
            var eventTeamIds = EventTeamIds(me.PlayerId);
            var regs = _context.EventRegistrations
                .Where(r => r.PlayerId == me.PlayerId ||
                            (r.TeamId != null && eventTeamIds.Contains(r.TeamId.Value)))
                .ToList();

            var evIds = regs.Select(r => r.EventId).Distinct().ToList();
            ViewBag.EventsJoined = evIds.Count;
            ViewBag.EventsCompleted = _context.Events.Count(e => evIds.Contains(e.Id) && e.Status == "Completed");
            ViewBag.TotalPaid = regs.Where(r => r.PlayerId == me.PlayerId && r.PaymentStatus == "Paid")
                .Select(r => r.AmountPaid).ToList().Sum();
        }
    }

    // ---------------- view models ----------------
    public class PlayerEventRow
    {
        public int EventId { get; set; }
        public string Title { get; set; } = "";
        public string Sport { get; set; } = "";
        public string Venue { get; set; } = "";
        public DateTime EventDate { get; set; }
        public DateTime Deadline { get; set; }
        public string ParticipationType { get; set; } = "";
        public decimal EntryFee { get; set; }
        public string? TeamName { get; set; }
        public string? PaymentStatus { get; set; }
        public bool CanPay { get; set; }
        public int Filled { get; set; }
        public int Max { get; set; }
        public bool MatchesMySport { get; set; }
        public string? EventStatus { get; set; }   // Played / Completed / Cancelled (history ke liye)
    }

    public class PlayerStatLogRow
    {
        public int MatchId { get; set; }
        public string MatchTitle { get; set; } = "";
        public string StatName { get; set; } = "";
        public int StatValue { get; set; }
        public DateTime Date { get; set; }
    }

    public class PlayerDashboardVm
    {
        public Player Me { get; set; } = new Player();
        public int ActiveRegistrations { get; set; }
        public int UpcomingCount { get; set; }
        public int PendingPayCount { get; set; }
        public decimal PendingPayAmount { get; set; }
        public int TeamsCount { get; set; }
        public List<PlayerEventRow> Upcoming { get; set; } = new List<PlayerEventRow>();
        public List<PlayerEventRow> Recommended { get; set; } = new List<PlayerEventRow>();
        public List<Match> LiveMatches { get; set; } = new List<Match>();
        public Dictionary<string, int> Stats { get; set; } = new Dictionary<string, int>();
        public int MatchesPlayed { get; set; }
        public List<PlayerStatLogRow> StatLog { get; set; } = new List<PlayerStatLogRow>();
        public List<PlayerEventRow> History { get; set; } = new List<PlayerEventRow>();
        public List<Match> UpcomingMatches { get; set; } = new List<Match>();
        public List<Match> RecentResults { get; set; } = new List<Match>();
        public List<string> MyTeamNames { get; set; } = new List<string>();
        public List<Notification> Notifications { get; set; } = new List<Notification>();
    }

    public class PlayerTeamCard
    {
        public int TeamId { get; set; }
        public string TeamName { get; set; } = "";
        public bool IsCaptain { get; set; }
        public int? EventId { get; set; }
        public string? EventTitle { get; set; }
        public string? Sport { get; set; }
        public DateTime? EventDate { get; set; }
        public string? PaymentStatus { get; set; }
        public List<string> Members { get; set; } = new List<string>();
    }

    public class PlayerMatchesVm
    {
        public List<Match> Items { get; set; } = new List<Match>();
        public bool All { get; set; }
        public List<string> MyTeamNames { get; set; } = new List<string>();
        public Dictionary<int, List<MatchPlayerStat>> MyStatsByMatch { get; set; } = new Dictionary<int, List<MatchPlayerStat>>();
        public Dictionary<int, int> MatchStatCounts { get; set; } = new Dictionary<int, int>();
    }

    public class PlayerSearchItem
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string? Sport { get; set; }
        public string? Team { get; set; }
        public bool IsMe { get; set; }
    }

    public class PlayerPublicVm
    {
        public Player P { get; set; } = new Player();
        public bool IsMe { get; set; }
        public int EventsJoined { get; set; }
        public List<string> Teams { get; set; } = new List<string>();
        public Dictionary<string, int> StatTotals { get; set; } = new Dictionary<string, int>();
        public List<PlayerStatLogRow> StatLog { get; set; } = new List<PlayerStatLogRow>();
    }

    public class PlayerDirectoryCard
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string? Sport { get; set; }
        public string? Role { get; set; }
        public string? Teams { get; set; }
        public int Runs { get; set; }
        public int Wickets { get; set; }
        public bool IsMe { get; set; }
    }

    public class PlayerDirectoryVm
    {
        public string Q { get; set; } = "";
        public string Sport { get; set; } = "";
        public string Role { get; set; } = "";
        public string Team { get; set; } = "";
        public string Sort { get; set; } = "name";
        public int Page { get; set; } = 1;
        public int Pages { get; set; } = 1;
        public int Total { get; set; }
        public List<PlayerDirectoryCard> Items { get; set; } = new List<PlayerDirectoryCard>();
        public List<string> Sports { get; set; } = new List<string>();
        public List<string> Roles { get; set; } = new List<string>();
        public List<string> Teams { get; set; } = new List<string>();
    }
}
