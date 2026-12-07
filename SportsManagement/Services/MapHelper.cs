using SportsManagement.Models;

namespace SportsManagement.Services
{
    public static class MapHelper
    {
        public static string NormalizeExternalUrl(string? raw)
        {
            var s = (raw ?? "").Trim();
            if (string.IsNullOrEmpty(s)) return "";
            if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return s;
            }
            if (s.Contains('.') && !s.Contains(' '))
                return "https://" + s.TrimStart('/');
            return "";
        }

        public static string BuildDirectionsLink(Venue? venue, string? fallbackAddress)
        {
            var custom = NormalizeExternalUrl(venue?.MapLink);
            if (!string.IsNullOrEmpty(custom) &&
                Uri.TryCreate(custom, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                return custom;
            }

            var text = venue != null
                ? string.Join(", ", new[] { venue.Name, venue.Address, venue.City }.Where(x => !string.IsNullOrWhiteSpace(x)))
                : (fallbackAddress ?? "");

            if (string.IsNullOrWhiteSpace(text))
                return "https://www.google.com/maps";

            return "https://www.google.com/maps/dir/?api=1&destination=" + Uri.EscapeDataString(text.Trim());
        }

        public static string BuildEmbedUrl(Venue? venue, string? fallbackAddress)
        {
            var text = venue != null
                ? string.Join(", ", new[] { venue.Name, venue.Address, venue.City }.Where(x => !string.IsNullOrWhiteSpace(x)))
                : (fallbackAddress ?? "");

            if (string.IsNullOrWhiteSpace(text)) text = "Ahmedabad Gujarat";
            return "https://maps.google.com/maps?q=" + Uri.EscapeDataString(text.Trim()) + "&output=embed";
        }
    }
}
