using System.Globalization;
using SportsManagement.Models;

namespace SportsManagement.Services
{
    // ---------- Dashboard / Reports ke liye chhote data classes ----------
    public class AdminRecentRow
    {
        public string EventTitle { get; set; } = "";
        public string Who { get; set; } = "";
        public string Kind { get; set; } = "";
        public string Status { get; set; } = "";
        public decimal Amount { get; set; }
        public DateTime Date { get; set; }
    }

    public class AdminTopEvent
    {
        public int Id { get; set; }
        public string Title { get; set; } = "";
        public string Sport { get; set; } = "";
        public int Registered { get; set; }
        public int Max { get; set; }
        public decimal Collected { get; set; }
        public decimal Commission { get; set; }
    }

    public class AdminSportRow
    {
        public string Sport { get; set; } = "";
        public int Events { get; set; }
        public int Registrations { get; set; }
        public decimal Collected { get; set; }
        public decimal Commission { get; set; }
    }

    public class AdminStats
    {
        public int TotalPlayers { get; set; }
        public int TotalTeams { get; set; }

        public int TotalEvents { get; set; }
        public int Pending { get; set; }
        public int Approved { get; set; }
        public int Rejected { get; set; }
        public int Completed { get; set; }
        public int Cancelled { get; set; }

        public int TotalRegistrations { get; set; }
        public int PaidRegistrations { get; set; }
        public int UnpaidRegistrations { get; set; }

        public decimal Collected { get; set; }
        public decimal PendingAmount { get; set; }
        public decimal CommissionPercent { get; set; } = 10m;
        public decimal PlatformEarnings { get; set; }
        public decimal OrganizerShare { get; set; }

        public List<Event> PendingList { get; set; } = new List<Event>();
        public List<AdminRecentRow> Recent { get; set; } = new List<AdminRecentRow>();
        public List<AdminTopEvent> TopEvents { get; set; } = new List<AdminTopEvent>();
        public List<AdminSportRow> SportRows { get; set; } = new List<AdminSportRow>();
    }

    // ---------- Commission + stats (ek hi jagah) ----------
    public static class PlatformService
    {
        public const string CommissionKey = "CommissionPercent";
        public const decimal DefaultCommission = 10m;

        // Admin ne jo % set kiya wo, warna 10
        public static decimal GetCommission(ApplicationDbContext db)
        {
            try
            {
                var s = db.PlatformSettings.FirstOrDefault(x => x.SettingKey == CommissionKey);
                if (s != null
                    && decimal.TryParse(s.SettingValue, NumberStyles.Any, CultureInfo.InvariantCulture, out var v)
                    && v >= 0 && v <= 100)
                    return v;
            }
            catch { /* table abhi bani nahi to default chalega */ }
            return DefaultCommission;
        }

        public static void SetCommission(ApplicationDbContext db, decimal percent)
        {
            var value = percent.ToString("0.##", CultureInfo.InvariantCulture);
            var s = db.PlatformSettings.FirstOrDefault(x => x.SettingKey == CommissionKey);
            if (s == null)
                db.PlatformSettings.Add(new PlatformSetting { SettingKey = CommissionKey, SettingValue = value });
            else
                s.SettingValue = value;
            db.SaveChanges();
        }

        // Amount ka platform hissa (2 decimal tak)
        public static decimal Share(decimal amount, decimal percent)
        {
            return Math.Round(amount * percent / 100m, 2, MidpointRounding.AwayFromZero);
        }

        public static AdminStats Build(ApplicationDbContext db)
        {
            var st = new AdminStats { CommissionPercent = GetCommission(db) };
            var pct = st.CommissionPercent;

            st.TotalPlayers = db.Players.Count();
            st.TotalTeams = db.Teams.Count();

            var events = db.Events.ToList();
            var regs = db.EventRegistrations.ToList();
            var evById = events.ToDictionary(e => e.Id);

            st.TotalEvents = events.Count;
            st.Pending = events.Count(e => e.Status == "Pending");
            st.Approved = events.Count(e => e.Status == "Approved");
            st.Rejected = events.Count(e => e.Status == "Rejected");
            st.Completed = events.Count(e => e.Status == "Completed");
            st.Cancelled = events.Count(e => e.Status == "Cancelled");

            var paid = regs.Where(r => r.PaymentStatus == "Paid").ToList();
            var unpaid = regs.Where(r => r.PaymentStatus == "Pending").ToList();

            st.TotalRegistrations = regs.Count;
            st.PaidRegistrations = paid.Count;
            st.UnpaidRegistrations = unpaid.Count;
            st.Collected = paid.Sum(r => r.AmountPaid);
            st.PendingAmount = unpaid.Sum(r => evById.ContainsKey(r.EventId) ? evById[r.EventId].EntryFee : 0m);
            st.PlatformEarnings = Share(st.Collected, pct);
            st.OrganizerShare = st.Collected - st.PlatformEarnings;

            st.PendingList = events.Where(e => e.Status == "Pending")
                                   .OrderBy(e => e.CreatedAt).Take(5).ToList();

            // Recent registrations (naam ke saath)
            var recent = regs.OrderByDescending(r => r.RegisteredAt).Take(6).ToList();
            var pids = recent.Where(r => r.PlayerId != null).Select(r => r.PlayerId!.Value).ToList();
            var tids = recent.Where(r => r.TeamId != null).Select(r => r.TeamId!.Value).ToList();
            var players = db.Players.Where(p => pids.Contains(p.PlayerId)).ToList().ToDictionary(p => p.PlayerId);
            var teams = db.Teams.Where(t => tids.Contains(t.TeamId)).ToList().ToDictionary(t => t.TeamId);

            foreach (var r in recent)
            {
                string who;
                string kind;
                if (r.TeamId != null)
                {
                    who = teams.ContainsKey(r.TeamId.Value) ? teams[r.TeamId.Value].TeamName : "Team";
                    kind = "Team";
                }
                else
                {
                    who = (r.PlayerId != null && players.ContainsKey(r.PlayerId.Value))
                        ? (players[r.PlayerId.Value].FullName ?? "Player") : "Player";
                    kind = "Player";
                }

                st.Recent.Add(new AdminRecentRow
                {
                    EventTitle = evById.ContainsKey(r.EventId) ? evById[r.EventId].Title : "Event",
                    Who = who,
                    Kind = kind,
                    Status = r.PaymentStatus,
                    Amount = r.PaymentStatus == "Paid"
                        ? r.AmountPaid
                        : (evById.ContainsKey(r.EventId) ? evById[r.EventId].EntryFee : 0m),
                    Date = r.RegisteredAt
                });
            }

            // Top events (collection ke hisaab se)
            var byEvent = regs.GroupBy(r => r.EventId).ToDictionary(g => g.Key, g => g.ToList());
            foreach (var e in events)
            {
                var list = byEvent.ContainsKey(e.Id) ? byEvent[e.Id] : new List<EventRegistration>();
                if (list.Count == 0) continue;
                var col = list.Where(r => r.PaymentStatus == "Paid").Sum(r => r.AmountPaid);
                st.TopEvents.Add(new AdminTopEvent
                {
                    Id = e.Id,
                    Title = e.Title,
                    Sport = e.Sport,
                    Registered = list.Count,
                    Max = e.MaxParticipants,
                    Collected = col,
                    Commission = Share(col, pct)
                });
            }
            st.TopEvents = st.TopEvents.OrderByDescending(x => x.Collected)
                                       .ThenByDescending(x => x.Registered).Take(5).ToList();

            // Sport wise summary
            foreach (var g in events.GroupBy(e => e.Sport))
            {
                var ids = g.Select(e => e.Id).ToList();
                var rs = regs.Where(r => ids.Contains(r.EventId)).ToList();
                var col = rs.Where(r => r.PaymentStatus == "Paid").Sum(r => r.AmountPaid);
                st.SportRows.Add(new AdminSportRow
                {
                    Sport = string.IsNullOrWhiteSpace(g.Key) ? "Other" : g.Key,
                    Events = g.Count(),
                    Registrations = rs.Count,
                    Collected = col,
                    Commission = Share(col, pct)
                });
            }
            st.SportRows = st.SportRows.OrderByDescending(x => x.Collected)
                                       .ThenByDescending(x => x.Registrations).ToList();

            return st;
        }
    }
}
