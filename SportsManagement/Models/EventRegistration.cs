using System.ComponentModel.DataAnnotations.Schema;

namespace SportsManagement.Models
{
    public class EventRegistration
    {
        public int Id { get; set; }
        public int EventId { get; set; }

        // Individual event: PlayerId filled. Team event: TeamId filled.
        public int? PlayerId { get; set; }
        public int? TeamId { get; set; }

        [Column(TypeName = "decimal(10,2)")]
        public decimal AmountPaid { get; set; }

        // Free / Pending / Paid
        public string PaymentStatus { get; set; } = "Free";
        public string? PaymentId { get; set; }

        public DateTime RegisteredAt { get; set; } = DateTime.Now;
    }
}