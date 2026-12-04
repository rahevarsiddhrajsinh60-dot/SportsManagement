using Microsoft.AspNetCore.Mvc;
using SportsManagement.Services;

namespace SportsManagement.Controllers
{
    // Testing ke liye: Admin "Run now" dabaye to reminders turant chalte hain (5 minute ruknay ki zaroorat nahi)
    public class RemindersController : Controller
    {
        private readonly ReminderRunner _runner;
        public RemindersController(ReminderRunner runner) { _runner = runner; }

        [HttpGet]
        public async Task<IActionResult> RunNow()
        {
            if (HttpContext.Session.GetString("Role") != "Admin")
                return RedirectToAction("Login", "Home");

            var r = await _runner.RunAsync();
            return Json(new
            {
                ok = true,
                at = DateTime.Now.ToString("dd MMM yyyy HH:mm:ss"),
                eventReminders = r.EventReminders,
                matchStartReminders = r.MatchStartReminders,
                resultDueReminders = r.ResultDueReminders,
                total = r.Total,
                note = r.Total == 0 ? "Nothing new to send (either no event/match in the reminder window, or reminders were already sent)." : "Done."
            });
        }
    }
}
