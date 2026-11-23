namespace SportsManagement.Models
{
    public class OtpRequest
    {
        public int Id { get; set; }
        public string Mobile { get; set; } = "";

        // Only a hash of the OTP is stored, never the OTP itself
        public string CodeHash { get; set; } = "";

        public DateTime ExpiresAt { get; set; }
        public DateTime CreatedAt { get; set; }
        public int Attempts { get; set; }
        public bool IsUsed { get; set; }
    }
}