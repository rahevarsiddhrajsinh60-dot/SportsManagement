namespace SportsManagement.Models
{
    public class UserContact
    {
        public int Id { get; set; }
        public string Email { get; set; } = "";
        public string? PhoneNumber { get; set; }
        public bool PhoneVerified { get; set; }
        public bool SmsConsent { get; set; }
        public DateTime? ConsentDate { get; set; }
    }
}