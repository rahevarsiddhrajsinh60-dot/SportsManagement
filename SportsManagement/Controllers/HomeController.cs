using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SportsManagement.Models;
using SportsManagement.Services;

namespace SportsManagement.Controllers
{
    public class HomeController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly ILogger<HomeController> _logger;
        private readonly OtpService _otp;
        private readonly INotificationService _notify;

        public HomeController(ApplicationDbContext context, ILogger<HomeController> logger,
                              OtpService otp, INotificationService notify)
        {
            _context = context;
            _logger = logger;
            _otp = otp;
            _notify = notify;
        }

        // ---------------------------------------------------------
        // 1. ADMIN DASHBOARD (INDEX) - FAIL-SAFE
        // ---------------------------------------------------------
        public IActionResult Index()
        {
            try
            {
                ViewBag.TotalPlayers = _context.Players.Count();
                ViewBag.TotalTeams = _context.Teams.Count();
                ViewBag.UpcomingMatches = _context.Matches.Count(m => m.Status == "Scheduled");

                var recentPlayers = _context.Players.Include(p => p.Team).ToList();
                return View(recentPlayers);
            }
            catch (Exception)
            {
                // Agar database lock ya table missing ho, tab bhi page crash nahi hoga
                ViewBag.TotalPlayers = 0;
                ViewBag.TotalTeams = 0;
                ViewBag.UpcomingMatches = 0;
                return View(new List<Player>());
            }
        }

        // ---------------------------------------------------------
        // 2. PLAYER CRUD OPERATIONS
        // ---------------------------------------------------------
        [HttpGet]
        public IActionResult AddPlayer()
        {
            try { ViewBag.Teams = _context.Teams.ToList(); }
            catch { ViewBag.Teams = new List<Team>(); }
            return View();
        }

        [HttpPost]
        public IActionResult AddPlayer(Player player)
        {
            try
            {
                _context.Players.Add(player);
                _context.SaveChanges();
            }
            catch { }
            return RedirectToAction("Index");
        }

        [HttpGet]
        public IActionResult EditPlayer(int id)
        {
            try
            {
                var player = _context.Players.Find(id);
                if (player == null) return NotFound();

                ViewBag.Teams = _context.Teams.ToList();
                return View(player);
            }
            catch { return RedirectToAction("Index"); }
        }

        [HttpPost]
        public IActionResult EditPlayer(Player player)
        {
            try
            {
                _context.Players.Update(player);
                _context.SaveChanges();
            }
            catch { }
            return RedirectToAction("Index");
        }

        public IActionResult DeletePlayer(int id)
        {
            try
            {
                var player = _context.Players.Find(id);
                if (player != null)
                {
                    _context.Players.Remove(player);
                    _context.SaveChanges();
                }
            }
            catch { }
            return RedirectToAction("Index");
        }

        // ---------------------------------------------------------
        // 3. TEAM CRUD OPERATIONS
        // ---------------------------------------------------------
        [HttpGet]
        public IActionResult AddTeam() => View();

        [HttpPost]
        public IActionResult AddTeam(Team team)
        {
            try
            {
                if (ModelState.IsValid)
                {
                    _context.Teams.Add(team);
                    _context.SaveChanges();
                    return RedirectToAction("Teams");
                }
            }
            catch { }
            return View(team);
        }

        // ---------------------------------------------------------
        // 4. AUTHENTICATION, PHONE OTP, REGISTRATION & LOGOUT
        // ---------------------------------------------------------
        [HttpGet]
        public IActionResult Login() => View();

        // Email + password login (Admin / Organizer / Player)
        [HttpPost]
        public IActionResult Login(string email, string password)
        {
            if (email == "admin@college.edu" && password == "admin123")
            {
                HttpContext.Session.SetString("Role", "Admin");
                HttpContext.Session.SetString("UserEmail", email);
                return RedirectToAction("Index");
            }

            if (email == "organizer@college.edu" && password == "organizer123")
            {
                HttpContext.Session.SetString("Role", "Organizer");
                HttpContext.Session.SetString("OrganizerName", "Demo Organizer");
                HttpContext.Session.SetString("UserEmail", email);
                return RedirectToAction("OrganizerDashboard");
            }

            if (email == "player@college.edu" && password == "player123")
            {
                HttpContext.Session.SetString("Role", "Player");
                HttpContext.Session.SetString("PlayerName", "Demo Player");
                HttpContext.Session.SetString("UserEmail", email);
                return RedirectToAction("PlayerDashboard");
            }

            // Database me registered player check
            try
            {
                var player = _context.Players.FirstOrDefault(p => p.Email == email && p.Password == password);
                if (player != null)
                {
                    HttpContext.Session.SetString("Role", "Player");
                    HttpContext.Session.SetInt32("PlayerId", player.PlayerId);
                    HttpContext.Session.SetString("PlayerName", player.FullName ?? "Player");
                    HttpContext.Session.SetString("UserEmail", player.Email ?? email);
                    return RedirectToAction("PlayerDashboard");
                }
            }
            catch { }

            ViewBag.Error = "Invalid Email or Password!";
            return View();
        }

        // Converts "98765 43210", "+91 9876543210", "919876543210" -> "9876543210"
        // Returns null when the number is not a valid 10-digit Indian mobile number.
        private static string? NormalizeMobile(string? input)
        {
            if (string.IsNullOrWhiteSpace(input)) return null;

            var digits = new string(input.Where(char.IsDigit).ToArray());
            if (digits.Length == 12 && digits.StartsWith("91")) digits = digits.Substring(2);

            return (digits.Length == 10 && "6789".Contains(digits[0])) ? digits : null;
        }

        // STEP 1 of OTP login: user enters mobile number -> OTP is generated
        [HttpPost]
        public async Task<IActionResult> SendOtp(string mobile)
        {
            try
            {
                var m = NormalizeMobile(mobile);
                if (m == null)
                    return Json(new { success = false, message = "Enter a valid 10-digit mobile number." });

                // NOTE: "Coaches" table = Organizers (table ka naam abhi nahi badla, migration safe rakhne ke liye)
                var isRegistered = await _context.Coaches.AnyAsync(c => c.Mobile == m && c.IsActive)
                                || await _context.Players.AnyAsync(p => p.Mobile == m);

                string? demoCode = null;
                string? demoMessage = null;
                if (isRegistered)
                {
                    var result = await _otp.SendAsync(m);
                    if (!result.ok)
                        return Json(new { success = false, message = result.message });

                    demoCode = result.demoCode;      // only filled in Development + DemoMode
                    demoMessage = result.message;
                }

                // Same reply for registered and unregistered numbers (except in Development)
                return Json(new
                {
                    success = true,
                    message = demoMessage != null && (demoCode != null || HttpContext.RequestServices.GetRequiredService<IWebHostEnvironment>().IsDevelopment())
                                ? demoMessage
                                : "If this number is registered, an OTP has been sent.",
                    demoOtp = demoCode
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SendOtp failed");
                return Json(new { success = false, message = ErrorText(ex) });
            }
        }

        // STEP 2 of OTP login: user enters OTP -> login as Organizer or Player
        [HttpPost]
        public async Task<IActionResult> VerifyOtp(string mobile, string otp)
        {
            try
            {
                var m = NormalizeMobile(mobile);
                if (m == null || string.IsNullOrWhiteSpace(otp))
                    return Json(new { success = false, message = "Invalid request." });

                // "coach" variable = Organizer record (Coaches table)
                var coach = await _context.Coaches.FirstOrDefaultAsync(c => c.Mobile == m && c.IsActive);
                Player? player = null;
                if (coach == null)
                    player = await _context.Players.FirstOrDefaultAsync(p => p.Mobile == m);

                if ((coach == null && player == null) || !await _otp.VerifyAsync(m, otp.Trim()))
                    return Json(new { success = false, message = "Invalid or expired OTP." });

                HttpContext.Session.Clear();

                if (coach != null)
                {
                    HttpContext.Session.SetString("Role", "Organizer");
                    HttpContext.Session.SetInt32("OrganizerId", coach.CoachId);
                    HttpContext.Session.SetString("OrganizerName", coach.FullName);
                    // TODO: agar Coach model mein Email property hai to yahan coach.Email use karo
                    HttpContext.Session.SetString("UserEmail", "organizer@college.edu");
                    return Json(new { success = true, redirectUrl = Url.Action("OrganizerDashboard") });
                }

                HttpContext.Session.SetString("Role", "Player");
                HttpContext.Session.SetInt32("PlayerId", player!.PlayerId);
                HttpContext.Session.SetString("PlayerName", player.FullName ?? "Player");
                HttpContext.Session.SetString("UserEmail", player.Email ?? "");
                return Json(new { success = true, redirectUrl = Url.Action("PlayerDashboard") });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "VerifyOtp failed");
                return Json(new { success = false, message = ErrorText(ex) });
            }
        }

        // In Development the real error is shown on the page; in production only a generic text
        private string ErrorText(Exception ex)
        {
            var isDev = HttpContext.RequestServices.GetRequiredService<IWebHostEnvironment>().IsDevelopment();
            return isDev ? "Server error: " + ex.Message : "Something went wrong. Please try again.";
        }

        [HttpPost]
        public IActionResult Register(string fullName, string email, string mobile, DateTime dob, string gender, string sport, string password)
        {
            var m = NormalizeMobile(mobile);
            if (m == null)
            {
                ViewBag.Error = "Enter a valid 10-digit mobile number.";
                return View("Login");
            }

            try
            {
                if (_context.Players.Any(p => p.Mobile == m))
                {
                    ViewBag.Error = "This mobile number is already registered.";
                    return View("Login");
                }

                var newPlayer = new Player
                {
                    FullName = fullName,
                    Email = email,
                    Mobile = m,
                    DateOfBirth = dob,
                    Gender = gender,
                    Sport = sport,
                    Password = password,
                    Role = "Player"
                };

                _context.Players.Add(newPlayer);
                _context.SaveChanges();

                ViewBag.Message = "Account created successfully! You can now log in.";
            }
            catch
            {
                ViewBag.Error = "Registration failed. Please try again.";
            }

            return View("Login");
        }

        // --- LOGOUT ACTION: session clear karke PublicHome par redirect karega ---
        public IActionResult Logout()
        {
            HttpContext.Session.Clear();
            return RedirectToAction("PublicHome");
        }

        // ---------------------------------------------------------
        // 5. ROLE DASHBOARDS (login required)
        // ---------------------------------------------------------
        public IActionResult PlayerDashboard()
        {
            if (HttpContext.Session.GetString("Role") != "Player")
                return RedirectToAction("Login");

            ViewBag.PlayerName = HttpContext.Session.GetString("PlayerName") ?? "Player";
            ViewBag.MatchesPlayed = 14;
            ViewBag.TotalRuns = 382;
            ViewBag.TotalWickets = 12;

            try
            {
                ViewBag.AllPlayers = _context.Players.Include(p => p.Team).ToList();
                ViewBag.AllTeams = _context.Teams.ToList();
                ViewBag.AllMatches = _context.Matches.ToList();
            }
            catch
            {
                ViewBag.AllPlayers = new List<Player>();
                ViewBag.AllTeams = new List<Team>();
                ViewBag.AllMatches = new List<Match>();
            }
            return View();
        }

        // Organizer dashboard: sirf apne events, registrations aur collection dikhata hai
        public IActionResult OrganizerDashboard()
        {
            if (HttpContext.Session.GetString("Role") != "Organizer")
                return RedirectToAction("Login");

            ViewBag.OrganizerName = HttpContext.Session.GetString("OrganizerName") ?? "Organizer";

            var orgEmail = HttpContext.Session.GetString("UserEmail") ?? "";
            ViewBag.OrganizerEmail = orgEmail;

            try
            {
                var myEvents = _context.Events
                    .Where(e => e.OrganizerEmail == orgEmail)
                    .OrderByDescending(e => e.CreatedAt)
                    .ToList();
                var myIds = myEvents.Select(e => e.Id).ToList();
                var regs = _context.EventRegistrations
                    .Where(r => myIds.Contains(r.EventId))
                    .ToList();

                // Registrations tab mein player ka naam dikhane ke liye
                var pids = regs.Where(r => r.PlayerId != null).Select(r => r.PlayerId!.Value).ToList();
                ViewBag.PlayerNames = _context.Players
                    .Where(p => pids.Contains(p.PlayerId))
                    .ToDictionary(p => p.PlayerId, p => p.FullName ?? "Player");

                ViewBag.MyEvents = myEvents;
                ViewBag.Registrations = regs;
                ViewBag.TotalEvents = myEvents.Count;
                ViewBag.PendingEvents = myEvents.Count(e => e.Status == "Pending");
                ViewBag.ApprovedEvents = myEvents.Count(e => e.Status == "Approved");
                ViewBag.TotalRegistrations = regs.Count;
                ViewBag.Collected = regs.Where(r => r.PaymentStatus == "Paid").Sum(r => r.AmountPaid);
                ViewBag.UnreadCount = _context.Notifications.Count(n => n.UserEmail == orgEmail && !n.IsRead);
            }
            catch
            {
                ViewBag.MyEvents = new List<Event>();
                ViewBag.Registrations = new List<EventRegistration>();
                ViewBag.PlayerNames = new Dictionary<int, string>();
                ViewBag.TotalEvents = 0;
                ViewBag.PendingEvents = 0;
                ViewBag.ApprovedEvents = 0;
                ViewBag.TotalRegistrations = 0;
                ViewBag.Collected = 0m;
                ViewBag.UnreadCount = 0;
            }
            return View();
        }

        // ---------------------------------------------------------
        // 6. MATCH SCORE ENTRY BACKEND (+ notification)
        // ---------------------------------------------------------
        [HttpPost]
        public async Task<IActionResult> SaveMatchResult(int matchId, string teamAScore, string teamBScore, string winner, string resultDescription)
        {
            try
            {
                var match = _context.Matches.Find(matchId);
                if (match != null)
                {
                    match.TeamAScore = teamAScore;
                    match.TeamBScore = teamBScore;
                    match.Winner = winner;
                    match.ResultDescription = resultDescription;
                    match.Status = "Completed";

                    _context.SaveChanges();

                    // Sabhi players + demo users ko notification
                    var emails = _context.Players
                        .Where(p => p.Email != null && p.Email != "")
                        .Select(p => p.Email!)
                        .ToList();
                    emails.Add("player@college.edu");
                    emails.Add("organizer@college.edu");

                    foreach (var e in emails.Distinct())
                        await _notify.NotifyAsync(e, "Match Result", $"Winner: {winner}. {resultDescription}");
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "SaveMatchResult failed"); }
            return RedirectToAction("Matches");
        }

        // ---------------------------------------------------------
        // 7. OTHER VIEWS (PAGES)
        // ---------------------------------------------------------
        public IActionResult Teams() => View();
        public IActionResult Privacy() => View();
        public IActionResult Tournaments() => View();
        public IActionResult Matches() => View();
        public IActionResult Results() => View();
        public IActionResult Venues() => View();
        public IActionResult Sports() => View();
        public IActionResult Preferences() => View();
        public IActionResult PublicHome() => View();
        public IActionResult Explore() => View();
        public IActionResult Reports() => View();
        public IActionResult MatchDetails() => View();

        public IActionResult Players()
        {
            try
            {
                var allPlayers = _context.Players.Include(p => p.Team).ToList();
                return View(allPlayers);
            }
            catch { return View(new List<Player>()); }
        }

        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        public IActionResult Error()
        {
            return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
        }

        // ---------------------------------------------------------
        // 8. NOTIFICATIONS
        // ---------------------------------------------------------
        public IActionResult Notifications()
        {
            var email = HttpContext.Session.GetString("UserEmail");
            if (string.IsNullOrEmpty(email)) return RedirectToAction("Login");

            ViewBag.Role = HttpContext.Session.GetString("Role");
            var list = _context.Notifications
                .Where(n => n.UserEmail == email)
                .OrderByDescending(n => n.CreatedAt).ToList();
            return View(list);
        }

        public IActionResult MarkAllRead()
        {
            var email = HttpContext.Session.GetString("UserEmail");
            if (string.IsNullOrEmpty(email)) return RedirectToAction("Login");

            foreach (var n in _context.Notifications.Where(n => n.UserEmail == email && !n.IsRead))
                n.IsRead = true;
            _context.SaveChanges();
            return RedirectToAction("Notifications");
        }

        // Sirf testing ke liye, baad mein delete kar dena
        public async Task<IActionResult> TestNotify()
        {
            var email = HttpContext.Session.GetString("UserEmail");
            if (string.IsNullOrEmpty(email)) return RedirectToAction("Login");

            await _notify.NotifyAsync(email, "Test Notification", "Ye ek test message hai.");
            return RedirectToAction("Notifications");
        }
        // Ek baar chalane ke liye, baad mein delete kar dena
        public IActionResult FixOrganizerData()
        {
            var e = _context.Database.ExecuteSqlRaw(
                "UPDATE Events SET OrganizerEmail = 'organizer@college.edu' WHERE OrganizerEmail = 'coach@college.edu'");
            var n = _context.Database.ExecuteSqlRaw(
                "UPDATE Notifications SET UserEmail = 'organizer@college.edu' WHERE UserEmail = 'coach@college.edu'");
            return Content($"Events updated: {e}, Notifications updated: {n}");
        }
    }
}