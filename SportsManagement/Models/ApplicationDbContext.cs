using Microsoft.EntityFrameworkCore;

namespace SportsManagement.Models
{
    public class ApplicationDbContext : DbContext
    {
        public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : base(options)
        {
        }

        public DbSet<Team> Teams { get; set; }
        public DbSet<Player> Players { get; set; }
        public DbSet<Match> Matches { get; set; }

        // Phone OTP login
        public DbSet<Coach> Coaches { get; set; }
        public DbSet<OtpRequest> OtpRequests { get; set; }

        public DbSet<Notification> Notifications { get; set; }
        public DbSet<UserContact> UserContacts { get; set; }
        public DbSet<Event> Events { get; set; }
        public DbSet<EventRegistration> EventRegistrations { get; set; }
        public DbSet<TeamMember> TeamMembers { get; set; }

        // Platform settings (PlatformService.cs isse use karta hai)
        public DbSet<PlatformSetting> PlatformSettings { get; set; }

        // Phase A
        public DbSet<Venue> Venues { get; set; }
        public DbSet<VenueBooking> VenueBookings { get; set; }
    }
}