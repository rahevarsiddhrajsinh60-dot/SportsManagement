using System.ComponentModel.DataAnnotations;

namespace SportsManagement.Models
{
    // Venue master: ek baar add karo, har event me select karo
    public class Venue
    {
        public int Id { get; set; }

        [Required(ErrorMessage = "Venue name is required")]
        [StringLength(120)]
        public string Name { get; set; } = "";

        [Required(ErrorMessage = "Address is required")]
        [StringLength(250)]
        public string Address { get; set; } = "";

        [StringLength(80)]
        public string? City { get; set; }

        // Google Maps share link (optional). Khali ho to address se map khud ban jata hai
        [StringLength(500)]
        public string? MapLink { get; set; }

        public int? Capacity { get; set; }

        public string? AddedByEmail { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }
}
