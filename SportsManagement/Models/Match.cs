using System.ComponentModel.DataAnnotations;

namespace SportsManagement.Models
{
    public class Match
    {
        [Key]
        public int Id { get; set; }

        // Link to Event & Venue (Phase B add-on without removing existing fields)
        public int? EventId { get; set; }
        public int? VenueId { get; set; }

        // Sabme '?' add kar diya hai taaki warning na aaye
        public string? TournamentName { get; set; }
        public string? Sport { get; set; }
        public DateTime? MatchDate { get; set; }
        public string? Venue { get; set; }

        public string? TeamA { get; set; }
        public string? TeamB { get; set; }

        public string? TeamAScore { get; set; }
        public string? TeamBScore { get; set; }
        public string? Winner { get; set; }
        public string? ResultDescription { get; set; }
        public string? Status { get; set; } = "Scheduled";

        // Phase E: auto fixtures (hand se banaye matches me ye khali rehte hain)
        public string? Stage { get; set; }     // "Round 1", "Quarter Final", "Semi Final", "Final"
        public int? RoundNo { get; set; }      // 1, 2, 3 ...
    }
}
