using System.ComponentModel.DataAnnotations;

namespace SportsManagement.Models
{
    // Admin ki settings (abhi sirf commission %) database mein save hoti hain
    public class PlatformSetting
    {
        [Key]
        public int Id { get; set; }

        [Required, StringLength(60)]
        public string SettingKey { get; set; } = "";

        public string SettingValue { get; set; } = "";
    }
}
