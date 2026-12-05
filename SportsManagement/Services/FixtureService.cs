using Regex = System.Text.RegularExpressions.Regex;   // poora namespace import nahi karte: usme "Match" naam ka class hai jo hamare Match model se takrata hai
using SportsManagement.Models;

namespace SportsManagement.Services
{
    public class StandingRow
    {
        public string Team { get; set; } = "";
        public int Played { get; set; }
        public int Won { get; set; }
        public int Drawn { get; set; }
        public int Lost { get; set; }
        public int For { get; set; }
        public int Against { get; set; }
        public int Diff => For - Against;
        public int Points { get; set; }
    }

    // Fixtures aur points table ka saara hisaab (database ke bina, isliye test karna aasaan)
    public static class FixtureService
    {
        public const string ByeName = "BYE";

        // "145/6" -> 145, "2" -> 2, "" -> null
        public static int? ParseScore(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            var m = Regex.Match(s, @"^\s*(\d+)");
            return m.Success && int.TryParse(m.Groups[1].Value, out var v) ? v : (int?)null;
        }

        // "A" = TeamA jeeta, "B" = TeamB jeeta, "D" = draw, null = pata nahi chal raha
        public static string? Outcome(Match m)
        {
            var w = (m.Winner ?? "").Trim();
            if (w.Length > 0)
            {
                if (string.Equals(w, (m.TeamA ?? "").Trim(), StringComparison.OrdinalIgnoreCase)) return "A";
                if (string.Equals(w, (m.TeamB ?? "").Trim(), StringComparison.OrdinalIgnoreCase)) return "B";
                if (new[] { "draw", "tie", "tied", "no result", "abandoned" }.Contains(w.ToLower())) return "D";
            }
            // Winner nahi likha: scores se nikaalo
            var a = ParseScore(m.TeamAScore);
            var b = ParseScore(m.TeamBScore);
            if (a != null && b != null)
                return a > b ? "A" : a < b ? "B" : "D";
            return null;
        }

        // Winner ka naam (match Completed karte waqt khali Winner bharne ke liye). null = nahi nikal sakta.
        public static string? DeriveWinner(Match m)
        {
            var o = Outcome(m);
            return o == "A" ? m.TeamA : o == "B" ? m.TeamB : o == "D" ? "Draw" : null;
        }

        // Football/hockey me jeet = 3 point, baaki khelon me 2
        public static int DefaultWinPoints(string? sport)
        {
            var s = (sport ?? "").ToLower();
            return new[] { "football", "soccer", "futsal", "hockey" }.Any(k => s.Contains(k)) ? 3 : 2;
        }

        public static List<StandingRow> BuildStandings(IEnumerable<Match> matches, IEnumerable<string> allTeams,
                                                       int winPts, int drawPts, out int unrecorded)
        {
            unrecorded = 0;
            var rows = new Dictionary<string, StandingRow>(StringComparer.OrdinalIgnoreCase);
            StandingRow Row(string name)
            {
                name = name.Trim();
                if (!rows.TryGetValue(name, out var r)) rows[name] = r = new StandingRow { Team = name };
                return r;
            }

            foreach (var t in allTeams.Where(t => !string.IsNullOrWhiteSpace(t))) Row(t);

            foreach (var m in matches.Where(x => x.Status == "Completed"
                                                 && !string.IsNullOrWhiteSpace(x.TeamA) && !string.IsNullOrWhiteSpace(x.TeamB)
                                                 && !string.Equals(x.TeamB, ByeName, StringComparison.OrdinalIgnoreCase)))
            {
                var o = Outcome(m);
                if (o == null) { unrecorded++; continue; }

                var a = Row(m.TeamA!);
                var b = Row(m.TeamB!);
                int sa = ParseScore(m.TeamAScore) ?? 0;
                int sb = ParseScore(m.TeamBScore) ?? 0;

                a.Played++; b.Played++;
                a.For += sa; a.Against += sb;
                b.For += sb; b.Against += sa;

                if (o == "A") { a.Won++; b.Lost++; a.Points += winPts; }
                else if (o == "B") { b.Won++; a.Lost++; b.Points += winPts; }
                else { a.Drawn++; b.Drawn++; a.Points += drawPts; b.Points += drawPts; }
            }

            return rows.Values
                .OrderByDescending(r => r.Points)
                .ThenByDescending(r => r.Diff)
                .ThenByDescending(r => r.For)
                .ThenBy(r => r.Team)
                .ToList();
        }

        // Round robin (circle method): har team har team se ek baar, har round me har team ek match
        public static List<(int Round, string A, string B)> RoundRobin(List<string> teams)
        {
            var list = new List<string?>(teams);
            if (list.Count % 2 == 1) list.Add(null);          // odd: ek team har round me aaram karegi
            int n = list.Count;
            var result = new List<(int, string, string)>();

            for (int round = 1; round < n; round++)
            {
                for (int i = 0; i < n / 2; i++)
                {
                    var a = list[i];
                    var b = list[n - 1 - i];
                    if (a == null || b == null) continue;
                    result.Add((round, a, b));
                }
                // pehli team jagah par, baaki ghoomti hain
                var last = list[n - 1];
                list.RemoveAt(n - 1);
                list.Insert(1, last);
            }
            return result;
        }

        public static int NextPowerOfTwo(int n)
        {
            int p = 1;
            while (p < n) p *= 2;
            return p;
        }

        // size = us round ki shuruaat me bachi teams (power of 2)
        public static string KnockoutStage(int size)
        {
            return size <= 2 ? "Final" : size == 4 ? "Semi Final" : size == 8 ? "Quarter Final" : $"Round of {size}";
        }

        // "Round 1", "Round 2" = round robin. Baaki (Final, Semi Final, Round of 16) = knockout.
        public static bool IsRoundRobinStage(string? stage)
        {
            return !string.IsNullOrEmpty(stage) && Regex.IsMatch(stage, @"^Round \d+$");
        }

        // Matches ko din-ba-din slots me baantna
        public static DateTime Slot(DateTime start, int index, int gapMinutes, int perDay)
        {
            int day = index / perDay;
            int inDay = index % perDay;
            return start.Date.AddDays(day).Add(start.TimeOfDay).AddMinutes(inDay * gapMinutes);
        }
    }
}
