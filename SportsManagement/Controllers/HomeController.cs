using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Net.Mail;
using System.Text.Json;
using System.Linq;
using Microsoft.AspNetCore.Identity;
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
        private readonly PasswordHasher<Player> _hasher = new PasswordHasher<Player>();
        private readonly PasswordHasher<Organizer> _coachHasher = new PasswordHasher<Organizer>();

        public HomeController(ApplicationDbContext context, ILogger<HomeController> logger,
                              OtpService otp, INotificationService notify)
        {
            _context = context;
            _logger = logger;
            _otp = otp;
            _notify = notify;
        }

        // Sirf logged-in Admin hi admin pages khol sakta hai
        private bool IsAdmin() => HttpContext.Session.GetString("Role") == "Admin";

        // ================= Hardening helpers =================
        private string SessEmail() => HttpContext.Session.GetString("UserEmail") ?? "";

        // Admin hamesha; Organizer sirf apne event ke liye
        private bool CanManageEvent(int? eventId)
        {
            var role = HttpContext.Session.GetString("Role");
            if (role == "Admin") return true;
            if (role != "Organizer" || eventId == null) return false;
            var email = SessEmail();
            return _context.Events.Any(e => e.Id == eventId.Value && e.OrganizerEmail == email);
        }

        // Event ke saare participant player ids (direct + team members)
        private List<int> EventParticipantIds(int eventId)
        {
            var regs = _context.EventRegistrations.Where(r => r.EventId == eventId).ToList();
            var direct = regs.Where(r => r.PlayerId.HasValue).Select(r => r.PlayerId!.Value);
            var teamIds = regs.Where(r => r.TeamId.HasValue).Select(r => r.TeamId!.Value).Distinct().ToList();
            var members = _context.TeamMembers.Where(m => teamIds.Contains(m.TeamId)).Select(m => m.PlayerId).ToList();
            return direct.Concat(members).Distinct().ToList();
        }

        // Player ne kin events me join kiya hai
        private List<int> MyJoinedEventIds()
        {
            var me = _context.Players.FirstOrDefault(p => p.Email == SessEmail());
            if (me == null) return new List<int>();
            var myTeams = _context.TeamMembers.Where(t => t.PlayerId == me.PlayerId).Select(t => t.TeamId).ToList();
            return _context.EventRegistrations
                .Where(r => r.PlayerId == me.PlayerId || (r.TeamId != null && myTeams.Contains(r.TeamId.Value)))
                .Select(r => r.EventId).Distinct().ToList();
        }

        // Role ke hisaab se kaun se matches dikhane hain
        private List<Match> MatchesForRole(List<Match> list)
        {
            var role = HttpContext.Session.GetString("Role");
            if (role == "Admin") return list;

            if (role == "Organizer")
            {
                var email = SessEmail();
                var mine = _context.Events.Where(e => e.OrganizerEmail == email).Select(e => e.Id).ToList();
                return list.Where(m => m.EventId != null && mine.Contains(m.EventId.Value)).ToList();
            }

            // Player: private event ke matches sirf unko jo us event me hain
            var privateIds = _context.Events.Where(e => e.IsPrivate).Select(e => e.Id).ToList();
            var joined = MyJoinedEventIds();
            return list.Where(m => m.EventId == null || !privateIds.Contains(m.EventId.Value) || joined.Contains(m.EventId.Value)).ToList();
        }

        // ---------------------------------------------------------
        // PASSWORD HASHING (ASP.NET Core PasswordHasher: PBKDF2 + salt)
        // ---------------------------------------------------------
        // Hash hai ya purana plain text? (hash base64 hota hai, pehla byte 0 ya 1)
        private static bool IsHashed(string? stored)
        {
            if (string.IsNullOrEmpty(stored) || stored.Length < 60) return false;
            try
            {
                var bytes = Convert.FromBase64String(stored);
                return bytes.Length > 0 && (bytes[0] == 0x00 || bytes[0] == 0x01);
            }
            catch (FormatException) { return false; }
        }

        // Password sahi hai? Purana plain text password bhi chalega aur login par apne aap hash ho jayega.
        private bool CheckPassword(Player p, string plain)
        {
            var stored = p.Password;
            if (string.IsNullOrEmpty(stored) || string.IsNullOrEmpty(plain)) return false;

            if (IsHashed(stored))
            {
                var result = _hasher.VerifyHashedPassword(p, stored, plain);
                if (result == PasswordVerificationResult.Failed) return false;
                if (result == PasswordVerificationResult.SuccessRehashNeeded)
                {
                    p.Password = _hasher.HashPassword(p, plain);
                    _context.SaveChanges();
                }
                return true;
            }

            // Legacy plain text
            if (stored != plain) return false;
            p.Password = _hasher.HashPassword(p, plain);
            _context.SaveChanges();
            return true;
        }

        // ---------------------------------------------------------
        // 1. ADMIN DASHBOARD (INDEX) - FAIL-SAFE
        // ---------------------------------------------------------
        public IActionResult Index()
        {
            if (!IsAdmin()) return RedirectToAction("Login");

            try
            {
                ViewBag.TotalPlayers = _context.Players.Count();
                ViewBag.TotalTeams = _context.Teams.Count();
                ViewBag.UpcomingMatches = _context.Matches.Count(m => m.Status == "Scheduled");

                // Events, registrations, earnings, top events: sab asli DB se (PlatformService.Build)
                try { ViewBag.Stats = PlatformService.Build(_context); }
                catch (Exception ex) { _logger.LogError(ex, "Admin stats failed"); ViewBag.Stats = new AdminStats(); }

                // Live / upcoming matches aur latest results
                var now = DateTime.Now;
                var allMatches = _context.Matches.AsNoTracking().ToList();
                ViewBag.LiveMatches = allMatches.Where(mt => mt.Status == "Live")
                    .OrderBy(mt => mt.MatchDate ?? DateTime.MaxValue).Take(5).ToList();
                ViewBag.NextMatches = allMatches
                    .Where(mt => mt.Status == "Scheduled" && (mt.MatchDate == null || mt.MatchDate >= now.AddHours(-3)))
                    .OrderBy(mt => mt.MatchDate ?? DateTime.MaxValue).Take(5).ToList();
                ViewBag.RecentResults = allMatches.Where(mt => mt.Status == "Completed")
                    .OrderByDescending(mt => mt.MatchDate ?? DateTime.MinValue).Take(5).ToList();
                // Match ho chuka (3 ghante se zyada) par result update nahi hua
                ViewBag.ResultDueCount = allMatches.Count(mt =>
                    (mt.Status == "Scheduled" || mt.Status == "Live") && mt.MatchDate != null && mt.MatchDate < now.AddHours(-3));

                // Sirf newest players chahiye (dashboard par 8 dikhte hain)
                var recentPlayers = _context.Players.Include(p => p.Team)
                    .OrderByDescending(p => p.PlayerId).Take(8).ToList();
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
            if (!IsAdmin()) return RedirectToAction("Login");
            try { ViewBag.Teams = _context.Teams.ToList(); }
            catch { ViewBag.Teams = new List<Team>(); }
            return View();
        }

        [HttpPost]
        public async Task<IActionResult> AddPlayer(Player player)
        {
            if (!IsAdmin()) return RedirectToAction("Login");

            // Error aane par form dobara dikhana hai, isliye teams hamesha chahiye
            void LoadTeams()
            {
                try { ViewBag.Teams = _context.Teams.ToList(); }
                catch { ViewBag.Teams = new List<Team>(); }
            }

            IActionResult Fail(string message)
            {
                ViewBag.Error = message;
                LoadTeams();
                return View(player);
            }

            try
            {
                player.FullName = (player.FullName ?? "").Trim();
                player.Email = string.IsNullOrWhiteSpace(player.Email) ? null : player.Email.Trim().ToLower();
                player.Role = "Player";   // form se koi aur role nahi aa sakta

                if (player.FullName.Length < 2 || player.FullName.Length > 80)
                    return Fail("Name must be between 2 and 80 characters.");
                if (player.Email != null && (player.Email.Length > 100 || !IsValidEmail(player.Email)))
                    return Fail("Enter a valid email address or leave it blank.");
                if (player.TotalRuns < 0 || player.TotalWickets < 0)
                    return Fail("Runs and wickets cannot be negative.");
                if (player.Email != null && await EmailInUseAsync(player.Email))
                    return Fail("This email is already registered.");

                if (!string.IsNullOrEmpty(player.Password))
                    player.Password = _hasher.HashPassword(player, player.Password);

                _context.Players.Add(player);
                await _context.SaveChangesAsync();

                TempData["Success"] = player.FullName + " was added to the roster.";
                return RedirectToAction("Players");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "AddPlayer failed");
                var isDev = HttpContext.RequestServices.GetRequiredService<IWebHostEnvironment>().IsDevelopment();
                return Fail(isDev
                    ? "Could not save the player: " + (ex.InnerException ?? ex).Message
                    : "Could not save the player. Please try again.");
            }
        }

        [HttpGet]
        public IActionResult EditPlayer(int id)
        {
            if (!IsAdmin()) return RedirectToAction("Login");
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
            if (!IsAdmin()) return RedirectToAction("Login");
            try
            {
                // Sirf form ke fields badlo. Password, Mobile, DOB, Gender, Sport, Role same rahenge.
                var existing = _context.Players.Find(player.PlayerId);
                if (existing != null)
                {
                    existing.FullName = player.FullName;
                    existing.Email = player.Email;
                    existing.TotalRuns = player.TotalRuns;
                    existing.TotalWickets = player.TotalWickets;
                    existing.TeamId = player.TeamId;
                    _context.SaveChanges();
                }
            }
            catch { }
            return RedirectToAction("Index");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult DeletePlayer(int id)
        {
            if (!IsAdmin()) return RedirectToAction("Login");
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
        public IActionResult AddTeam() => IsAdmin() ? View() : RedirectToAction("Login");

        [HttpPost]
        public IActionResult AddTeam(Team team)
        {
            if (!IsAdmin()) return RedirectToAction("Login");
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
        // Player ke liye registered + verified mobile number zaroori hai.
        [HttpPost]
        public IActionResult Login(string email, string password)
        {
            email = (email ?? "").Trim();
            password = password ?? "";

            // ---- Demo logins (hamesha chalenge) ----
            if (email.Equals("admin@college.edu", StringComparison.OrdinalIgnoreCase) && password == "admin123")
            {
                HttpContext.Session.Clear();
                HttpContext.Session.SetString("Role", "Admin");
                HttpContext.Session.SetString("UserEmail", "admin@college.edu");
                return RedirectToAction("Index");
            }

            if (email.Equals("organizer@college.edu", StringComparison.OrdinalIgnoreCase) && password == "organizer123")
            {
                HttpContext.Session.Clear();
                HttpContext.Session.SetString("Role", "Organizer");
                HttpContext.Session.SetString("OrganizerName", "Demo Organizer");
                HttpContext.Session.SetString("UserEmail", "organizer@college.edu");
                return RedirectToAction("OrganizerDashboard");
            }

            if (email.Equals("player@college.edu", StringComparison.OrdinalIgnoreCase) && password == "player123")
            {
                HttpContext.Session.Clear();
                HttpContext.Session.SetString("Role", "Player");
                HttpContext.Session.SetString("PlayerName", "Demo Player");
                HttpContext.Session.SetString("UserEmail", "player@college.edu");
                return RedirectToAction("Dashboard", "Player");
            }

            // ---- Database me registered player ----
            try
            {
                var player = _context.Players
                    .Where(p => p.Email == email)
                    .ToList()
                    .FirstOrDefault(p => CheckPassword(p, password));

                if (player != null)
                {
                    // Password sahi hai, lekin mobile registered nahi -> login nahi hoga,
                    // pehle mobile OTP se verify karna padega.
                    if (NormalizeMobile(player.Mobile) == null)
                    {
                        HttpContext.Session.Clear();
                        HttpContext.Session.SetInt32("AddMobilePlayerId", player.PlayerId);
                        HttpContext.Session.SetString("AddMobileAt", DateTime.UtcNow.ToString("o"));
                        ViewBag.NeedMobile = true;
                        ViewBag.Error = "Your account has no registered mobile number. Add your mobile and verify it with an OTP to sign in.";
                        return View();
                    }

                    SignInPlayer(player);
                    return RedirectToAction("Dashboard", "Player");
                }
            }
            catch { }

            // ---- Database me registered organizer (Coaches table) ----
            try
            {
                var organizer = _context.Organizer
                    .Where(o => o.IsActive && o.Email == email)
                    .ToList()
                    .FirstOrDefault(o => !string.IsNullOrEmpty(o.Password)
                        && _coachHasher.VerifyHashedPassword(o, o.Password!, password) != PasswordVerificationResult.Failed);

                if (organizer != null)
                {
                    SignInOrganizer(organizer);
                    return RedirectToAction("OrganizerDashboard");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Organizer login failed");
            }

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

        // In Development the real error is shown on the page; in production only a generic text
        private string ErrorText(Exception ex)
        {
            var isDev = HttpContext.RequestServices.GetRequiredService<IWebHostEnvironment>().IsDevelopment();
            if (!isDev) return "Something went wrong. Please try again.";
            var inner = ex.InnerException?.InnerException?.Message ?? ex.InnerException?.Message;
            return "Server error: " + (string.IsNullOrWhiteSpace(inner) ? ex.Message : inner);
        }

        // =========================================================
        // REGISTER: mobile OTP verify hone ke baad hi account banta hai
        // =========================================================
        private const int PendingMinutes = 10;
        private static readonly string[] ReservedEmails = { "admin@college.edu", "organizer@college.edu", "player@college.edu" };

        private async Task<bool> MobileInUseAsync(string m)
        {
            return await _context.Players.AnyAsync(p => p.Mobile == m)
                || await _context.Organizer.AnyAsync(c => c.Mobile == m);
        }

        private async Task<bool> EmailInUseAsync(string email)
        {
            var e = email.ToLower();
            return ReservedEmails.Contains(e)
                || await _context.Players.AnyAsync(p => p.Email != null && p.Email.ToLower() == e)
                || await _context.Organizer.AnyAsync(c => c.Email != null && c.Email.ToLower() == e);
        }

        private static bool IsValidEmail(string email)
        {
            try { return new MailAddress(email).Address == email; }
            catch { return false; }
        }

        // Player ko login karata hai (purani session clear karke)
        private void SignInPlayer(Player player)
        {
            HttpContext.Session.Clear();
            HttpContext.Session.SetString("Role", "Player");
            HttpContext.Session.SetInt32("PlayerId", player.PlayerId);
            HttpContext.Session.SetString("PlayerName", player.FullName ?? "Player");
            HttpContext.Session.SetString("UserEmail", player.Email ?? "");
        }

        // Organizer ko login karata hai (Login jaisi hi session keys)
        private void SignInOrganizer(Organizer coach)
        {
            HttpContext.Session.Clear();
            HttpContext.Session.SetString("Role", "Organizer");
            HttpContext.Session.SetInt32("OrganizerId", coach.CoachId);
            HttpContext.Session.SetString("OrganizerName", coach.FullName);
            var orgEmail = string.IsNullOrWhiteSpace(coach.Email) ? "organizer@college.edu" : coach.Email.Trim().ToLower();
            HttpContext.Session.SetString("UserEmail", orgEmail);
        }

        // OtpService ka result Json me badalta hai
        private IActionResult OtpJson((bool ok, string message, string? demoCode) result)
        {
            if (!result.ok) return Json(new { success = false, message = result.message });

            var isDev = HttpContext.RequestServices.GetRequiredService<IWebHostEnvironment>().IsDevelopment();
            return Json(new
            {
                success = true,
                message = (result.demoCode != null || isDev) ? result.message : "OTP sent to your mobile number.",
                demoOtp = result.demoCode
            });
        }

        // STEP 1: form check + OTP bhejna (account abhi nahi banta)
        // role = "Player" ya "Organizer". Admin public Register se kabhi nahi ban sakta.
        [HttpPost]
        public async Task<IActionResult> RegisterSendOtp(string fullName, string email, string mobile, DateTime dob,
                                                         string gender, string sport, string password, string? role = null)
        {
            try
            {
                fullName = (fullName ?? "").Trim();
                email = (email ?? "").Trim().ToLower();
                password = password ?? "";
                gender = string.IsNullOrWhiteSpace(gender) ? "Male" : gender.Trim();
                sport = (sport ?? "").Trim();
                role = (role ?? "Player").Trim();

                // Role whitelist: browser kuch bhi bheje, sirf Player ya Organizer chalega
                bool isOrganizer = role.Equals("Organizer", StringComparison.OrdinalIgnoreCase);
                if (!isOrganizer && !role.Equals("Player", StringComparison.OrdinalIgnoreCase))
                    return Json(new { success = false, message = "Please choose Player or Organizer." });

                // Common checks (dono roles ke liye)
                if (fullName.Length < 2 || fullName.Length > 80)
                    return Json(new { success = false, message = "Name must be between 2 and 80 characters." });
                if (email.Length > 100 || !IsValidEmail(email))
                    return Json(new { success = false, message = "Enter a valid email address." });

                var m = NormalizeMobile(mobile);
                if (m == null)
                    return Json(new { success = false, message = "Enter a valid 10-digit mobile number." });

                if (password.Length < 6 || password.Length > 100)
                    return Json(new { success = false, message = "Password must be at least 6 characters." });

                // Player-only checks (Organizer ke liye DOB/gender/sport nahi chahiye)
                if (!isOrganizer)
                {
                    if (dob == default || dob > DateTime.Today.AddYears(-5) || dob.Year < 1950)
                        return Json(new { success = false, message = "Enter a valid date of birth." });
                    if (gender != "Male" && gender != "Female" && gender != "Other") gender = "Male";
                    if (sport.Length > 40) sport = sport.Substring(0, 40);
                }

                if (await MobileInUseAsync(m))
                    return Json(new { success = false, message = "This mobile number is already registered. Please sign in." });
                if (await EmailInUseAsync(email))
                    return Json(new { success = false, message = "This email is already registered. Please sign in." });

                var result = await _otp.SendAsync(m);
                if (!result.ok)
                    return Json(new { success = false, message = result.message });

                // Data session me rakhte hain; account OTP verify hone ke baad hi banega.
                // Player ka password turant hash hota hai (plain text kahin save nahi hota).
                var pending = new PendingRegistration
                {
                    Role = isOrganizer ? "Organizer" : "Player",
                    FullName = fullName,
                    Email = email,
                    Mobile = m,
                    Dob = dob,
                    Gender = gender,
                    Sport = sport,
                    PasswordHash = isOrganizer
                        ? _coachHasher.HashPassword(new Organizer(), password)
                        : _hasher.HashPassword(new Player(), password),
                    CreatedUtc = DateTime.UtcNow
                };
                HttpContext.Session.SetString("PendingReg", JsonSerializer.Serialize(pending));

                return OtpJson(result);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "RegisterSendOtp failed");
                return Json(new { success = false, message = ErrorText(ex) });
            }
        }

        // STEP 2: OTP sahi hone par account banta hai aur player login ho jata hai
        [HttpPost]
        public async Task<IActionResult> RegisterVerify(string mobile, string otp)
        {
            try
            {
                var json = HttpContext.Session.GetString("PendingReg");
                if (string.IsNullOrEmpty(json))
                    return Json(new { success = false, message = "Registration expired. Please fill the form again." });

                var pending = JsonSerializer.Deserialize<PendingRegistration>(json);
                if (pending == null || (DateTime.UtcNow - pending.CreatedUtc).TotalMinutes > PendingMinutes)
                {
                    HttpContext.Session.Remove("PendingReg");
                    return Json(new { success = false, message = "Registration expired. Please fill the form again." });
                }

                var m = NormalizeMobile(mobile);
                if (m == null || m != pending.Mobile || string.IsNullOrWhiteSpace(otp))
                    return Json(new { success = false, message = "Invalid request." });

                if (!await _otp.VerifyAsync(m, otp.Trim()))
                    return Json(new { success = false, message = "Invalid or expired OTP." });

                // Beech me kisi ne wahi mobile/email le liya ho to
                if (await MobileInUseAsync(m) || await EmailInUseAsync(pending.Email))
                {
                    HttpContext.Session.Remove("PendingReg");
                    return Json(new { success = false, message = "This mobile or email is already registered. Please sign in." });
                }

                // ---- Organizer: Coaches table me record banta hai ----
                if (string.Equals(pending.Role, "Organizer", StringComparison.OrdinalIgnoreCase))
                {
                    var organizer = new Organizer
                    {
                        FullName = pending.FullName,
                        Email = pending.Email,
                        Mobile = m,
                        Password = pending.PasswordHash,
                        IsActive = true
                    };
                    _context.Organizer.Add(organizer);
                    await _context.SaveChangesAsync();

                    SignInOrganizer(organizer);

                    try
                    {
                        await _notify.NotifyAsync(pending.Email, "Welcome to Sportify",
                            "Your organizer account is ready. You can now create and manage events.");
                    }
                    catch { }

                    return Json(new { success = true, redirectUrl = Url.Action("OrganizerDashboard") });
                }

                // ---- Player: Players table me record banta hai ----
                var player = new Player
                {
                    FullName = pending.FullName,
                    Email = pending.Email,
                    Mobile = m,
                    DateOfBirth = pending.Dob,
                    Gender = pending.Gender,
                    Sport = string.IsNullOrEmpty(pending.Sport) ? null : pending.Sport,
                    Password = pending.PasswordHash,
                    Role = "Player"
                };
                _context.Players.Add(player);
                await _context.SaveChangesAsync();

                SignInPlayer(player);

                try
                {
                    await _notify.NotifyAsync(player.Email!, "Welcome to Sportify",
                        "Your account is ready. Browse events and book your spot!");
                }
                catch { }

                return Json(new { success = true, redirectUrl = Url.Action("Dashboard", "Player") });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "RegisterVerify failed");
                return Json(new { success = false, message = ErrorText(ex) });
            }
        }

        // Purana seedha Register form ab band hai (OTP ke bina account nahi banta)
        [HttpPost]
        public IActionResult Register()
        {
            ViewBag.Error = "Please register using the mobile OTP steps.";
            return View("Login");
        }

        // =========================================================
        // PURANE PLAYERS: password sahi hai par mobile nahi -> mobile jodo
        // =========================================================
        private Player? PendingMobilePlayer()
        {
            var id = HttpContext.Session.GetInt32("AddMobilePlayerId");
            var at = HttpContext.Session.GetString("AddMobileAt");
            if (id == null || string.IsNullOrEmpty(at)) return null;
            if (!DateTime.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t)) return null;
            if ((DateTime.UtcNow - t.ToUniversalTime()).TotalMinutes > PendingMinutes) return null;
            return _context.Players.FirstOrDefault(p => p.PlayerId == id.Value);
        }

        [HttpPost]
        public async Task<IActionResult> AddMobileSendOtp(string mobile)
        {
            try
            {
                var player = PendingMobilePlayer();
                if (player == null)
                    return Json(new { success = false, message = "Session expired. Please sign in with your email and password again." });

                var m = NormalizeMobile(mobile);
                if (m == null)
                    return Json(new { success = false, message = "Enter a valid 10-digit mobile number." });

                if (await MobileInUseAsync(m))
                    return Json(new { success = false, message = "This mobile number is already used by another account." });

                var result = await _otp.SendAsync(m);
                if (!result.ok)
                    return Json(new { success = false, message = result.message });

                HttpContext.Session.SetString("AddMobileNumber", m);
                return OtpJson(result);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "AddMobileSendOtp failed");
                return Json(new { success = false, message = ErrorText(ex) });
            }
        }

        [HttpPost]
        public async Task<IActionResult> AddMobileVerify(string mobile, string otp)
        {
            try
            {
                var player = PendingMobilePlayer();
                if (player == null)
                    return Json(new { success = false, message = "Session expired. Please sign in with your email and password again." });

                var m = NormalizeMobile(mobile);
                var saved = HttpContext.Session.GetString("AddMobileNumber");
                if (m == null || m != saved || string.IsNullOrWhiteSpace(otp))
                    return Json(new { success = false, message = "Invalid request." });

                if (!await _otp.VerifyAsync(m, otp.Trim()))
                    return Json(new { success = false, message = "Invalid or expired OTP." });

                if (await MobileInUseAsync(m))
                    return Json(new { success = false, message = "This mobile number is already used by another account." });

                player.Mobile = m;
                await _context.SaveChangesAsync();

                SignInPlayer(player);
                return Json(new { success = true, redirectUrl = Url.Action("Dashboard", "Player") });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "AddMobileVerify failed");
                return Json(new { success = false, message = ErrorText(ex) });
            }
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
        // Purana fake-stats dashboard hata diya. Asli dashboard: Player/Dashboard (real match stats)
        public IActionResult PlayerDashboard()
        {
            if (HttpContext.Session.GetString("Role") != "Player")
                return RedirectToAction("Login");
            return RedirectToAction("Dashboard", "Player");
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

                // Team registrations ke naam
                var tids = regs.Where(r => r.TeamId != null).Select(r => r.TeamId!.Value).ToList();
                ViewBag.TeamNames = _context.Teams
                    .Where(t => tids.Contains(t.TeamId))
                    .ToDictionary(t => t.TeamId, t => t.TeamName);

                // Har event ka registration count aur collection
                ViewBag.RegCounts = regs.GroupBy(r => r.EventId).ToDictionary(g => g.Key, g => g.Count());
                ViewBag.EventCollected = regs.Where(r => r.PaymentStatus == "Paid")
                    .GroupBy(r => r.EventId)
                    .ToDictionary(g => g.Key, g => g.Select(x => x.AmountPaid).ToList().Sum());

                // Mere events ke matches (live / aane wale / result pending / ho chuke)
                var eventById = myEvents.ToDictionary(e => e.Id);
                ViewBag.OrgMatches = _context.Matches.AsNoTracking()
                    .Where(mt => mt.EventId != null && myIds.Contains(mt.EventId.Value))
                    .OrderBy(mt => mt.MatchDate)
                    .ToList();

                // Unpaid registrations (kitne aur kitna paisa baaki)
                var unpaid = regs.Where(r => r.PaymentStatus == "Pending").ToList();
                ViewBag.PendingPayCount = unpaid.Count;
                ViewBag.PendingPayAmount = unpaid.Sum(r => eventById.ContainsKey(r.EventId) ? eventById[r.EventId].EntryFee : 0m);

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
                ViewBag.TeamNames = new Dictionary<int, string>();
                ViewBag.RegCounts = new Dictionary<int, int>();
                ViewBag.EventCollected = new Dictionary<int, decimal>();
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
            var roleNow = HttpContext.Session.GetString("Role");
            if (roleNow != "Admin" && roleNow != "Organizer") return RedirectToAction("Login");
            try
            {
                var match = _context.Matches.Find(matchId);
                if (match != null && !CanManageEvent(match.EventId))
                {
                    TempData["Error"] = "You can save results only for matches of your own events.";
                    return RedirectToAction("Matches");
                }
                if (match != null)
                {
                    match.TeamAScore = teamAScore;
                    match.TeamBScore = teamBScore;
                    match.Winner = winner;
                    match.ResultDescription = resultDescription;
                    match.Status = "Completed";

                    _context.SaveChanges();
                    RefreshMatchParticipantsCareerStats(match);
                    TempData["Success"] = $"Match result published! Winner: {winner}.";

                    var emails = new List<string>();

                    // Agar match kisi event se juda hai, to sirf us event ke participants ko notification
                    if (match.EventId.HasValue)
                    {
                        var regs = _context.EventRegistrations
                            .Where(r => r.EventId == match.EventId.Value)
                            .ToList();

                        var directPlayerIds = regs
                            .Where(r => r.PlayerId.HasValue)
                            .Select(r => r.PlayerId!.Value)
                            .ToList();

                        var teamIds = regs
                            .Where(r => r.TeamId.HasValue)
                            .Select(r => r.TeamId!.Value)
                            .Distinct()
                            .ToList();

                        var memberPlayerIds = _context.TeamMembers
                            .Where(m => teamIds.Contains(m.TeamId))
                            .Select(m => m.PlayerId)
                            .ToList();

                        var participantIds = directPlayerIds
                            .Concat(memberPlayerIds)
                            .Distinct()
                            .ToList();

                        emails = _context.Players
                            .Where(p => participantIds.Contains(p.PlayerId) && p.Email != null && p.Email != "")
                            .Select(p => p.Email!)
                            .ToList();
                    }

                    // Event se linked nahi hai to kisi ko notification nahi (pehle sab players ko jata tha)

                    foreach (var e in emails.Distinct())
                        await _notify.NotifyAsync(e, "Match Result", $"Winner: {winner}. {resultDescription}");
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "SaveMatchResult failed"); TempData["Error"] = "Could not save match result."; }
            return RedirectToAction("MatchDetails", new { id = matchId });
        }

        private void RefreshMatchParticipantsCareerStats(Match match)
        {
            var statPlayerIds = _context.MatchPlayerStats
                .Where(s => s.MatchId == match.Id)
                .Select(s => s.PlayerId)
                .Distinct()
                .ToList();

            var teamIds = _context.Teams
                .Where(t => (t.TeamName == match.TeamA || t.TeamName == match.TeamB)
                         && (!match.EventId.HasValue || t.EventId == match.EventId || t.EventId == null))
                .Select(t => t.TeamId)
                .ToList();

            var memberIds = _context.TeamMembers
                .Where(m => teamIds.Contains(m.TeamId))
                .Select(m => m.PlayerId)
                .ToList();

            var directIds = _context.Players
                .Where(p => p.TeamId != null && teamIds.Contains(p.TeamId.Value))
                .Select(p => p.PlayerId)
                .ToList();

            foreach (var pid in statPlayerIds.Concat(memberIds).Concat(directIds).Distinct())
                RecalculatePlayerCareerStats(pid);
        }

        private void RecalculatePlayerCareerStats(int playerId)
        {
            var player = _context.Players.FirstOrDefault(p => p.PlayerId == playerId);
            if (player == null) return;

            var myStats = _context.MatchPlayerStats.Where(s => s.PlayerId == playerId).ToList();
            player.TotalRuns = myStats.Where(s => s.StatName.Equals("Runs", StringComparison.OrdinalIgnoreCase)).Sum(s => s.StatValue);
            player.TotalWickets = myStats.Where(s => s.StatName.Equals("Wickets", StringComparison.OrdinalIgnoreCase)).Sum(s => s.StatValue);

            var myTeamIds = _context.TeamMembers.Where(m => m.PlayerId == playerId).Select(m => m.TeamId).ToList();
            if (player.TeamId.HasValue) myTeamIds.Add(player.TeamId.Value);
            var myTeamNames = _context.Teams.Where(t => myTeamIds.Contains(t.TeamId)).Select(t => t.TeamName).ToList();

            var completedTeamMatchIds = _context.Matches
                .Where(m => m.Status == "Completed" &&
                            ((m.TeamA != null && myTeamNames.Contains(m.TeamA)) ||
                             (m.TeamB != null && myTeamNames.Contains(m.TeamB))))
                .Select(m => m.Id)
                .ToList();

            player.MatchesPlayed = myStats.Select(s => s.MatchId)
                .Concat(completedTeamMatchIds)
                .Distinct()
                .Count();

            _context.SaveChanges();
        }

        // ---------------------------------------------------------
        // 6B. PHASE B: MATCH SCHEDULE, STATUS & PLAYER STATS
        // ---------------------------------------------------------
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult AddMatch(Match model)
        {
            if (HttpContext.Session.GetString("Role") != "Admin" && HttpContext.Session.GetString("Role") != "Organizer")
                return RedirectToAction("Login");

            try
            {
                if (string.IsNullOrWhiteSpace(model.TeamA) || string.IsNullOrWhiteSpace(model.TeamB))
                {
                    TempData["Error"] = "Both Team A and Team B are required.";
                    return RedirectToAction("Matches");
                }

                // Organizer sirf apne event me match bana sakta hai
                if (HttpContext.Session.GetString("Role") == "Organizer" && !CanManageEvent(model.EventId))
                {
                    TempData["Error"] = "Please pick one of your own events for this match.";
                    return RedirectToAction("Matches");
                }
                if (string.Equals(model.TeamA.Trim(), model.TeamB.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    TempData["Error"] = "Team A and Team B cannot be the same.";
                    return RedirectToAction("Matches");
                }

                if (model.EventId.HasValue && model.EventId.Value > 0)
                {
                    var ev = _context.Events.FirstOrDefault(e => e.Id == model.EventId.Value);
                    if (ev != null)
                    {
                        if (string.IsNullOrWhiteSpace(model.TournamentName)) model.TournamentName = ev.Title;
                        if (string.IsNullOrWhiteSpace(model.Sport)) model.Sport = ev.Sport;
                        if (string.IsNullOrWhiteSpace(model.Venue)) model.Venue = ev.Venue;
                        if (!model.VenueId.HasValue) model.VenueId = ev.VenueId;
                    }
                }

                model.Id = 0;
                model.MatchDate ??= DateTime.Now.AddDays(1);
                model.Status = string.IsNullOrWhiteSpace(model.Status) ? "Scheduled" : model.Status;

                _context.Matches.Add(model);
                _context.SaveChanges();
                TempData["Success"] = "Match scheduled successfully.";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "AddMatch failed");
                TempData["Error"] = "Could not schedule match.";
            }

            return RedirectToAction("Matches");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateMatchStatus(int matchId, string status, string? teamAScore = null, string? teamBScore = null)
        {
            if (HttpContext.Session.GetString("Role") != "Admin" && HttpContext.Session.GetString("Role") != "Organizer")
                return RedirectToAction("Login");

            try
            {
                var match = _context.Matches.FirstOrDefault(m => m.Id == matchId);
                if (match == null) return RedirectToAction("Matches");

                if (!CanManageEvent(match.EventId))
                {
                    TempData["Error"] = "You can update only matches of your own events.";
                    return RedirectToAction("Matches");
                }
                // Completed match ko wapas Live/Scheduled sirf Admin kar sakta hai
                if (match.Status == "Completed" && status != "Completed" && HttpContext.Session.GetString("Role") != "Admin")
                {
                    TempData["Error"] = "A completed match cannot be reopened. Ask Admin.";
                    return RedirectToAction("MatchDetails", new { id = matchId });
                }

                var allowed = new[] { "Scheduled", "Live", "Completed" };
                if (allowed.Contains(status))
                {
                    match.Status = status;
                }
                if (!string.IsNullOrWhiteSpace(teamAScore)) match.TeamAScore = teamAScore.Trim();
                if (!string.IsNullOrWhiteSpace(teamBScore)) match.TeamBScore = teamBScore.Trim();

                // Completed karte waqt Winner khali ho to scores se nikaalo (points table / knockout ke liye zaroori)
                if (match.Status == "Completed" && string.IsNullOrWhiteSpace(match.Winner))
                    match.Winner = FixtureService.DeriveWinner(match);

                _context.SaveChanges();
                if (match.Status == "Completed")
                    RefreshMatchParticipantsCareerStats(match);

                if (status == "Live" && match.EventId.HasValue)
                {
                    var regs = _context.EventRegistrations.Where(r => r.EventId == match.EventId.Value).ToList();
                    var directPlayerIds = regs.Where(r => r.PlayerId.HasValue).Select(r => r.PlayerId!.Value).ToList();
                    var teamIds = regs.Where(r => r.TeamId.HasValue).Select(r => r.TeamId!.Value).Distinct().ToList();
                    var memberIds = _context.TeamMembers.Where(m => teamIds.Contains(m.TeamId)).Select(m => m.PlayerId).ToList();
                    var participantIds = directPlayerIds.Concat(memberIds).Distinct().ToList();

                    var emails = _context.Players
                        .Where(p => participantIds.Contains(p.PlayerId) && !string.IsNullOrWhiteSpace(p.Email))
                        .Select(p => p.Email!)
                        .Distinct()
                        .ToList();

                    foreach (var em in emails)
                        await _notify.NotifyAsync(em, "Match Live", $"{match.TeamA} vs {match.TeamB} is now LIVE!");
                }

                TempData["Success"] = $"Match status updated to {match.Status}.";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "UpdateMatchStatus failed");
                TempData["Error"] = "Could not update match status.";
            }

            return RedirectToAction("MatchDetails", new { id = matchId });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult AddMatchPlayerStat(int matchId, int playerId, string? teamName, string statName, int statValue, string? notes = null)
        {
            if (HttpContext.Session.GetString("Role") != "Admin" && HttpContext.Session.GetString("Role") != "Organizer")
                return RedirectToAction("Login");

            try
            {
                var match = _context.Matches.FirstOrDefault(m => m.Id == matchId);
                var player = _context.Players.FirstOrDefault(p => p.PlayerId == playerId);
                if (match == null || player == null || string.IsNullOrWhiteSpace(statName))
                {
                    TempData["Error"] = "Invalid match, player, or stat details.";
                    return RedirectToAction("MatchDetails", new { id = matchId });
                }
                if (!CanManageEvent(match.EventId))
                {
                    TempData["Error"] = "You can add stats only for matches of your own events.";
                    return RedirectToAction("MatchDetails", new { id = matchId });
                }
                if (match.EventId.HasValue && !EventParticipantIds(match.EventId.Value).Contains(playerId))
                {
                    TempData["Error"] = "This player is not registered in this event.";
                    return RedirectToAction("MatchDetails", new { id = matchId });
                }
                if (statValue < 0 || statValue > 100000)
                {
                    TempData["Error"] = "Stat value must be between 0 and 100000.";
                    return RedirectToAction("MatchDetails", new { id = matchId });
                }

                var cleanStat = statName.Trim();
                _context.MatchPlayerStats.Add(new MatchPlayerStat
                {
                    MatchId = matchId,
                    PlayerId = playerId,
                    TeamName = string.IsNullOrWhiteSpace(teamName) ? player.Team?.TeamName : teamName.Trim(),
                    StatName = cleanStat,
                    StatValue = statValue,
                    Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
                    CreatedAt = DateTime.Now
                });

                _context.SaveChanges();

                _context.SaveChanges();

                RecalculatePlayerCareerStats(playerId);
                TempData["Success"] = $"Saved {cleanStat} ({statValue}) for {player.FullName ?? "Player"}.";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "AddMatchPlayerStat failed");
                TempData["Error"] = "Could not save player stat.";
            }

            return RedirectToAction("MatchDetails", new { id = matchId });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult DeleteMatchPlayerStat(int id, int matchId)
        {
            if (HttpContext.Session.GetString("Role") != "Admin" && HttpContext.Session.GetString("Role") != "Organizer")
                return RedirectToAction("Login");

            try
            {
                var stat = _context.MatchPlayerStats.FirstOrDefault(s => s.Id == id && s.MatchId == matchId);
                var match = _context.Matches.FirstOrDefault(m => m.Id == matchId);
                if (stat != null && match != null && CanManageEvent(match.EventId))
                {
                    int pid = stat.PlayerId;
                    _context.MatchPlayerStats.Remove(stat);
                    _context.SaveChanges();
                    RecalculatePlayerCareerStats(pid);
                    TempData["Success"] = "Stat entry removed.";
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "DeleteMatchPlayerStat failed");
                TempData["Error"] = "Could not remove stat entry.";
            }

            return RedirectToAction("MatchDetails", new { id = matchId });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult SaveCricketSquadStats(
            int matchId,
            string battingTeam,
            string bowlingTeam,
            string? battingScore,
            int[]? batPlayerIds,
            int[]? batRuns,
            int[]? batFours,
            int[]? batSixes,
            string[]? batOutStatus,
            string[]? batHowOut,
            int[]? bowlPlayerIds,
            int[]? bowlWickets,
            string[]? bowlNotes)
        {
            if (HttpContext.Session.GetString("Role") != "Admin" && HttpContext.Session.GetString("Role") != "Organizer")
                return RedirectToAction("Login");

            var match = _context.Matches.FirstOrDefault(m => m.Id == matchId);
            if (match == null)
            {
                TempData["Error"] = "Match not found.";
                return RedirectToAction("Matches");
            }
            if (!CanManageEvent(match.EventId))
            {
                TempData["Error"] = "You can only score matches for your own events.";
                return RedirectToAction("Matches");
            }

            try
            {
                if (!string.IsNullOrWhiteSpace(battingScore))
                {
                    var cleanScore = battingScore.Trim();
                    if (string.Equals(battingTeam, match.TeamA, StringComparison.OrdinalIgnoreCase))
                        match.TeamAScore = cleanScore;
                    else if (string.Equals(battingTeam, match.TeamB, StringComparison.OrdinalIgnoreCase))
                        match.TeamBScore = cleanScore;

                    if (match.Status == "Scheduled")
                        match.Status = "Live";
                }

                var existing = _context.MatchPlayerStats.Where(s => s.MatchId == matchId).ToList();
                var touchedPlayers = new HashSet<int>();

                void UpsertStat(int pid, string team, string statName, int val, string? notes, bool removeIfZero)
                {
                    var row = existing.FirstOrDefault(s =>
                        s.PlayerId == pid &&
                        string.Equals(s.StatName, statName, StringComparison.OrdinalIgnoreCase));

                    if (val <= 0 && removeIfZero)
                    {
                        if (row != null)
                        {
                            _context.MatchPlayerStats.Remove(row);
                            existing.Remove(row);
                        }
                        return;
                    }

                    if (row == null)
                    {
                        row = new MatchPlayerStat
                        {
                            MatchId = matchId,
                            PlayerId = pid,
                            TeamName = team,
                            StatName = statName,
                            StatValue = val,
                            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
                            CreatedAt = DateTime.Now
                        };
                        _context.MatchPlayerStats.Add(row);
                        existing.Add(row);
                    }
                    else
                    {
                        row.TeamName = team;
                        row.StatValue = val;
                        row.Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
                    }
                }

                if (batPlayerIds != null)
                {
                    for (int i = 0; i < batPlayerIds.Length; i++)
                    {
                        int pid = batPlayerIds[i];
                        if (pid <= 0) continue;

                        int runs = (batRuns != null && i < batRuns.Length) ? Math.Max(0, batRuns[i]) : 0;
                        int fours = (batFours != null && i < batFours.Length) ? Math.Max(0, batFours[i]) : 0;
                        int sixes = (batSixes != null && i < batSixes.Length) ? Math.Max(0, batSixes[i]) : 0;
                        string statusVal = (batOutStatus != null && i < batOutStatus.Length) ? (batOutStatus[i] ?? "Not Out") : "Not Out";
                        string howOut = (batHowOut != null && i < batHowOut.Length) ? (batHowOut[i] ?? "").Trim() : "";
                        bool isOut = string.Equals(statusVal, "Out", StringComparison.OrdinalIgnoreCase);

                        string? runNotes = isOut
                            ? (string.IsNullOrEmpty(howOut) ? "OUT" : "OUT • " + howOut)
                            : (runs > 0 || !string.IsNullOrEmpty(howOut) ? (string.IsNullOrEmpty(howOut) ? "Not Out" : howOut) : null);

                        UpsertStat(pid, battingTeam, "Runs", runs, runNotes, removeIfZero: !isOut && string.IsNullOrEmpty(howOut));
                        UpsertStat(pid, battingTeam, "Out", isOut ? 1 : 0, string.IsNullOrEmpty(howOut) ? "Out" : howOut, removeIfZero: true);
                        UpsertStat(pid, battingTeam, "Fours", fours, null, removeIfZero: true);
                        UpsertStat(pid, battingTeam, "Sixes", sixes, null, removeIfZero: true);
                        touchedPlayers.Add(pid);
                    }
                }

                if (bowlPlayerIds != null)
                {
                    for (int i = 0; i < bowlPlayerIds.Length; i++)
                    {
                        int pid = bowlPlayerIds[i];
                        if (pid <= 0) continue;

                        int wkts = (bowlWickets != null && i < bowlWickets.Length) ? Math.Max(0, bowlWickets[i]) : 0;
                        string bNotes = (bowlNotes != null && i < bowlNotes.Length) ? (bowlNotes[i] ?? "").Trim() : "";
                        UpsertStat(pid, bowlingTeam, "Wickets", wkts, string.IsNullOrEmpty(bNotes) ? null : bNotes, removeIfZero: true);
                        touchedPlayers.Add(pid);
                    }
                }

                _context.SaveChanges();
                foreach (var pid in touchedPlayers)
                    RecalculatePlayerCareerStats(pid);

                TempData["Success"] = $"{battingTeam} batting & {bowlingTeam} bowling scorecard saved!";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SaveCricketSquadStats failed");
                TempData["Error"] = "Could not save squad scorecard.";
            }

            return RedirectToAction("MatchDetails", new { id = matchId });
        }

        // ---------------------------------------------------------
        // 7. OTHER VIEWS (PAGES)
        // ---------------------------------------------------------
        public IActionResult Teams(string? q = null, string? sport = null)
        {
            if (!IsAdmin()) return RedirectToAction("Login");

            q = (q ?? "").Trim();
            sport = (sport ?? "").Trim();

            var teams = _context.Teams.AsNoTracking().OrderByDescending(t => t.TeamId).ToList();
            var eventsById = _context.Events.AsNoTracking().ToDictionary(e => e.Id);
            var members = _context.TeamMembers.AsNoTracking().ToList();
            var allPlayers = _context.Players.AsNoTracking().ToList();
            var playersById = allPlayers.ToDictionary(p => p.PlayerId);
            var regsByTeam = _context.EventRegistrations.AsNoTracking()
                .Where(r => r.TeamId != null)
                .GroupBy(r => r.TeamId!.Value)
                .ToDictionary(g => g.Key, g => g.First());
            var allMatches = _context.Matches.AsNoTracking().Where(m => m.Status != "Bye").ToList();

            var list = new List<TeamCardVm>();
            foreach (var t in teams)
            {
                eventsById.TryGetValue(t.EventId ?? 0, out var ev);
                regsByTeam.TryGetValue(t.TeamId, out var reg);

                var roster = new List<TeamMemberVm>();
                var seenIds = new HashSet<int>();

                foreach (var tm in members.Where(m => m.TeamId == t.TeamId))
                {
                    if (playersById.TryGetValue(tm.PlayerId, out var pl) && seenIds.Add(pl.PlayerId))
                    {
                        roster.Add(new TeamMemberVm
                        {
                            PlayerId = pl.PlayerId,
                            FullName = pl.FullName ?? "Player",
                            Email = pl.Email,
                            Mobile = pl.Mobile,
                            Sport = pl.Sport,
                            Role = pl.Role,
                            IsCaptain = t.CaptainPlayerId == pl.PlayerId
                        });
                    }
                }
                foreach (var lp in allPlayers.Where(p => p.TeamId == t.TeamId))
                {
                    if (seenIds.Add(lp.PlayerId))
                    {
                        roster.Add(new TeamMemberVm
                        {
                            PlayerId = lp.PlayerId,
                            FullName = lp.FullName ?? "Player",
                            Email = lp.Email,
                            Mobile = lp.Mobile,
                            Sport = lp.Sport,
                            Role = lp.Role,
                            IsCaptain = t.CaptainPlayerId == lp.PlayerId
                        });
                    }
                }
                roster = roster.OrderByDescending(r => r.IsCaptain).ThenBy(r => r.FullName).ToList();

                string lead = "";
                if (t.CaptainPlayerId != null && playersById.TryGetValue(t.CaptainPlayerId.Value, out var cap))
                    lead = (cap.FullName ?? "Player") + " (Captain)";
                else if (!string.IsNullOrWhiteSpace(t.CoachName))
                    lead = t.CoachName!;

                string teamSport = ev?.Sport ?? roster.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.Sport))?.Sport ?? "General";
                var teamMatches = allMatches.Where(m =>
                    (string.Equals(m.TeamA, t.TeamName, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(m.TeamB, t.TeamName, StringComparison.OrdinalIgnoreCase)) &&
                    (t.EventId == null || m.EventId == null || m.EventId == t.EventId)).ToList();

                int wins = teamMatches.Count(m => m.Status == "Completed" && string.Equals(m.Winner, t.TeamName, StringComparison.OrdinalIgnoreCase));

                if (!string.IsNullOrEmpty(sport) && !string.Equals(teamSport, sport, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!string.IsNullOrEmpty(q))
                {
                    bool hit = t.TeamName.Contains(q, StringComparison.OrdinalIgnoreCase)
                               || (ev != null && ev.Title.Contains(q, StringComparison.OrdinalIgnoreCase))
                               || lead.Contains(q, StringComparison.OrdinalIgnoreCase)
                               || roster.Any(m => m.FullName.Contains(q, StringComparison.OrdinalIgnoreCase));
                    if (!hit) continue;
                }

                list.Add(new TeamCardVm
                {
                    TeamId = t.TeamId,
                    TeamName = t.TeamName,
                    EventId = t.EventId,
                    EventTitle = ev?.Title,
                    EventDate = ev?.EventDate,
                    Sport = teamSport,
                    Lead = lead,
                    PaymentStatus = reg?.PaymentStatus,
                    MatchesPlayed = teamMatches.Count(m => m.Status == "Completed"),
                    Wins = wins,
                    Members = roster
                });
            }

            ViewBag.Q = q;
            ViewBag.SportFilter = sport;
            ViewBag.SportOptions = SportHelper.GetActiveSportNames(_context);
            return View(list);
        }

        public IActionResult Privacy() => View();

        public IActionResult Tournaments(string? status = null)
        {
            if (!IsAdmin()) return RedirectToAction("Login");

            SportHelper.EnsureSeeded(_context);
            var events = _context.Events.AsNoTracking()
                .OrderByDescending(e => e.Status == "Approved")
                .ThenBy(e => e.EventDate)
                .ToList();

            if (!string.IsNullOrWhiteSpace(status) && status != "All")
                events = events.Where(e => string.Equals(e.Status, status, StringComparison.OrdinalIgnoreCase)).ToList();

            var regCounts = _context.EventRegistrations.AsNoTracking()
                .GroupBy(r => r.EventId)
                .Select(g => new { EventId = g.Key, Count = g.Count() })
                .ToDictionary(x => x.EventId, x => x.Count);

            var allMatches = _context.Matches.AsNoTracking()
                .Where(m => m.EventId != null && m.Status != "Bye")
                .ToList();

            var cards = events.Select(e =>
            {
                var evMatches = allMatches.Where(m => m.EventId == e.Id).ToList();
                int done = evMatches.Count(m => m.Status == "Completed");
                int tot = evMatches.Count;
                return new TournamentCardVm
                {
                    Event = e,
                    RegisteredCount = regCounts.TryGetValue(e.Id, out var c) ? c : 0,
                    TotalMatches = tot,
                    CompletedMatches = done
                };
            }).ToList();

            ViewBag.StatusFilter = string.IsNullOrWhiteSpace(status) ? "All" : status;
            ViewBag.Venues = _context.Venues.AsNoTracking().OrderBy(v => v.Name).ToList();
            ViewBag.Sports = SportHelper.GetActiveSportNames(_context);
            return View(cards);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateTournament(Event ev)
        {
            if (!IsAdmin()) return RedirectToAction("Login");

            ModelState.Remove("OrganizerEmail");
            ModelState.Remove("Status");
            ModelState.Remove("InviteCode");

            if (ev.VenueId.HasValue && ev.VenueId.Value > 0)
            {
                var v = _context.Venues.FirstOrDefault(x => x.Id == ev.VenueId.Value);
                if (v == null)
                {
                    TempData["Error"] = "Selected venue was not found.";
                    return RedirectToAction("Tournaments");
                }
                ev.Venue = string.IsNullOrWhiteSpace(v.City) ? $"{v.Name}, {v.Address}" : $"{v.Name}, {v.Address}, {v.City}";
                ModelState.Remove("Venue");
            }
            else
            {
                ev.VenueId = null;
            }

            if (string.IsNullOrWhiteSpace(ev.Title) || string.IsNullOrWhiteSpace(ev.Sport) || string.IsNullOrWhiteSpace(ev.Venue))
            {
                TempData["Error"] = "Title, sport, and venue are required.";
                return RedirectToAction("Tournaments");
            }

            ev.EventDate = ev.EventDate.Date;
            var lastDay = (ev.EndDate ?? ev.EventDate).Date;
            if (lastDay < ev.EventDate)
            {
                TempData["Error"] = "End date cannot be before the start date.";
                return RedirectToAction("Tournaments");
            }
            ev.EndDate = lastDay.AddDays(1).AddSeconds(-1);
            ev.RegistrationDeadline = ev.RegistrationDeadline.Date.AddDays(1).AddSeconds(-1);

            if (ev.EventDate <= DateTime.Today)
            {
                TempData["Error"] = "Event date must be after today.";
                return RedirectToAction("Tournaments");
            }
            if (ev.RegistrationDeadline >= ev.EventDate)
            {
                TempData["Error"] = "Registration deadline must be before the event date.";
                return RedirectToAction("Tournaments");
            }
            if (ev.VenueId.HasValue)
            {
                var clash = (from b in _context.VenueBookings
                             join e in _context.Events on b.EventId equals e.Id
                             where b.VenueId == ev.VenueId.Value && e.Status != "Rejected" && e.Status != "Cancelled"
                                   && b.StartTime < ev.EndDate.Value && ev.EventDate < b.EndTime
                             select e).FirstOrDefault();
                if (clash != null)
                {
                    TempData["Error"] = $"Venue already booked for \"{clash.Title}\" ({clash.EventDate:dd MMM yyyy}).";
                    return RedirectToAction("Tournaments");
                }
            }

            if (ev.Format != "Knockout" && ev.Format != "League") ev.Format = "Single";
            if (ev.ParticipationType == "Team")
            {
                if (ev.MinTeamSize < 2) ev.MinTeamSize = 2;
                if (ev.MaxTeamSize < ev.MinTeamSize) ev.MaxTeamSize = ev.MinTeamSize;
            }
            else
            {
                ev.MinTeamSize = 0;
                ev.MaxTeamSize = 0;
            }

            if (ev.IsPrivate)
            {
                var code = (ev.InviteCode ?? "").Trim().ToUpperInvariant();
                if (code == "")
                {
                    const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
                    var rnd = new Random();
                    do { code = new string(Enumerable.Range(0, 6).Select(_ => chars[rnd.Next(chars.Length)]).ToArray()); }
                    while (_context.Events.Any(e => e.InviteCode == code));
                }
                ev.InviteCode = code;
            }
            else
            {
                ev.InviteCode = null;
            }

            ev.OrganizerEmail = SessEmail();
            ev.Status = "Approved";
            ev.CreatedAt = DateTime.Now;

            _context.Events.Add(ev);
            await _context.SaveChangesAsync();

            if (ev.VenueId.HasValue)
            {
                _context.VenueBookings.Add(new VenueBooking
                {
                    VenueId = ev.VenueId.Value,
                    EventId = ev.Id,
                    StartTime = ev.EventDate,
                    EndTime = ev.EndDate ?? ev.EventDate.AddHours(2),
                    CreatedAt = DateTime.Now
                });
                await _context.SaveChangesAsync();
            }

            if (!ev.IsPrivate)
            {
                try
                {
                    var playerEmails = _context.Players
                        .Where(p => p.Email != null && p.Email != "")
                        .Select(p => p.Email!)
                        .Distinct()
                        .ToList();
                    if (!playerEmails.Any(e => e.Equals("player@college.edu", StringComparison.OrdinalIgnoreCase)))
                        playerEmails.Add("player@college.edu");

                    foreach (var em in playerEmails)
                    {
                        await _notify.NotifyAsync(
                            em,
                            $"New {ev.Sport} Tournament Open",
                            $"\"{ev.Title}\" on {ev.EventDate:dd MMM yyyy} at {ev.Venue} is now open for registration.",
                            $"/PlayerEvents/Details/{ev.Id}",
                            "EventApproved",
                            $"ev-approved-{ev.Id}-{em.Trim().ToLowerInvariant()}");
                    }
                }
                catch { }
            }

            TempData["Success"] = $"Tournament \"{ev.Title}\" created and approved!";
            return RedirectToAction("Tournaments");
        }

        public IActionResult Matches(string? filter = null, int? eventId = null)
        {
            var role = HttpContext.Session.GetString("Role");
            if (string.IsNullOrEmpty(role)) return RedirectToAction("Login");

            try
            {
                // "Bye" knockout ke andar ka internal record hai, list me nahi dikhana
                var allMatches = MatchesForRole(_context.Matches.Where(m => m.Status != "Bye").OrderByDescending(m => m.MatchDate).ToList());
                if (eventId.HasValue && eventId.Value > 0)
                    allMatches = allMatches.Where(m => m.EventId == eventId.Value).ToList();

                ViewBag.ScheduledCount = allMatches.Count(m => m.Status == "Scheduled");
                ViewBag.LiveCount = allMatches.Count(m => m.Status == "Live");
                ViewBag.CompletedCount = allMatches.Count(m => m.Status == "Completed");
                ViewBag.ActiveFilter = filter ?? "All";
                ViewBag.EventFilterId = eventId;
                ViewBag.Role = role;
                var evQ = _context.Events.AsQueryable();
                if (role == "Organizer") { var em = SessEmail(); evQ = evQ.Where(e => e.OrganizerEmail == em); }
                else if (role == "Player") evQ = evQ.Where(e => !e.IsPrivate);
                ViewBag.Events = evQ.OrderByDescending(e => e.CreatedAt).ToList();
                ViewBag.Venues = _context.Venues.OrderBy(v => v.Name).ToList();
                ViewBag.SportOptions = SportHelper.GetActiveSportNames(_context);

                var filtered = string.IsNullOrWhiteSpace(filter) || filter == "All"
                    ? allMatches
                    : allMatches.Where(m => string.Equals(m.Status, filter, StringComparison.OrdinalIgnoreCase)).ToList();

                return View(filtered);
            }
            catch
            {
                ViewBag.ScheduledCount = 0;
                ViewBag.LiveCount = 0;
                ViewBag.CompletedCount = 0;
                ViewBag.ActiveFilter = filter ?? "All";
                ViewBag.Role = role;
                ViewBag.Events = new List<Event>();
                ViewBag.Venues = new List<Venue>();
                ViewBag.SportOptions = SportHelper.FallbackSports.ToList();
                return View(new List<Match>());
            }
        }

        public IActionResult Results(string? sport = null)
        {
            var role = HttpContext.Session.GetString("Role");
            if (string.IsNullOrEmpty(role)) return RedirectToAction("Login");

            try
            {
                var completed = MatchesForRole(_context.Matches
                    .Where(m => m.Status == "Completed")
                    .OrderByDescending(m => m.MatchDate)
                    .ToList());

                if (!string.IsNullOrWhiteSpace(sport) && sport != "All")
                {
                    completed = completed.Where(m => string.Equals(m.Sport, sport, StringComparison.OrdinalIgnoreCase)).ToList();
                }

                ViewBag.SelectedSport = sport ?? "All";
                ViewBag.SportOptions = SportHelper.GetActiveSportNames(_context);
                ViewBag.Role = role;
                return View(completed);
            }
            catch
            {
                ViewBag.SelectedSport = sport ?? "All";
                ViewBag.SportOptions = SportHelper.FallbackSports.ToList();
                ViewBag.Role = role;
                return View(new List<Match>());
            }
        }

        public IActionResult Venues() => IsAdmin() ? RedirectToAction("Index", "Venues") : RedirectToAction("Login");

        public IActionResult Sports()
        {
            if (!IsAdmin()) return RedirectToAction("Login");
            SportHelper.EnsureSeeded(_context);

            var cats = _context.SportCategories.AsNoTracking()
                .OrderByDescending(s => s.IsActive).ThenBy(s => s.Name).ToList();
            var events = _context.Events.AsNoTracking().ToList();
            var teams = _context.Teams.AsNoTracking().ToList();
            var players = _context.Players.AsNoTracking().ToList();
            var matches = _context.Matches.AsNoTracking().Where(m => m.Status != "Bye").ToList();
            var evSportById = events.ToDictionary(e => e.Id, e => e.Sport);

            var model = cats.Select(c => new SportOverviewVm
            {
                Category = c,
                EventsCount = events.Count(e => string.Equals(e.Sport, c.Name, StringComparison.OrdinalIgnoreCase)),
                TeamsCount = teams.Count(t => t.EventId != null && evSportById.TryGetValue(t.EventId.Value, out var sp) && string.Equals(sp, c.Name, StringComparison.OrdinalIgnoreCase)),
                PlayersCount = players.Count(p => string.Equals(p.Sport, c.Name, StringComparison.OrdinalIgnoreCase)),
                MatchesCount = matches.Count(m => string.Equals(m.Sport, c.Name, StringComparison.OrdinalIgnoreCase))
            }).ToList();

            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult AddSport(string name, string iconClass, string accentColor, string participationMode, int defaultWinPoints, string statMetrics, string? description)
        {
            if (!IsAdmin()) return RedirectToAction("Login");
            SportHelper.EnsureSeeded(_context);

            name = (name ?? "").Trim();
            if (name.Length < 2 || name.Length > 60)
            {
                TempData["Error"] = "Sport name must be between 2 and 60 characters.";
                return RedirectToAction("Sports");
            }
            if (_context.SportCategories.Any(s => s.Name.ToLower() == name.ToLower()))
            {
                TempData["Error"] = $"Sport \"{name}\" already exists.";
                return RedirectToAction("Sports");
            }

            _context.SportCategories.Add(new SportCategory
            {
                Name = name,
                IconClass = string.IsNullOrWhiteSpace(iconClass) ? "bi-trophy-fill" : iconClass.Trim(),
                AccentColor = string.IsNullOrWhiteSpace(accentColor) ? "#ff2f7d" : accentColor.Trim(),
                ParticipationMode = string.IsNullOrWhiteSpace(participationMode) ? "Both" : participationMode.Trim(),
                DefaultWinPoints = Math.Clamp(defaultWinPoints <= 0 ? 2 : defaultWinPoints, 1, 10),
                StatMetrics = string.IsNullOrWhiteSpace(statMetrics) ? "Points,Goals,Assists" : statMetrics.Trim(),
                Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
                IsActive = true,
                CreatedAt = DateTime.Now
            });
            _context.SaveChanges();
            TempData["Success"] = $"Added sport \"{name}\".";
            return RedirectToAction("Sports");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult UpdateSport(int id, string name, string iconClass, string accentColor, string participationMode, int defaultWinPoints, string statMetrics, string? description, bool isActive)
        {
            if (!IsAdmin()) return RedirectToAction("Login");
            var cat = _context.SportCategories.FirstOrDefault(s => s.Id == id);
            if (cat == null)
            {
                TempData["Error"] = "Sport category not found.";
                return RedirectToAction("Sports");
            }

            name = (name ?? "").Trim();
            if (name.Length < 2 || name.Length > 60)
            {
                TempData["Error"] = "Sport name must be between 2 and 60 characters.";
                return RedirectToAction("Sports");
            }
            if (_context.SportCategories.Any(s => s.Id != id && s.Name.ToLower() == name.ToLower()))
            {
                TempData["Error"] = $"Another sport named \"{name}\" already exists.";
                return RedirectToAction("Sports");
            }

            cat.Name = name;
            cat.IconClass = string.IsNullOrWhiteSpace(iconClass) ? "bi-trophy-fill" : iconClass.Trim();
            cat.AccentColor = string.IsNullOrWhiteSpace(accentColor) ? "#ff2f7d" : accentColor.Trim();
            cat.ParticipationMode = string.IsNullOrWhiteSpace(participationMode) ? "Both" : participationMode.Trim();
            cat.DefaultWinPoints = Math.Clamp(defaultWinPoints <= 0 ? 2 : defaultWinPoints, 1, 10);
            cat.StatMetrics = string.IsNullOrWhiteSpace(statMetrics) ? "Points" : statMetrics.Trim();
            cat.Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
            cat.IsActive = isActive;
            _context.SaveChanges();

            TempData["Success"] = $"Updated \"{cat.Name}\" settings.";
            return RedirectToAction("Sports");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult DeleteSport(int id)
        {
            if (!IsAdmin()) return RedirectToAction("Login");
            var cat = _context.SportCategories.FirstOrDefault(s => s.Id == id);
            if (cat == null) return RedirectToAction("Sports");

            bool inUse = _context.Events.Any(e => e.Sport.ToLower() == cat.Name.ToLower())
                      || _context.Matches.Any(m => m.Sport != null && m.Sport.ToLower() == cat.Name.ToLower());
            if (inUse)
            {
                cat.IsActive = false;
                _context.SaveChanges();
                TempData["Success"] = $"\"{cat.Name}\" has linked events/matches so it was deactivated instead of deleted.";
                return RedirectToAction("Sports");
            }

            _context.SportCategories.Remove(cat);
            _context.SaveChanges();
            TempData["Success"] = $"Deleted sport \"{cat.Name}\".";
            return RedirectToAction("Sports");
        }

        public IActionResult Preferences() => IsAdmin() ? View() : RedirectToAction("Login");
        public IActionResult PublicHome() => View();
        public IActionResult Explore() => View();
        public IActionResult Reports() => IsAdmin() ? View() : RedirectToAction("Login");

        public IActionResult MatchDetails(int? id = null)
        {
            var role = HttpContext.Session.GetString("Role");
            if (string.IsNullOrEmpty(role)) return RedirectToAction("Login");

            try
            {
                var match = id.HasValue
                    ? _context.Matches.FirstOrDefault(m => m.Id == id.Value)
                    : _context.Matches.OrderByDescending(m => m.Id).FirstOrDefault();

                if (match == null)
                {
                    ViewBag.Stats = new List<MatchPlayerStat>();
                    ViewBag.Players = _context.Players.OrderBy(p => p.FullName).ToList();
                    ViewBag.PlayerNames = _context.Players.ToDictionary(p => p.PlayerId, p => p.FullName ?? "Player");
                    ViewBag.SportMetrics = SportHelper.GetMetricsForSport(_context, null);
                    ViewBag.ScorePlaceholder = SportHelper.ScorePlaceholder(null);
                    ViewBag.ScoreHint = SportHelper.ScoreHint(null);
                    ViewBag.PlayerTeamMap = new Dictionary<int, string>();
                    ViewBag.Role = role;
                    return View(new Match());
                }

                if (!MatchesForRole(new List<Match> { match }).Any())
                {
                    TempData["Error"] = "You do not have access to this match.";
                    return RedirectToAction("Matches");
                }

                var matchStats = _context.MatchPlayerStats
                    .Where(s => s.MatchId == match.Id)
                    .OrderByDescending(s => s.Id)
                    .ToList();
                ViewBag.Stats = matchStats;

                // Resolve players + exact TeamA/TeamB mapping for this match
                var playerTeamMap = new Dictionary<int, string>();
                var eventTeamList = _context.Teams
                    .Where(t => (t.TeamName == match.TeamA || t.TeamName == match.TeamB)
                             && (!match.EventId.HasValue || t.EventId == match.EventId || t.EventId == null))
                    .ToList();
                var eventTeamIds = eventTeamList.Select(t => t.TeamId).ToList();
                var teamNameById = eventTeamList.ToDictionary(t => t.TeamId, t => t.TeamName);
                foreach (var tm in _context.TeamMembers.Where(m => eventTeamIds.Contains(m.TeamId)).ToList())
                {
                    if (teamNameById.TryGetValue(tm.TeamId, out var tname) && !playerTeamMap.ContainsKey(tm.PlayerId))
                        playerTeamMap[tm.PlayerId] = tname;
                }

                var playersQ = _context.Players.AsQueryable();
                if (role != "Admin")
                {
                    var ids = match.EventId.HasValue ? EventParticipantIds(match.EventId.Value) : new List<int>();
                    if (ids.Any())
                        playersQ = playersQ.Where(p => ids.Contains(p.PlayerId));
                }
                var playerList = playersQ.OrderBy(p => p.FullName).ToList();
                foreach (var pl in playerList)
                {
                    if (!playerTeamMap.ContainsKey(pl.PlayerId) && pl.TeamId.HasValue && teamNameById.TryGetValue(pl.TeamId.Value, out var tname))
                        playerTeamMap[pl.PlayerId] = tname;
                }

                ViewBag.Players = playerList;
                var names = playerList.ToDictionary(p => p.PlayerId, p => p.FullName ?? "Player");
                var statPlayerIds = matchStats.Select(s => s.PlayerId).Distinct().Where(i => !names.ContainsKey(i)).ToList();
                foreach (var sp in _context.Players.Where(p => statPlayerIds.Contains(p.PlayerId)).ToList())
                    names[sp.PlayerId] = sp.FullName ?? "Player";

                ViewBag.PlayerNames = names;
                ViewBag.PlayerTeamMap = playerTeamMap;

                var allMatchPlayersById = _context.Players.AsNoTracking()
                    .Where(p => playerTeamMap.Keys.Contains(p.PlayerId))
                    .ToDictionary(p => p.PlayerId);

                List<Player> BuildTeamRoster(string? targetTeamName, out int? capId)
                {
                    capId = null;
                    if (string.IsNullOrWhiteSpace(targetTeamName)) return new List<Player>();
                    var tmObj = eventTeamList.FirstOrDefault(t => string.Equals(t.TeamName, targetTeamName, StringComparison.OrdinalIgnoreCase));
                    capId = tmObj?.CaptainPlayerId;
                    var cid = capId;
                    var list = new List<Player>();
                    var seen = new HashSet<int>();
                    foreach (var kv in playerTeamMap)
                    {
                        if (string.Equals(kv.Value, targetTeamName, StringComparison.OrdinalIgnoreCase) &&
                            allMatchPlayersById.TryGetValue(kv.Key, out var pl) && seen.Add(pl.PlayerId))
                        {
                            list.Add(pl);
                        }
                    }
                    if (cid.HasValue && seen.Add(cid.Value))
                    {
                        var capPl = _context.Players.AsNoTracking().FirstOrDefault(p => p.PlayerId == cid.Value);
                        if (capPl != null)
                        {
                            list.Add(capPl);
                            names[capPl.PlayerId] = capPl.FullName ?? "Player";
                        }
                    }
                    return list.OrderByDescending(p => cid.HasValue && p.PlayerId == cid.Value).ThenBy(p => p.FullName).ToList();
                }

                ViewBag.TeamAPlayers = BuildTeamRoster(match.TeamA, out var capA);
                ViewBag.TeamBPlayers = BuildTeamRoster(match.TeamB, out var capB);
                ViewBag.TeamACaptainId = capA;
                ViewBag.TeamBCaptainId = capB;

                ViewBag.SportMetrics = SportHelper.GetMetricsForSport(_context, match.Sport);
                ViewBag.ScorePlaceholder = SportHelper.ScorePlaceholder(match.Sport);
                ViewBag.ScoreHint = SportHelper.ScoreHint(match.Sport);
                ViewBag.CanManage = CanManageEvent(match.EventId);
                ViewBag.Role = role;
                return View(match);
            }
            catch
            {
                ViewBag.Stats = new List<MatchPlayerStat>();
                ViewBag.Players = new List<Player>();
                ViewBag.TeamAPlayers = new List<Player>();
                ViewBag.TeamBPlayers = new List<Player>();
                ViewBag.PlayerNames = new Dictionary<int, string>();
                ViewBag.PlayerTeamMap = new Dictionary<int, string>();
                ViewBag.SportMetrics = SportHelper.GetMetricsForSport(_context, null);
                ViewBag.ScorePlaceholder = SportHelper.ScorePlaceholder(null);
                ViewBag.ScoreHint = SportHelper.ScoreHint(null);
                ViewBag.Role = role;
                return View(new Match());
            }
        }

        public IActionResult Players(string? q = null, string? sport = null, string? team = null)
        {
            if (!IsAdmin()) return RedirectToAction("Login");
            try
            {
                q = (q ?? "").Trim();
                sport = (sport ?? "").Trim();
                team = (team ?? "").Trim();

                var allPlayers = _context.Players.Include(p => p.Team).OrderBy(p => p.FullName).ToList();
                var allTeams = _context.Teams.AsNoTracking().ToDictionary(t => t.TeamId);
                var teamMembers = _context.TeamMembers.AsNoTracking().ToList();
                var regs = _context.EventRegistrations.AsNoTracking().ToList();
                var allStats = _context.MatchPlayerStats.AsNoTracking().ToList();
                var allMatches = _context.Matches.AsNoTracking().Where(m => m.Status == "Completed").ToList();

                var rows = new List<AdminPlayerVm>();
                foreach (var p in allPlayers)
                {
                    var myTeamIds = teamMembers.Where(m => m.PlayerId == p.PlayerId).Select(m => m.TeamId).ToList();
                    if (p.TeamId.HasValue) myTeamIds.Add(p.TeamId.Value);
                    var myTeams = myTeamIds.Distinct()
                        .Where(id => allTeams.ContainsKey(id))
                        .Select(id => allTeams[id].TeamName)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    int joinedEvents = regs.Where(r => r.PlayerId == p.PlayerId || (r.TeamId != null && myTeamIds.Contains(r.TeamId.Value)))
                        .Select(r => r.EventId).Distinct().Count();

                    var pStats = allStats.Where(s => s.PlayerId == p.PlayerId).ToList();
                    var statTotals = pStats
                        .Where(s => !string.Equals(s.StatName, "Out", StringComparison.OrdinalIgnoreCase))
                        .GroupBy(s => s.StatName)
                        .ToDictionary(g => g.Key, g => g.Sum(x => x.StatValue));

                    int matchesPlayed = pStats.Select(s => s.MatchId)
                        .Concat(allMatches.Where(m => myTeams.Any(tn =>
                            string.Equals(tn, m.TeamA, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(tn, m.TeamB, StringComparison.OrdinalIgnoreCase))).Select(m => m.Id))
                        .Distinct().Count();

                    if (q.Length > 0)
                    {
                        bool hit = (p.FullName != null && p.FullName.Contains(q, StringComparison.OrdinalIgnoreCase))
                                || (p.Email != null && p.Email.Contains(q, StringComparison.OrdinalIgnoreCase))
                                || (p.Mobile != null && p.Mobile.Contains(q, StringComparison.OrdinalIgnoreCase))
                                || myTeams.Any(t => t.Contains(q, StringComparison.OrdinalIgnoreCase));
                        if (!hit) continue;
                    }
                    if (!string.IsNullOrWhiteSpace(sport) && !string.Equals(p.Sport, sport, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!string.IsNullOrWhiteSpace(team) && !myTeams.Any(t => string.Equals(t, team, StringComparison.OrdinalIgnoreCase)))
                        continue;

                    rows.Add(new AdminPlayerVm
                    {
                        Player = p,
                        Teams = myTeams,
                        EventsJoined = joinedEvents,
                        MatchesPlayed = Math.Max(matchesPlayed, p.MatchesPlayed ?? 0),
                        StatTotals = statTotals
                    });
                }

                ViewBag.Q = q;
                ViewBag.SportFilter = sport;
                ViewBag.TeamFilter = team;
                ViewBag.SportOptions = SportHelper.GetActiveSportNames(_context);
                ViewBag.TeamOptions = allTeams.Values.Select(t => t.TeamName).Distinct().OrderBy(s => s).ToList();

                return View(rows);
            }
            catch { return View(new List<AdminPlayerVm>()); }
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

        public async Task<IActionResult> OpenNotification(int id)
        {
            var email = HttpContext.Session.GetString("UserEmail");
            if (string.IsNullOrEmpty(email)) return RedirectToAction("Login");

            var item = await _context.Notifications
                .FirstOrDefaultAsync(n => n.Id == id && n.UserEmail == email);
            if (item == null) return RedirectToAction("Notifications");

            if (!item.IsRead)
            {
                item.IsRead = true;
                await _context.SaveChangesAsync();
            }

            if (!string.IsNullOrWhiteSpace(item.LinkUrl) && item.LinkUrl.StartsWith("/"))
                return Redirect(item.LinkUrl);

            return RedirectToAction("Notifications");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteNotification(int id)
        {
            var email = HttpContext.Session.GetString("UserEmail");
            if (string.IsNullOrEmpty(email)) return RedirectToAction("Login");

            var item = await _context.Notifications
                .FirstOrDefaultAsync(n => n.Id == id && n.UserEmail == email);
            if (item != null)
            {
                _context.Notifications.Remove(item);
                await _context.SaveChangesAsync();
            }

            return RedirectToAction("Notifications");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ClearAllNotifications()
        {
            var email = HttpContext.Session.GetString("UserEmail");
            if (string.IsNullOrEmpty(email)) return RedirectToAction("Login");

            var mine = await _context.Notifications
                .Where(n => n.UserEmail == email)
                .ToListAsync();
            if (mine.Any())
            {
                _context.Notifications.RemoveRange(mine);
                await _context.SaveChangesAsync();
            }

            return RedirectToAction("Notifications");
        }

        [HttpGet]
        public async Task<IActionResult> UnreadNotificationCount()
        {
            var email = HttpContext.Session.GetString("UserEmail");
            if (string.IsNullOrEmpty(email)) return Json(new { count = 0 });

            var count = await _context.Notifications
                .CountAsync(n => n.UserEmail == email && !n.IsRead);
            return Json(new { count });
        }
    }

    // Register ke beech ka data (OTP verify hone tak session me rehta hai)
    public class PendingRegistration
    {
        public string Role { get; set; } = "Player";   // Player | Organizer
        public string FullName { get; set; } = "";
        public string Email { get; set; } = "";
        public string Mobile { get; set; } = "";
        public DateTime Dob { get; set; }
        public string Gender { get; set; } = "Male";
        public string Sport { get; set; } = "";
        public string PasswordHash { get; set; } = "";
        public DateTime CreatedUtc { get; set; }
    }

    public class TeamMemberVm
    {
        public int PlayerId { get; set; }
        public string FullName { get; set; } = "";
        public string? Email { get; set; }
        public string? Mobile { get; set; }
        public string? Sport { get; set; }
        public string? Role { get; set; }
        public bool IsCaptain { get; set; }
    }

    public class TeamCardVm
    {
        public int TeamId { get; set; }
        public string TeamName { get; set; } = "";
        public int? EventId { get; set; }
        public string? EventTitle { get; set; }
        public DateTime? EventDate { get; set; }
        public string Sport { get; set; } = "General";
        public string Lead { get; set; } = "";
        public string? PaymentStatus { get; set; }
        public int MatchesPlayed { get; set; }
        public int Wins { get; set; }
        public List<TeamMemberVm> Members { get; set; } = new();
    }

    public class TournamentCardVm
    {
        public Event Event { get; set; } = new();
        public int RegisteredCount { get; set; }
        public int TotalMatches { get; set; }
        public int CompletedMatches { get; set; }
    }

    public class SportOverviewVm
    {
        public SportCategory Category { get; set; } = new();
        public int EventsCount { get; set; }
        public int TeamsCount { get; set; }
        public int PlayersCount { get; set; }
        public int MatchesCount { get; set; }
    }

    public class AdminPlayerVm
    {
        public Player Player { get; set; } = new();
        public List<string> Teams { get; set; } = new();
        public int EventsJoined { get; set; }
        public int MatchesPlayed { get; set; }
        public Dictionary<string, int> StatTotals { get; set; } = new();
    }
}
