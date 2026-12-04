using System.ComponentModel.DataAnnotations.Schema;

namespace SportsManagement.Models
{
    // Event ke liye venue ka time slot. Isse same venue par same time do event nahi ban sakte.
    public class VenueBooking
    {
        public int Id { get; set; }
        public int VenueId { get; set; }
        public int EventId { get; set; }
        public DateTime StartTime { get; set; }
        public DateTime EndTime { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;

        [NotMapped]
        public string BookingNo => "BK-" + Id.ToString("0000");
    }
}
