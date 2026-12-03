using Microsoft.AspNetCore.Mvc;
using SportsManagement.Models;
using SportsManagement.Services;

namespace SportsManagement.Controllers
{
    public class EventsController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly INotificationService _notify;

        public EventsController(ApplicationDbContext context, INotificationService notify)
        {
            _context = context;
            _notify = notify;
        }

        // Sirf logged-in Organizer hi events bana ya dekh sakta hai
        private bool IsOrganizer()
        {
            return HttpContext.Session.GetString("Role") == "Organizer";
        }

        [HttpGet]
        public IActionResult Create()
        {
            if (!IsOrganizer()) return RedirectToAction("Login", "Home");

            return View(new Event
            {
                EventDate = DateTime.Now.AddDays(14),
                RegistrationDeadline = DateTime.Now.AddDays(10),
                MaxParticipants = 16,
                MinTeamSize = 5,
                MaxTeamSize = 11
            });
        }

        [HttpPost]
        public async Task<IActionResult> Create(Event ev)
        {
            if (!IsOrganizer()) return RedirectToAction("Login", "Home");

            // Ye fields hum server par set karte hain, form se nahi aate
            ModelState.Remove("OrganizerEmail");
            ModelState.Remove("Status");

            // Business rules
            if (ev.EventDate <= DateTime.Now)
                ModelState.AddModelError("EventDate", "Event date must be in the future.");

            if (ev.RegistrationDeadline >= ev.EventDate)
                ModelState.AddModelError("RegistrationDeadline", "Deadline must be before the event date.");

            if (ev.ParticipationType == "Team")
            {
                if (ev.MinTeamSize < 2)
                    ModelState.AddModelError("MinTeamSize", "Minimum team size must be at least 2.");
                if (ev.MaxTeamSize < ev.MinTeamSize)
                    ModelState.AddModelError("MaxTeamSize", "Max team size cannot be less than min.");
            }
            else
            {
                ev.MinTeamSize = 0;
                ev.MaxTeamSize = 0;
            }

            if (!ModelState.IsValid) return View(ev);

            ev.OrganizerEmail = HttpContext.Session.GetString("UserEmail") ?? "";
            ev.Status = "Pending";
            ev.CreatedAt = DateTime.Now;

            _context.Events.Add(ev);
            await _context.SaveChangesAsync();

            // Admin ko notification
            await _notify.NotifyAsync("admin@college.edu", "New Event Pending",
                $"\"{ev.Title}\" is waiting for your approval.");

            TempData["Success"] = "Event submitted! It will be visible to players after Admin approval.";
            return RedirectToAction("MyEvents");
        }

        public IActionResult MyEvents()
        {
            if (!IsOrganizer()) return RedirectToAction("Login", "Home");

            var email = HttpContext.Session.GetString("UserEmail") ?? "";
            var list = _context.Events
                .Where(e => e.OrganizerEmail == email)
                .OrderByDescending(e => e.CreatedAt)
                .ToList();
            return View(list);
        }
    }
}