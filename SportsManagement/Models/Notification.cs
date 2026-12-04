namespace SportsManagement.Models
{
    public class Notification
    {
        public int Id { get; set; }
        public string UserEmail { get; set; } = "";
        public string Title { get; set; } = "";
        public string Message { get; set; } = "";
        public bool IsRead { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;

        public string? LinkUrl { get; set; }
        public string? Type { get; set; }
        public string? DedupeKey { get; set; }
    }
}