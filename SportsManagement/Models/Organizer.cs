using System.ComponentModel.DataAnnotations;

namespace SportsManagement.Models
{
    public class Coach
    {
        [Key]
        public int CoachId { get; set; }

        public string FullName { get; set; } = "";

        // 10 digits only, e.g. 9876543210
        public string Mobile { get; set; } = "";

        public int? TeamId { get; set; }
        public Team? Team { get; set; }

        public bool IsActive { get; set; } = true;
    }
}