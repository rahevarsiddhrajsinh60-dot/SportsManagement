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
    }
}