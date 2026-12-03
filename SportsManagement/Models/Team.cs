using System.ComponentModel.DataAnnotations;

namespace SportsManagement.Models
{
    public class Team
    {
        [Key]
        public int TeamId { get; set; }
        public string TeamName { get; set; }

        // Added '?' to allow empty/null database values
        public string? CoachName { get; set; }
        public int? EventId { get; set; }          // kis event ki team hai (null = normal team)
        public int? CaptainPlayerId { get; set; }  // team banane wala player
    }
}