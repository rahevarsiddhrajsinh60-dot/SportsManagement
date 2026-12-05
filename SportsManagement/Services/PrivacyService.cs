namespace SportsManagement.Services
{
    // Contact details sirf Admin ko poore dikhte hain. Baaki sabko masked version.
    public static class Privacy
    {
        // rahul@gmail.com -> r****@gmail.com
        public static string MaskEmail(string? email)
        {
            if (string.IsNullOrWhiteSpace(email)) return "";
            email = email.Trim();
            int at = email.IndexOf('@');
            if (at <= 0) return "****";
            string name = email.Substring(0, at);
            string domain = email.Substring(at);
            return name.Substring(0, 1) + new string('*', Math.Min(Math.Max(name.Length - 1, 3), 6)) + domain;
        }

        // 9876543210 -> 98******10
        public static string MaskMobile(string? mobile)
        {
            if (string.IsNullOrWhiteSpace(mobile)) return "";
            var digits = new string(mobile.Where(char.IsDigit).ToArray());
            if (digits.Length < 6) return "****";
            return digits.Substring(0, 2) + new string('*', digits.Length - 4) + digits.Substring(digits.Length - 2);
        }

        // Role ke hisaab se: Admin ko asli, baaki ko masked
        public static string Email(string? role, string? email) => role == "Admin" ? (email ?? "") : MaskEmail(email);
        public static string Mobile(string? role, string? mobile) => role == "Admin" ? (mobile ?? "") : MaskMobile(mobile);
    }
}
