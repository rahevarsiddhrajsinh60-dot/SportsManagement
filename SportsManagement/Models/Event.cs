using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace SportsManagement.Models
{
    public class Event
    {
        public int Id { get; set; }

        [Required(ErrorMessage = "Title is required")]
        [StringLength(120)]
        public string Title { get; set; } = "";

        [Required(ErrorMessage = "Sport is required")]
        public string Sport { get; set; } = "";

        [Required(ErrorMessage = "Venue is required")]
        public string Venue { get; set; } = "";

        [DataType(DataType.DateTime)]
        public DateTime EventDate { get; set; }

        [DataType(DataType.DateTime)]
        public DateTime RegistrationDeadline { get; set; }

        // Individual event = max players, Team event = max teams
        [Range(1, 1000, ErrorMessage = "Enter between 1 and 1000")]
        public int MaxParticipants { get; set; }

        // 0 = FREE. Individual = per player, Team = per team
        [Range(0, 100000, ErrorMessage = "Fee cannot be negative")]
        [Column(TypeName = "decimal(10,2)")]
        public decimal EntryFee { get; set; }

        // "Individual" or "Team"
        public string ParticipationType { get; set; } = "Individual";
        public int MinTeamSize { get; set; }
        public int MaxTeamSize { get; set; }

        public string OrganizerEmail { get; set; } = "";

        // Pending / Approved / Rejected / Completed
        public string Status { get; set; } = "Pending";

        public string? Description { get; set; }

        // ---------- Phase A ----------
        // Venue master se select kiya ho to id, warna null (Venue text hi use hota hai)
        public int? VenueId { get; set; }

        // Khali ho to EventDate + 2 ghante maana jata hai
        [DataType(DataType.DateTime)]
        public DateTime? EndDate { get; set; }

        // Private event Browse me nahi dikhta, sirf invite code se milta hai
        public bool IsPrivate { get; set; }
        [StringLength(12)]
        public string? InviteCode { get; set; }

        // "Single" / "Knockout" / "League"
        public string Format { get; set; } = "Single";

        [StringLength(20)]
        public string? ContactPhone { get; set; }
        [StringLength(200)]
        public string? Prize { get; set; }
        public string? Rules { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }
}