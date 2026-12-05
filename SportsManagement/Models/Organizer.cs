using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace SportsManagement.Models
{
    // Table ka naam "Coaches" hi rahega (purana data aur migrations safe rakhne ke liye)
    [Table("Coaches")]
    public class Organizer
    {
        [Key]
        public int CoachId { get; set; }

        public string FullName { get; set; } = "";

        // 10 digits only, e.g. 9876543210
        public string Mobile { get; set; } = "";

        // Har organizer ka apna email (events isi se alag hote hain)
        public string? Email { get; set; }

        // PBKDF2 hash (plain password kabhi save nahi hota). Purane organizers ke liye null.
        public string? Password { get; set; }

        public int? TeamId { get; set; }
        public Team? Team { get; set; }

        public bool IsActive { get; set; } = true;
    }
}