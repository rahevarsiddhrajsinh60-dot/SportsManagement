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

        public IActionResult Privacy()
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