using Microsoft.EntityFrameworkCore;
using SportsManagement.Models;

namespace SportsManagement.Services
{
    public class ReminderResult
    {
        public int EventReminders { get; set; }      // 2 din / 24 ghante pehle
        public int MatchStartReminders { get; set; } // match shuru hone se pehle
        public int ResultDueReminders { get; set; }  // match ho gaya par score nahi daala
        public int Total => EventReminders + MatchStartReminders + ResultDueReminders;
    }

    // ------------------------------------------------------------------
    // ReminderRunner: asli kaam yahan hota hai. Background service aur
    // Admin ka "Run now" button dono isi ko chalate hain.
    // Duplicate kabhi nahi banta: har reminder ki DedupeKey hoti hai.
    // ------------------------------------------------------------------
    public class ReminderRunner
    {
        private const string AdminEmail = "admin@college.edu";

        private readonly ApplicationDbContext _db;
        private readonly INotificationService _notify;
        private readonly ILogger<ReminderRunner> _log;

        public ReminderRunner(ApplicationDbContext db, INotificationService notify, ILogger<ReminderRunner> log)
        {
            _db = db;
            _notify = notify;
            _log = log;
        }

        public async Task<ReminderResult> RunAsync(DateTime? nowOverride = null)
        {
            var now = nowOverride ?? DateTime.Now;
            var result = new ReminderResult();

            try { result.EventReminders = await EventRemindersAsync(now); }
            catch (Exception ex) { _log.LogError(ex, "Event reminders failed"); }

            try { result.MatchStartReminders = await MatchStartRemindersAsync(now); }
            catch (Exception ex) { _log.LogError(ex, "Match start reminders failed"); }

            try { result.ResultDueReminders = await ResultDueRemindersAsync(now); }
            catch (Exception ex) { _log.LogError(ex, "Result due reminders failed"); }

            return result;
        }

        // ------------------------------------------------------------------
        // 1) EVENT: 2 din aur 24 ghante pehle
        //    Sirf Approved events. Event ki date badal jaye to naye reminder bante hain.
        // ------------------------------------------------------------------
        private async Task<int> EventRemindersAsync(DateTime now)
        {
            int sent = 0;
            var events = await _db.Events.AsNoTracking()
                .Where(e => e.Status == "Approved" && e.EventDate > now && e.EventDate <= now.AddHours(48))
                .ToListAsync();

            foreach (var ev in events)
            {
                var remaining = ev.EventDate - now;
                bool dayBefore = remaining <= TimeSpan.FromHours(24);
                string tag = dayBefore ? "24H" : "2D";
                string key = $"EV{ev.Id}-{tag}-{ev.EventDate:yyyyMMddHHmm}";
                string when = ev.EventDate.ToString("dd MMM, hh:mm tt");

                string headline = dayBefore
                    ? $"starts in about {Math.Max(1, (int)Math.Round(remaining.TotalHours))} hour(s)"
                    : "starts in 2 days";
                string title = dayBefore ? "Event in 24 hours" : "Event in 2 days";

                // Players aur team members
                foreach (var p in await GetEventParticipantsAsync(ev.Id))
                {
                    string msg = $"\"{ev.Title}\" {headline} ({when}) at {ev.Venue}.";
                    if (p.PaymentPending) msg += " Your payment is still pending, please pay to confirm your spot.";

                    if (await _notify.NotifyAsync(p.Email, title, msg,
                            $"/PlayerEvents/Details/{ev.Id}", "Reminder", key))
                        sent++;
                }

                // Organizer ko bhi
                if (!string.IsNullOrWhiteSpace(ev.OrganizerEmail))
                {
                    int regs = await _db.EventRegistrations.CountAsync(r => r.EventId == ev.Id);
                    string msg = $"Your event \"{ev.Title}\" {headline} ({when}). Registrations so far: {regs}/{ev.MaxParticipants}.";
                    if (await _notify.NotifyAsync(ev.OrganizerEmail, title, msg,
                            $"/Events/Details/{ev.Id}", "Reminder", key))
                        sent++;
                }
            }
            return sent;
        }

        // ------------------------------------------------------------------
        // 2) MATCH START: shuru hone se 60 minute pehle (aur 30 minute late tak)
        // ------------------------------------------------------------------
        private async Task<int> MatchStartRemindersAsync(DateTime now)
        {
            int sent = 0;
            var from = now.AddMinutes(-30);
            var to = now.AddMinutes(60);

            var matches = await _db.Matches.AsNoTracking()
                .Where(m => m.Status == "Scheduled" && m.MatchDate != null && m.MatchDate >= from && m.MatchDate <= to)
                .ToListAsync();

            foreach (var m in matches)
            {
                var mins = (int)Math.Round((m.MatchDate!.Value - now).TotalMinutes);
                string headline = mins > 1 ? $"starts in about {mins} minutes" : "is about to start";
                string msg = $"{m.TeamA} vs {m.TeamB} {headline}" +
                             (string.IsNullOrWhiteSpace(m.Venue) ? "." : $" at {m.Venue}.");
                string key = $"MT{m.Id}-START-{m.MatchDate:yyyyMMddHHmm}";

                foreach (var email in await GetMatchParticipantEmailsAsync(m))
                {
                    if (await _notify.NotifyAsync(email, "Match starting soon", msg,
                            $"/Home/MatchDetails/{m.Id}", "MatchStart", key))
                        sent++;
                }
            }
            return sent;
        }

        // ------------------------------------------------------------------
        // 3) RESULT DUE: match ko 3 ghante ho gaye, status Completed nahi hua
        //    Sirf pichhle 3 din ke matches, taaki purane test matches par spam na ho.
        // ------------------------------------------------------------------
        private async Task<int> ResultDueRemindersAsync(DateTime now)
        {
            int sent = 0;
            var overdueBefore = now.AddHours(-3);
            var oldest = now.AddDays(-3);

            var matches = await _db.Matches.AsNoTracking()
                .Where(m => (m.Status == "Scheduled" || m.Status == "Live")
                            && m.MatchDate != null && m.MatchDate <= overdueBefore && m.MatchDate >= oldest)
                .ToListAsync();

            foreach (var m in matches)
            {
                string owner = AdminEmail;
                if (m.EventId.HasValue)
                {
                    var org = await _db.Events.AsNoTracking()
                        .Where(e => e.Id == m.EventId.Value)
                        .Select(e => e.OrganizerEmail)
                        .FirstOrDefaultAsync();
                    if (!string.IsNullOrWhiteSpace(org)) owner = org;
                }

                string msg = $"{m.TeamA} vs {m.TeamB} was scheduled for {m.MatchDate:dd MMM, hh:mm tt}. " +
                             "Please update the score and mark it Completed.";
                string key = $"MT{m.Id}-RESULT";

                if (await _notify.NotifyAsync(owner, "Match result pending", msg,
                        $"/Home/MatchDetails/{m.Id}", "ResultDue", key))
                    sent++;
            }
            return sent;
        }

        // ------------------------------------------------------------------
        // Helpers
        // ------------------------------------------------------------------
        private record Participant(string Email, bool PaymentPending);

        // Event ke registered players (individual + team members). Team event me captain ko payment note.
        private async Task<List<Participant>> GetEventParticipantsAsync(int eventId)
        {
            var regs = await _db.EventRegistrations.AsNoTracking().Where(r => r.EventId == eventId).ToListAsync();
            var pending = new Dictionary<int, bool>();

            foreach (var r in regs.Where(r => r.PlayerId.HasValue))
            {
                int pid = r.PlayerId!.Value;
                pending[pid] = (pending.TryGetValue(pid, out var old) && old) || r.PaymentStatus == "Pending";
            }

            var teamIds = regs.Where(r => r.TeamId.HasValue).Select(r => r.TeamId!.Value).Distinct().ToList();
            if (teamIds.Any())
            {
                var members = await _db.TeamMembers.AsNoTracking().Where(m => teamIds.Contains(m.TeamId)).ToListAsync();
                foreach (var m in members) pending.TryAdd(m.PlayerId, false);

                var teams = await _db.Teams.AsNoTracking().Where(t => teamIds.Contains(t.TeamId)).ToListAsync();
                foreach (var r in regs.Where(r => r.TeamId.HasValue && r.PaymentStatus == "Pending"))
                {
                    var captain = teams.FirstOrDefault(t => t.TeamId == r.TeamId)?.CaptainPlayerId;
                    if (captain.HasValue) pending[captain.Value] = true;
                }
            }

            var ids = pending.Keys.ToList();
            var players = await _db.Players.AsNoTracking()
                .Where(p => ids.Contains(p.PlayerId) && p.Email != null && p.Email != "")
                .Select(p => new { p.PlayerId, p.Email })
                .ToListAsync();

            return players.Select(p => new Participant(p.Email!, pending[p.PlayerId])).ToList();
        }

        // Match ki dono teams ke players. Team na mile to us event ke saare participants.
        private async Task<List<string>> GetMatchParticipantEmailsAsync(Match m)
        {
            var names = new[] { m.TeamA, m.TeamB }
                .Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()).ToList();

            var teamQuery = _db.Teams.AsNoTracking().Where(t => names.Contains(t.TeamName));
            if (m.EventId.HasValue)
            {
                var eid = m.EventId.Value;
                teamQuery = teamQuery.Where(t => t.EventId == eid);
            }
            var teamIds = await teamQuery.Select(t => t.TeamId).ToListAsync();

            if (teamIds.Any())
            {
                var viaTeam = await _db.Players.AsNoTracking().Where(p => p.TeamId != null && teamIds.Contains(p.TeamId.Value))
                    .Select(p => p.PlayerId).ToListAsync();
                var viaMembers = await _db.TeamMembers.AsNoTracking().Where(x => teamIds.Contains(x.TeamId))
                    .Select(x => x.PlayerId).ToListAsync();
                var ids = viaTeam.Concat(viaMembers).Distinct().ToList();

                return await _db.Players.AsNoTracking()
                    .Where(p => ids.Contains(p.PlayerId) && p.Email != null && p.Email != "")
                    .Select(p => p.Email!).Distinct().ToListAsync();
            }

            if (m.EventId.HasValue)
                return (await GetEventParticipantsAsync(m.EventId.Value)).Select(p => p.Email).Distinct().ToList();

            return new List<string>();
        }
    }

    // ------------------------------------------------------------------
    // Background service: app chalte hi shuru, har N minute me ReminderRunner chalata hai.
    // appsettings.json me badal sakte ho:  "Reminders": { "Enabled": true, "IntervalMinutes": 5 }
    // ------------------------------------------------------------------
    public class ReminderBackgroundService : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly IConfiguration _config;
        private readonly ILogger<ReminderBackgroundService> _log;

        public ReminderBackgroundService(IServiceScopeFactory scopes, IConfiguration config, ILogger<ReminderBackgroundService> log)
        {
            _scopes = scopes;
            _config = config;
            _log = log;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_config.GetValue("Reminders:Enabled", true))
            {
                _log.LogInformation("Reminders are disabled in appsettings.");
                return;
            }

            int minutes = Math.Clamp(_config.GetValue("Reminders:IntervalMinutes", 5), 1, 120);

            // App start hone ke baad thoda ruko, taaki database ready ho jaye
            try { await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken); } catch (OperationCanceledException) { return; }

            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(minutes));
            do
            {
                try
                {
                    using var scope = _scopes.CreateScope();
                    var runner = scope.ServiceProvider.GetRequiredService<ReminderRunner>();
                    var r = await runner.RunAsync();
                    if (r.Total > 0)
                        _log.LogInformation("Reminders sent: {Events} event, {Start} match start, {Due} result due",
                            r.EventReminders, r.MatchStartReminders, r.ResultDueReminders);
                }
                catch (Exception ex)
                {
                    _log.LogError(ex, "Reminder run failed");   // service band nahi hoti, agli baar phir chalegi
                }
            }
            while (await WaitAsync(timer, stoppingToken));
        }

        private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken ct)
        {
            try { return await timer.WaitForNextTickAsync(ct); }
            catch (OperationCanceledException) { return false; }
        }
    }
}
