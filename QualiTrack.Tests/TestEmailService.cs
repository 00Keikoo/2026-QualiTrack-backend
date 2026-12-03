using QualiTrack.Services;

namespace QualiTrack.Tests;

public class TestEmailService : IEmailService
{
    private readonly List<EmailRecord> _sentEmails = new();

    public Task SendOtpAsync(string toEmail, string otp)
    {
        _sentEmails.Add(new EmailRecord(toEmail, "OTP", otp));
        return Task.CompletedTask;
    }

    public Task SendRegistrationOtpAsync(string toEmail, string otp)
    {
        _sentEmails.Add(new EmailRecord(toEmail, "RegistrationOTP", otp));
        return Task.CompletedTask;
    }

    public IReadOnlyList<EmailRecord> SentEmails => _sentEmails.AsReadOnly();

    public void Clear() => _sentEmails.Clear();

    public record EmailRecord(string ToEmail, string Type, string Otp);
}
