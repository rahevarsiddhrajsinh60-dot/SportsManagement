using System.ComponentModel.DataAnnotations;

namespace SportsManagement.Models
{
    public class Player
    {
        [Key]
        public int PlayerId { get; set; }

        // Yahan FullName me '?' add kar diya hai
        public string? FullName { get; set; }

        public string? Email { get; set; }
        public int? TeamId { get; set; }
        public int? MatchesPlayed { get; set; }

        public int TotalRuns { get; set; }
        public int TotalWickets { get; set; }

        public Team? Team { get; set; }

        public string? Mobile { get; set; }
        public DateTime? DateOfBirth { get; set; }
        public string? Gender { get; set; }
        public string? Sport { get; set; }
        public string? Password { get; set; }
        public string? Role { get; set; } = "Player";
    }
}