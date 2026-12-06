using System.ComponentModel.DataAnnotations;

namespace SportsManagement.Models
{
    public class SportCategory
    {
        [Key]
        public int Id { get; set; }

        [Required(ErrorMessage = "Sport name is required")]
        [StringLength(60)]
        public string Name { get; set; } = "";

        [StringLength(50)]
        public string IconClass { get; set; } = "bi-trophy-fill";

        [StringLength(20)]
        public string AccentColor { get; set; } = "#ff2f7d";

        // Both | Team | Individual
        [StringLength(30)]
        public string ParticipationMode { get; set; } = "Both";

        [Range(1, 10)]
        public int DefaultWinPoints { get; set; } = 2;

        // Comma-separated stat metrics shown on MatchDetails (e.g. "Runs,Wickets,Fours,Sixes,Catches")
        [StringLength(250)]
        public string StatMetrics { get; set; } = "Points,Goals,Runs,Wickets";

        [StringLength(300)]
        public string? Description { get; set; }

        public bool IsActive { get; set; } = true;

        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }
}
