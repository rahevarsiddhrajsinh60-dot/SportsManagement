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
            return isDev ? "Server error: " + ex.Message : "Something went wrong. Please try again.";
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
            catch (Exception ex) { _logger.LogError(ex, "SaveMatchResult failed"); }
            return RedirectToAction("Matches");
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

                // Real MatchPlayerStats se player ke TotalRuns aur TotalWickets recalculate karo
                player.TotalRuns = _context.MatchPlayerStats
                    .Where(s => s.PlayerId == playerId && s.StatName.ToLower() == "runs")
                    .Sum(s => s.StatValue);

                player.TotalWickets = _context.MatchPlayerStats
                    .Where(s => s.PlayerId == playerId && s.StatName.ToLower() == "wickets")
                    .Sum(s => s.StatValue);

                _context.SaveChanges();
                TempData["Success"] = $"Saved {cleanStat} ({statValue}) for {player.FullName ?? "Player"}.";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "AddMatchPlayerStat failed");
                TempData["Error"] = "Could not save player stat.";
            }

            return RedirectToAction("MatchDetails", new { id = matchId });
        }

        // ---------------------------------------------------------
        // 7. OTHER VIEWS (PAGES)
        // ---------------------------------------------------------
        public IActionResult Teams() => IsAdmin() ? View() : RedirectToAction("Login");
        public IActionResult Privacy() => View();
        public IActionResult Tournaments() => IsAdmin() ? View() : RedirectToAction("Login");

        public IActionResult Matches(string? filter = null)
        {
            var role = HttpContext.Session.GetString("Role");
            if (string.IsNullOrEmpty(role)) return RedirectToAction("Login");

            try
            {
                // "Bye" knockout ke andar ka internal record hai, list me nahi dikhana
                var allMatches = MatchesForRole(_context.Matches.Where(m => m.Status != "Bye").OrderByDescending(m => m.MatchDate).ToList());
                ViewBag.ScheduledCount = allMatches.Count(m => m.Status == "Scheduled");
                ViewBag.LiveCount = allMatches.Count(m => m.Status == "Live");
                ViewBag.CompletedCount = allMatches.Count(m => m.Status == "Completed");
                ViewBag.ActiveFilter = filter ?? "All";
                ViewBag.Role = role;
                var evQ = _context.Events.AsQueryable();
                if (role == "Organizer") { var em = SessEmail(); evQ = evQ.Where(e => e.OrganizerEmail == em); }
                else if (role == "Player") evQ = evQ.Where(e => !e.IsPrivate);
                ViewBag.Events = evQ.OrderByDescending(e => e.CreatedAt).ToList();
                ViewBag.Venues = _context.Venues.OrderBy(v => v.Name).ToList();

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
                ViewBag.Role = role;
                return View(completed);
            }
            catch
            {
                ViewBag.SelectedSport = sport ?? "All";
                ViewBag.Role = role;
                return View(new List<Match>());
            }
        }

        public IActionResult Venues() => IsAdmin() ? RedirectToAction("Index", "Venues") : RedirectToAction("Login");
        public IActionResult Sports() => IsAdmin() ? View() : RedirectToAction("Login");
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
                    ViewBag.Role = role;
                    return View(new Match());
                }

                if (!MatchesForRole(new List<Match> { match }).Any())
                {
                    TempData["Error"] = "You do not have access to this match.";
                    return RedirectToAction("Matches");
                }

                ViewBag.Stats = _context.MatchPlayerStats
                    .Where(s => s.MatchId == match.Id)
                    .OrderByDescending(s => s.Id)
                    .ToList();

                // Admin ko sab players; baaki ko sirf is match ke event ke participants
                var playersQ = _context.Players.AsQueryable();
                if (role != "Admin")
                {
                    var ids = match.EventId.HasValue ? EventParticipantIds(match.EventId.Value) : new List<int>();
                    playersQ = playersQ.Where(p => ids.Contains(p.PlayerId));
                }
                var playerList = playersQ.OrderBy(p => p.FullName).ToList();
                ViewBag.Players = playerList;
                var names = playerList.ToDictionary(p => p.PlayerId, p => p.FullName ?? "Player");
                var statPlayerIds = ((List<MatchPlayerStat>)ViewBag.Stats).Select(s => s.PlayerId).Distinct().Where(i => !names.ContainsKey(i)).ToList();
                foreach (var sp in _context.Players.Where(p => statPlayerIds.Contains(p.PlayerId)).ToList())
                    names[sp.PlayerId] = sp.FullName ?? "Player";
                ViewBag.PlayerNames = names;
                ViewBag.CanManage = CanManageEvent(match.EventId);
                ViewBag.Role = role;
                return View(match);
            }
            catch
            {
                ViewBag.Stats = new List<MatchPlayerStat>();
                ViewBag.Players = new List<Player>();
                ViewBag.PlayerNames = new Dictionary<int, string>();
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
                var query = _context.Players.Include(p => p.Team).AsQueryable();
                if (q.Length > 0)
                    query = query.Where(p => (p.FullName != null && p.FullName.Contains(q))
                                          || (p.Email != null && p.Email.Contains(q))
                                          || (p.Mobile != null && p.Mobile.Contains(q)));
                if (!string.IsNullOrWhiteSpace(sport)) query = query.Where(p => p.Sport == sport);
                if (!string.IsNullOrWhiteSpace(team)) query = query.Where(p => p.Team != null && p.Team.TeamName == team);

                ViewBag.Q = q;
                ViewBag.SportFilter = sport ?? "";
                ViewBag.TeamFilter = team ?? "";
                ViewBag.SportOptions = _context.Players.Where(p => p.Sport != null && p.Sport != "")
                    .Select(p => p.Sport!).Distinct().OrderBy(s => s).ToList();
                ViewBag.TeamOptions = _context.Teams.Select(t => t.TeamName).Distinct().OrderBy(s => s).ToList();

                var allPlayers = query.OrderBy(p => p.FullName).ToList();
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
}
