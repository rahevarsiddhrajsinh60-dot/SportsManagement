using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SportsManagement.Models;

namespace SportsManagement.Controllers
{
    public class HomeController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly ILogger<HomeController> _logger;

        public HomeController(ApplicationDbContext context, ILogger<HomeController> logger)
        {
            _context = context;
            _logger = logger;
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
                // Agar database lock ya table missing ho, tab bhi page crash ya time out nahi hoga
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
            try
            {
                ViewBag.Teams = _context.Teams.ToList();
            }
            catch
            {
                ViewBag.Teams = new List<Team>();
            }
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
            catch
            {
                return RedirectToAction("Index");
            }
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
        public IActionResult AddTeam()
        {
            return View();
        }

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
        // 4. AUTHENTICATION, REGISTRATION & LOGOUT
        // ---------------------------------------------------------
        [HttpGet]
        public IActionResult Login()
        {
            return View();
        }

        [HttpPost]
        public IActionResult Login(string email, string password)
        {
            if (email == "admin@college.edu" && password == "admin123")
                return RedirectToAction("Index");
            else if (email == "coach@college.edu" && password == "coach123")
                return RedirectToAction("CoachDashboard");
            else if (email == "player@college.edu" && password == "player123")
                return RedirectToAction("PlayerDashboard");

            // Database me registered player check
            try
            {
                var player = _context.Players.FirstOrDefault(p => p.Email == email && p.Password == password);
                if (player != null)
                {
                    ViewBag.PlayerName = player.FullName ?? "Player";
                    return RedirectToAction("PlayerDashboard");
                }
            }
            catch { }

            ViewBag.Error = "Invalid Email or Password!";
            return View();
        }

        [HttpPost]
        public IActionResult Register(string fullName, string email, string mobile, DateTime dob, string gender, string sport, string password)
        {
            try
            {
                var newPlayer = new Player
                {
                    FullName = fullName,
                    Email = email,
                    Mobile = mobile,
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

        // --- LOGOUT ACTION: First page (PublicHome) par redirect karega ---
        public IActionResult Logout()
        {
            return RedirectToAction("PublicHome");
        }

        // ---------------------------------------------------------
        // 5. ROLE DASHBOARDS
        // ---------------------------------------------------------
        public IActionResult PlayerDashboard()
        {
            ViewBag.PlayerName = "Rahul Patel";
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
            ViewBag.CoachName = "Vikram Desai";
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

        // ---------------------------------------------------------
        // 6. MATCH SCORE ENTRY BACKEND
        // ---------------------------------------------------------
        [HttpPost]
        public IActionResult SaveMatchResult(int matchId, string teamAScore, string teamBScore, string winner, string resultDescription)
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
                }
            }
            catch { }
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
            catch
            {
                return View(new List<Player>());
            }
        }

        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        public IActionResult Error()
        {
            return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
        }
    }
    sdsjd
}
