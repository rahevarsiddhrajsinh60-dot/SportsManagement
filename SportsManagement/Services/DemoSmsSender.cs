namespace SportsManagement.Services
{
    // FREE: does not send any SMS. It only prints the OTP in the console.
    // Swap this for a real SMS sender (MSG91, Twilio...) when you go live.
    public class DemoSmsSender : ISmsSender
    {
        private readonly ILogger<DemoSmsSender> _log;

        public DemoSmsSender(ILogger<DemoSmsSender> log) => _log = log;

        public Task<bool> SendOtpAsync(string mobile, string otp)
        {
            _log.LogWarning("DEMO OTP for {Mobile} is {Otp}", mobile, otp);
            return Task.FromResult(true);
        }
    }
}