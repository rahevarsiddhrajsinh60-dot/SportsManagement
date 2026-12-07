using Microsoft.AspNetCore.Mvc;
using SportsManagement.Models;
using SportsManagement.Services;

namespace SportsManagement.Controllers
{
    // Venue master: Admin sab manage karta hai, Organizer naya venue add kar sakta hai
    public class VenuesController : Controller
    {
        private readonly ApplicationDbContext _context;
        public VenuesController(ApplicationDbContext context) { _context = context; }

        private string Role() => HttpContext.Session.GetString("Role") ?? "";
        private bool CanUse() => Role() == "Admin" || Role() == "Organizer";

        public IActionResult Index()
        {
            if (!CanUse()) return RedirectToAction("Login", "Home");

            var venues = _context.Venues.OrderBy(v => v.Name).ToList();
            var usage = _context.Events
                .Where(e => e.VenueId != null && e.Status != "Rejected" && e.Status != "Cancelled")
                .Select(e => e.VenueId!.Value).ToList()
                .GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
            ViewBag.Usage = usage;
            ViewBag.IsAdmin = Role() == "Admin";
            return View(venues);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Save(Venue form)
        {
            if (!CanUse()) return RedirectToAction("Login", "Home");

            ModelState.Remove("AddedByEmail");
            if (!string.IsNullOrWhiteSpace(form.MapLink))
            {
                var normalized = MapHelper.NormalizeExternalUrl(form.MapLink);
                if (string.IsNullOrEmpty(normalized))
                    ModelState.AddModelError("MapLink", "Map link must be a valid URL starting with http:// or https://");
                else
                    form.MapLink = normalized;
            }

            if (!ModelState.IsValid)
            {
                TempData["Error"] = string.Join(" ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage));
                return RedirectToAction("Index");
            }

            if (form.Id == 0)
            {
                form.AddedByEmail = HttpContext.Session.GetString("UserEmail");
                form.CreatedAt = DateTime.Now;
                _context.Venues.Add(form);
                TempData["Success"] = "Venue added.";
            }
            else
            {
                if (Role() != "Admin") { TempData["Error"] = "Only Admin can edit a venue."; return RedirectToAction("Index"); }
                var v = _context.Venues.FirstOrDefault(x => x.Id == form.Id);
                if (v == null) { TempData["Error"] = "Venue not found."; return RedirectToAction("Index"); }
                v.Name = form.Name; v.Address = form.Address; v.City = form.City;
                v.MapLink = form.MapLink; v.Capacity = form.Capacity;
                TempData["Success"] = "Venue updated.";
            }
            _context.SaveChanges();
            return RedirectToAction("Index");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Delete(int id)
        {
            if (Role() != "Admin") return RedirectToAction("Login", "Home");

            var v = _context.Venues.FirstOrDefault(x => x.Id == id);
            if (v == null) { TempData["Error"] = "Venue not found."; return RedirectToAction("Index"); }

            if (_context.Events.Any(e => e.VenueId == id && e.Status != "Rejected" && e.Status != "Cancelled" && e.Status != "Completed"))
            {
                TempData["Error"] = "This venue has active events. Cancel or finish them first.";
                return RedirectToAction("Index");
            }

            // purane (rejected/cancelled/completed) events se venue link hata do, text bacha rahega
            foreach (var e in _context.Events.Where(e => e.VenueId == id)) e.VenueId = null;
            _context.VenueBookings.RemoveRange(_context.VenueBookings.Where(b => b.VenueId == id));
            _context.Venues.Remove(v);
            _context.SaveChanges();
            TempData["Success"] = "Venue deleted.";
            return RedirectToAction("Index");
        }
    }
}
