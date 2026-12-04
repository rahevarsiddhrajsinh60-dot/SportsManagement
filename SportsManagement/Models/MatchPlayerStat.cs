using System.ComponentModel.DataAnnotations;

namespace SportsManagement.Models
{
    public class MatchPlayerStat
    {
        [Key]
        public int Id { get; set; }

        public int MatchId { get; set; }
        public int PlayerId { get; set; }

        [StringLength(40)]
        public string? TeamName { get; set; }

        [Required]
        [StringLength(40)]
        public string StatName { get; set; } = ""; // e.g., Runs, Wickets, Goals, Points

        public int StatValue { get; set; }

        [StringLength(200)]
        public string? Notes { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }
}