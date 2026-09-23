using System.ComponentModel.DataAnnotations;

namespace SportsManagement.Models
{
    public class Player
    {
        [Key]
        public int PlayerId { get; set; }
        public string FullName { get; set; }

        // Added '?' to allow empty/null database values without crashing
        public string? Email { get; set; }
        public int? TeamId { get; set; }
        public int? MatchesPlayed { get; set; }

        public int TotalRuns { get; set; }
        public int TotalWickets { get; set; }

        // Added '?' to allow players without a linked team
        public Team? Team { get; set; }
    }
}