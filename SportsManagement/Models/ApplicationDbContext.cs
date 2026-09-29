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
        // Nayi line add ki hai Match ke liye
        public DbSet<Match> Matches { get; set; }
    }
}