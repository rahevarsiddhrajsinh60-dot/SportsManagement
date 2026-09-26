using Microsoft.AspNetCore.Mvc;
using SportsManagement.Models;
using System.Diagnostics;
using System.Linq;
using Microsoft.EntityFrameworkCore;

namespace SportsManagement.Controllers
{
    public class HomeController : Controller
    {
        private readonly ILogger<HomeController> _logger;
        private readonly ApplicationDbContext _context;

        public HomeController(ILogger<HomeController> logger, ApplicationDbContext context)
        {
            _logger = logger;
            _context = context;
        }

        public IActionResult Index()
        {
            // Existing stat counts (KEPT INTACT)
            ViewBag.TotalPlayers = _context.Players.Count();
            ViewBag.TotalTeams = _context.Teams.Count();

            // Existing logic: Fetching players and joining the Teams table
            var recentPlayers = _context.Players.Include(p => p.Team).ToList();

            // Passing the recentPlayers data to the view
            return View(recentPlayers);
        }

        // ADDED FEATURE: Opens the Add Player form page
        [HttpGet]
        public IActionResult AddPlayer()
        {
            // Fetch teams so we can show them in a dropdown menu
            ViewBag.Teams = _context.Teams.ToList();
            return View();
        }

        // ADDED FEATURE: Saves the new player to SQL and goes back to Dashboard
        [HttpPost]
        public IActionResult AddPlayer(Player player)
        {
            _context.Players.Add(player);
            _context.SaveChanges();

            return RedirectToAction("Index");


        }
        // --- NAYA FEATURE: EDIT PLAYER (GET) ---
        [HttpGet]
        public IActionResult EditPlayer(int id)
        {
            // ID ke hisaab se player ko database se dhoondho
            var player = _context.Players.Find(id);
            if (player == null)
            {
                return NotFound();
            }

            // Teams list bhejo dropdown ke liye
            ViewBag.Teams = _context.Teams.ToList();
            return View(player);
        }

        // --- NAYA FEATURE: EDIT PLAYER (POST) ---
        [HttpPost]
        public IActionResult EditPlayer(Player player)
        {
            _context.Players.Update(player);
            _context.SaveChanges();

            return RedirectToAction("Index");
        }

        // --- NAYA FEATURE: DELETE PLAYER ---
        public IActionResult DeletePlayer(int id)
        {
            var player = _context.Players.Find(id);
            if (player != null)
            {
                _context.Players.Remove(player);
                _context.SaveChanges();
            }
            return RedirectToAction("Index");
        }
        // --- NAYA FEATURE: ADD TEAM (GET) ---
        [HttpGet]
        public IActionResult AddTeam()
        {
            return View();
        }

        // --- NAYA FEATURE: ADD TEAM (POST) ---
        [HttpPost]
        public IActionResult AddTeam(Team team)
        {
            if (ModelState.IsValid)
            {
                _context.Teams.Add(team);
                _context.SaveChanges();
                // Team save hone ke baad wapas Teams page par bhej do
                return RedirectToAction("Teams");
            }
            return View(team);
        }

        // NAYA ADD KIYA HUA FEATURE: Opens the Teams UI Page
        public IActionResult Teams()
        {
            return View();
        }

        public IActionResult Privacy()
        {
            return View();
        }
        // --- NAYA FEATURE: TOURNAMENTS PAGE ---
        public IActionResult Tournaments()
        {
            return View();
        }
        // --- NAYA FEATURE: MATCHES PAGE ---
        public IActionResult Matches()
        {
            return View();
        }
        // --- NAYA FEATURE: RESULTS PAGE ---
        public IActionResult Results()
        {
            return View();
        }

        // --- NAYA FEATURE: VENUES PAGE ---
        public IActionResult Venues()
        {
            return View();
        }
        // --- NAYA FEATURE: SPORTS PAGE ---
        public IActionResult Sports()
        {
            return View();
        }

        // --- NAYA FEATURE: ALL PLAYERS PAGE ---
        public IActionResult Players()
        {
            // Database se saare players aur unki team fetch karke View me bhej rahe hain
            var allPlayers = _context.Players.Include(p => p.Team).ToList();
            return View(allPlayers);
        }
        // --- NAYA FEATURE: SETTINGS / PREFERENCES ---
        public IActionResult Preferences()
        {
            return View();
        }
        // --- NAYA FEATURE: PUBLIC HOME PAGE ---
        public IActionResult PublicHome()
        {
            return View();
        }

        // --- NAYA FEATURE: LOGIN PAGE ---
        public IActionResult Login()
        {
            return View();
        }
        // --- NAYA FEATURE: PUBLIC EXPLORE PAGE ---
        public IActionResult Explore()
        {
            return View();
        }
        // --- NAYA FEATURE: PLAYER DASHBOARD ---
        public IActionResult PlayerDashboard()
        {
            return View();
        }

        // --- NAYA FEATURE: COACH DASHBOARD ---
        public IActionResult CoachDashboard()
        {
            return View();
        }
        // --- NAYA FEATURE: REPORTS PAGE ---
        public IActionResult Reports()
        {
            return View();
        }

        // --- NAYA FEATURE: DETAILED SCORE ENTRY (MATCH DETAILS) ---
        public IActionResult MatchDetails()
        {
            return View();
        }
        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        public IActionResult Error()
        {
            return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
        }
    }
}