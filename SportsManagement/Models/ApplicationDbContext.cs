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
        public DbSet<Organizer> Organizer { get; set; }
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

        public DbSet<MatchPlayerStat> MatchPlayerStats { get; set; }
        public DbSet<SportCategory> SportCategories { get; set; }

        // Phase C: notification dedupe (ek hi reminder dobara na bane, DB level par bhi)
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            modelBuilder.Entity<Notification>(e =>
            {
                e.Property(n => n.UserEmail).HasMaxLength(200);
                e.Property(n => n.DedupeKey).HasMaxLength(120);
                e.Property(n => n.Type).HasMaxLength(40);
                e.Property(n => n.LinkUrl).HasMaxLength(300);

                // Same email ko same DedupeKey wali notification sirf ek baar
                e.HasIndex(n => new { n.UserEmail, n.DedupeKey })
                 .IsUnique()
                 .HasFilter("[DedupeKey] IS NOT NULL");

                // Unread count tez ho
                e.HasIndex(n => new { n.UserEmail, n.IsRead });
            });
        }
    }
}
