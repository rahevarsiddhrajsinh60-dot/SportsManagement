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
        private readonly INotificationService _notify; // NEW

        public HomeController(ApplicationDbContext context, ILogger<HomeController> logger,
                              OtpService otp, INotificationService notify) // NEW: notify
        {
            _context = context;
            _logger = logger;
            _otp = otp;
            _notify = notify; // NEW
        }

        // 1. ADMIN DASHBOARD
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
                ViewBag.TotalPlayers = 0;
                ViewBag.TotalTeams = 0;
                ViewBag.UpcomingMatches = 0;
                return View(new List<Player>());
            }
        }

        // 2. PLAYER CRUD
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

        // 3. TEAM CRUD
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

        // 4. AUTH, OTP, REGISTER, LOGOUT
        [HttpGet]
        public IActionResult Login() => View();

        [HttpPost]
        public IActionResult Login(string email, string password)
        {
            if (email == "admin@college.edu" && password == "admin123")
            {
                HttpContext.Session.SetString("Role", "Admin");
                HttpContext.Session.SetString("UserEmail", email); // NEW
                return RedirectToAction("Index");
            }

            if (email == "coach@college.edu" && password == "coach123")
            {
                HttpContext.Session.SetString("Role", "Coach");
                HttpContext.Session.SetString("CoachName", "Demo Coach");
                HttpContext.Session.SetString("UserEmail", email); // NEW
                return RedirectToAction("CoachDashboard");
            }

            if (email == "player@college.edu" && password == "player123")
            {
                HttpContext.Session.SetString("Role", "Player");
                HttpContext.Session.SetString("PlayerName", "Demo Player");
                HttpContext.Session.SetString("UserEmail", email); // NEW
                return RedirectToAction("PlayerDashboard");
            }

            try
            {
                var player = _context.Players.FirstOrDefault(p => p.Email == email && p.Password == password);
                if (player != null)
                {
                    HttpContext.Session.SetString("Role", "Player");
                    HttpContext.Session.SetInt32("PlayerId", player.PlayerId);
                    HttpContext.Session.SetString("PlayerName", player.FullName ?? "Player");
                    HttpContext.Session.SetString("UserEmail", player.Email ?? email); // NEW
                    return RedirectToAction("PlayerDashboard");
                }
            }
            catch { }

            ViewBag.Error = "Invalid Email or Password!";
            return View();
        }

        private static string? NormalizeMobile(string? input)
        {
            if (string.IsNullOrWhiteSpace(input)) return null;

            var digits = new string(input.Where(char.IsDigit).ToArray());
            if (digits.Length == 12 && digits.StartsWith("91")) digits = digits.Substring(2);

            return (digits.Length == 10 && "6789".Contains(digits[0])) ? digits : null;
        }

        [HttpPost]
        public async Task<IActionResult> SendOtp(string mobile)
        {
            try
            {
                var m = NormalizeMobile(mobile);
                if (m == null)
                    return Json(new { success = false, message = "Enter a valid 10-digit mobile number." });

                var isRegistered = await _context.Coaches.AnyAsync(c => c.Mobile == m && c.IsActive)
                                || await _context.Players.AnyAsync(p => p.Mobile == m);

                string? demoCode = null;
                string? demoMessage = null;
                if (isRegistered)
                {
                    var result = await _otp.SendAsync(m);
                    if (!result.ok)
                        return Json(new { success = false, message = result.message });

                    demoCode = result.demoCode;
                    demoMessage = result.message;
                }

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

        [HttpPost]
        public async Task<IActionResult> VerifyOtp(string mobile, string otp)
        {
            try
            {
                var m = NormalizeMobile(mobile);
                if (m == null || string.IsNullOrWhiteSpace(otp))
                    return Json(new { success = false, message = "Invalid request." });

                var coach = await _context.Coaches.FirstOrDefaultAsync(c => c.Mobile == m && c.IsActive);
                Player? player = null;
                if (coach == null)
                    player = await _context.Players.FirstOrDefaultAsync(p => p.Mobile == m);

                if ((coach == null && player == null) || !await _otp.VerifyAsync(m, otp.Trim()))
                    return Json(new { success = false, message = "Invalid or expired OTP." });

                HttpContext.Session.Clear();

                if (coach != null)
                {
                    HttpContext.Session.SetString("Role", "Coach");
                    HttpContext.Session.SetInt32("CoachId", coach.CoachId);
                    HttpContext.Session.SetString("CoachName", coach.FullName);
                    // NEW: agar Coach model mein Email property hai to "coach@college.edu" ki jagah coach.Email likho
                    HttpContext.Session.SetString("UserEmail", "coach@college.edu");
                    return Json(new { success = true, redirectUrl = Url.Action("CoachDashboard") });
                }

                HttpContext.Session.SetString("Role", "Player");
                HttpContext.Session.SetInt32("PlayerId", player!.PlayerId);
                HttpContext.Session.SetString("PlayerName", player.FullName ?? "Player");
                HttpContext.Session.SetString("UserEmail", player.Email ?? ""); // NEW
                return Json(new { success = true, redirectUrl = Url.Action("PlayerDashboard") });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "VerifyOtp failed");
                return Json(new { success = false, message = ErrorText(ex) });
            }
        }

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

        public IActionResult Logout()
        {
            HttpContext.Session.Clear();
            return RedirectToAction("PublicHome");
        }

        // 5. ROLE DASHBOARDS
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

        public IActionResult CoachDashboard()
        {
            if (HttpContext.Session.GetString("Role") != "Coach")
                return RedirectToAction("Login");

            ViewBag.CoachName = HttpContext.Session.GetString("CoachName") ?? "Coach";
            ViewBag.TeamWins = 11;
            ViewBag.TotalPlayers = 16;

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

        // 6. MATCH RESULT (NEW: async + notification trigger)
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

                    // NEW: sabhi players + demo users ko notification
                    var emails = _context.Players
                        .Where(p => p.Email != null && p.Email != "")
                        .Select(p => p.Email!)
                        .ToList();
                    emails.Add("player@college.edu");
                    emails.Add("coach@college.edu");

                    foreach (var e in emails.Distinct())
                        await _notify.NotifyAsync(e, "Match Result", $"Winner: {winner}. {resultDescription}");
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "SaveMatchResult failed"); }
            return RedirectToAction("Matches");
        }

        // 7. OTHER VIEWS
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

        // 8. NOTIFICATIONS (NEW)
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
    }
}