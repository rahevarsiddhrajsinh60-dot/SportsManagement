using Microsoft.EntityFrameworkCore;
using SportsManagement.Models;

namespace SportsManagement.Services
{
    public static class SportHelper
    {
        private static bool _ensured;
        private static readonly object _lock = new();

        public static readonly string[] FallbackSports =
        {
            "Cricket", "Football", "Basketball", "Tennis", "Badminton",
            "Kabaddi", "Volleyball", "Table Tennis", "Hockey", "Chess", "Athletics"
        };

        public static void EnsureSeeded(ApplicationDbContext db)
        {
            if (_ensured) return;
            lock (_lock)
            {
                if (_ensured) return;
                try
                {
                    db.Database.ExecuteSqlRaw(@"
IF OBJECT_ID(N'[dbo].[SportCategories]', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[SportCategories] (
        [Id] INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
        [Name] NVARCHAR(60) NOT NULL,
        [IconClass] NVARCHAR(50) NOT NULL DEFAULT 'bi-trophy-fill',
        [AccentColor] NVARCHAR(20) NOT NULL DEFAULT '#ff2f7d',
        [ParticipationMode] NVARCHAR(30) NOT NULL DEFAULT 'Both',
        [DefaultWinPoints] INT NOT NULL DEFAULT 2,
        [StatMetrics] NVARCHAR(250) NOT NULL DEFAULT 'Points',
        [Description] NVARCHAR(300) NULL,
        [IsActive] BIT NOT NULL DEFAULT 1,
        [CreatedAt] DATETIME2 NOT NULL DEFAULT GETDATE()
    );
END");

                    if (!db.SportCategories.Any())
                    {
                        db.SportCategories.AddRange(
                            new SportCategory { Name = "Cricket", IconClass = "bi-circle-fill", AccentColor = "#ff2f7d", ParticipationMode = "Team", DefaultWinPoints = 2, StatMetrics = "Runs,Wickets,Balls Faced,Fours,Sixes,Overs,Catches", Description = "Inter-college T20, ODI & box cricket tournaments." },
                            new SportCategory { Name = "Football", IconClass = "bi-record-circle-fill", AccentColor = "#f59e0b", ParticipationMode = "Team", DefaultWinPoints = 3, StatMetrics = "Goals,Assists,Saves,Shots on Target,Tackles,Yellow Cards", Description = "11-a-side and 7-a-side turf & ground football leagues." },
                            new SportCategory { Name = "Basketball", IconClass = "bi-dribbble", AccentColor = "#0b8f62", ParticipationMode = "Team", DefaultWinPoints = 2, StatMetrics = "Points,Rebounds,Assists,Steals,Blocks,Three-Pointers", Description = "Full-court and 3x3 basketball championships." },
                            new SportCategory { Name = "Tennis", IconClass = "bi-vinyl-fill", AccentColor = "#0284c7", ParticipationMode = "Both", DefaultWinPoints = 2, StatMetrics = "Points,Aces,Winners,Sets Won,Double Faults", Description = "Singles and doubles court tennis matches." },
                            new SportCategory { Name = "Badminton", IconClass = "bi-lightning-charge-fill", AccentColor = "#8b5cf6", ParticipationMode = "Both", DefaultWinPoints = 2, StatMetrics = "Points,Sets Won,Smashes,Aces,Drops", Description = "Indoor singles, doubles, and mixed badminton." },
                            new SportCategory { Name = "Kabaddi", IconClass = "bi-shield-shaded", AccentColor = "#ea580c", ParticipationMode = "Team", DefaultWinPoints = 2, StatMetrics = "Raid Points,Tackle Points,Super Raids,All Outs,Bonus Points", Description = "Pro-style mat & ground kabaddi tournaments." },
                            new SportCategory { Name = "Volleyball", IconClass = "bi-globe2", AccentColor = "#0ea5e9", ParticipationMode = "Team", DefaultWinPoints = 2, StatMetrics = "Points,Spikes,Blocks,Aces,Digs,Sets Won", Description = "6-a-side indoor and outdoor volleyball cups." },
                            new SportCategory { Name = "Table Tennis", IconClass = "bi-record2-fill", AccentColor = "#ec4899", ParticipationMode = "Both", DefaultWinPoints = 2, StatMetrics = "Points,Sets Won,Aces,Winners", Description = "Fast-paced singles and doubles table tennis." },
                            new SportCategory { Name = "Hockey", IconClass = "bi-trophy-fill", AccentColor = "#14b8a6", ParticipationMode = "Team", DefaultWinPoints = 3, StatMetrics = "Goals,Assists,Saves,Penalty Corners,Tackles", Description = "Field hockey tournaments and knockout cups." },
                            new SportCategory { Name = "Athletics", IconClass = "bi-stopwatch-fill", AccentColor = "#eab308", ParticipationMode = "Individual", DefaultWinPoints = 3, StatMetrics = "Points,Medals,Score,Rank", Description = "Track & field sprints, relays, and jumps." }
                        );
                        db.SaveChanges();
                    }
                    _ensured = true;
                }
                catch
                {
                    // Fallback gracefully if DB isn't ready yet
                }
            }
        }

        public static List<string> GetActiveSportNames(ApplicationDbContext db)
        {
            EnsureSeeded(db);
            try
            {
                var list = db.SportCategories.AsNoTracking()
                    .Where(s => s.IsActive)
                    .OrderBy(s => s.Name)
                    .Select(s => s.Name)
                    .ToList();
                if (list.Any()) return list;
            }
            catch { }
            return FallbackSports.ToList();
        }

        public static List<string> GetMetricsForSport(ApplicationDbContext db, string? sport)
        {
            EnsureSeeded(db);
            var clean = (sport ?? "").Trim();
            try
            {
                if (!string.IsNullOrEmpty(clean))
                {
                    var cat = db.SportCategories.AsNoTracking()
                        .FirstOrDefault(s => s.Name.ToLower() == clean.ToLower());
                    if (cat != null && !string.IsNullOrWhiteSpace(cat.StatMetrics))
                    {
                        var parsed = cat.StatMetrics
                            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .ToList();
                        if (parsed.Any()) return parsed;
                    }
                }
            }
            catch { }

            return clean.ToLowerInvariant() switch
            {
                "cricket" => new() { "Runs", "Wickets", "Balls Faced", "Fours", "Sixes", "Overs", "Catches" },
                "football" => new() { "Goals", "Assists", "Saves", "Shots on Target", "Tackles", "Yellow Cards" },
                "basketball" => new() { "Points", "Rebounds", "Assists", "Steals", "Blocks" },
                "kabaddi" => new() { "Raid Points", "Tackle Points", "Super Raids", "All Outs" },
                "badminton" or "tennis" or "table tennis" => new() { "Points", "Sets Won", "Aces", "Winners" },
                "volleyball" => new() { "Points", "Spikes", "Blocks", "Aces", "Sets Won" },
                "hockey" => new() { "Goals", "Assists", "Saves", "Penalty Corners" },
                _ => new() { "Points", "Goals", "Runs", "Wickets", "Assists", "Saves" }
            };
        }

        public static string ScorePlaceholder(string? sport)
        {
            var s = (sport ?? "").Trim().ToLowerInvariant();
            return s switch
            {
                "cricket" => "e.g. 164/6 (20 ov)",
                "football" or "hockey" => "e.g. 3",
                "basketball" or "kabaddi" => "e.g. 74",
                "badminton" or "tennis" or "volleyball" or "table tennis" => "e.g. 2 (21-18, 21-15)",
                _ => "e.g. 120 or 3"
            };
        }

        public static string ScoreHint(string? sport)
        {
            var s = (sport ?? "").Trim().ToLowerInvariant();
            return s switch
            {
                "cricket" => "Enter runs/wickets (e.g. 168/4). Leading number is used for standings.",
                "football" or "hockey" => "Enter total goals scored (e.g. 2).",
                "basketball" => "Enter total match points (e.g. 82).",
                "kabaddi" => "Enter total raid + tackle points (e.g. 38).",
                "badminton" or "tennis" or "volleyball" or "table tennis" => "Enter sets won or final game score (e.g. 2 or 21-17).",
                _ => "Enter numeric score first if used for automatic standings."
            };
        }
    }
}
