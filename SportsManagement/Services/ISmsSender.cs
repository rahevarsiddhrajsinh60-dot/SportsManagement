namespace SportsManagement.Services
{
    public interface ISmsSender
    {
        Task<bool> SendOtpAsync(string mobile10Digit, string otp);

        // Reason of the last failure (shown only while developing)
        string? LastError => null;
    }
}