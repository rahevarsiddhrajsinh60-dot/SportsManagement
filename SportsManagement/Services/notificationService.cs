using Microsoft.EntityFrameworkCore;
using SportsManagement.Models;

namespace SportsManagement.Services
{
    public interface INotificationService
    {
        // Purana method: sab jagah jaisa chal raha tha waisa hi chalega
        Task NotifyAsync(string email, string title, string message);

        // Naya: link, type aur dedupe key ke saath.
        // Return true  = notification ban gayi
        // Return false = pehle se thi (same email + dedupeKey) ya email khali tha, kuch nahi banaya
        Task<bool> NotifyAsync(string email, string title, string message,
                               string? linkUrl, string? type = null, string? dedupeKey = null);
    }

    public class NotificationService : INotificationService
    {
        private readonly ApplicationDbContext _db;
        public NotificationService(ApplicationDbContext db) { _db = db; }

        public async Task NotifyAsync(string email, string title, string message)
        {
            await NotifyAsync(email, title, message, null, null, null);
        }

        public async Task<bool> NotifyAsync(string email, string title, string message,
                                            string? linkUrl, string? type = null, string? dedupeKey = null)
        {
            if (string.IsNullOrWhiteSpace(email)) return false;
            email = email.Trim();

            if (!string.IsNullOrWhiteSpace(dedupeKey))
            {
                bool exists = await _db.Notifications
                    .AnyAsync(n => n.UserEmail == email && n.DedupeKey == dedupeKey);
                if (exists) return false;
            }

            var item = new Notification
            {
                UserEmail = email,
                Title = title,
                Message = message,
                LinkUrl = string.IsNullOrWhiteSpace(linkUrl) ? null : linkUrl,
                Type = type,
                DedupeKey = string.IsNullOrWhiteSpace(dedupeKey) ? null : dedupeKey,
                CreatedAt = DateTime.Now
            };
            _db.Notifications.Add(item);

            try
            {
                await _db.SaveChangesAsync();
                return true;
            }
            catch (DbUpdateException) when (item.DedupeKey != null)
            {
                // Do requests ek saath aayi aur unique index ne dusri rok di: ye duplicate hai
                _db.Entry(item).State = EntityState.Detached;
                return false;
            }
        }
    }
}
