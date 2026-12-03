using SportsManagement.Models;

namespace SportsManagement.Services
{
    public interface INotificationService
    {
        Task NotifyAsync(string email, string title, string message);
    }

    public class NotificationService : INotificationService
    {
        private readonly ApplicationDbContext _db;
        public NotificationService(ApplicationDbContext db) { _db = db; }

        public async Task NotifyAsync(string email, string title, string message)
        {
            _db.Notifications.Add(new Notification
            {
                UserEmail = email,
                Title = title,
                Message = message
            });
            await _db.SaveChangesAsync();

            // SMS ka part baad mein: tumhari OTP service dekh ke yahin jodenge
            // sirf jab PhoneVerified && SmsConsent true ho
        }
    }
}