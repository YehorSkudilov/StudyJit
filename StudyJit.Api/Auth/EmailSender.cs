using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Caching.Memory;
using MimeKit;

namespace StudyJit.Api.Auth;

public class SmtpOptions
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 587;
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public string FromAddress { get; set; } = "";
    public string FromName { get; set; } = "StudyJit";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(FromAddress);
}

/// <summary>
/// Emails the one-time codes for email verification, password reset and opening a deactivated account again. Without SMTP settings, Development writes the
/// mail to the log instead so the flows can be tried locally; anywhere else email features report unavailable.
/// </summary>
public class EmailSender(SmtpOptions options, IHostEnvironment env, IMemoryCache sent, ILogger<EmailSender> log)
{
    // One code per address and purpose a minute, and a handful an hour, so nobody can flood someone's inbox through us,
    // and an address that doesn't exist (a typo) isn't mailed over and over, each one bouncing. An hour, not a day, so
    // someone whose codes went astray (spam, a bounce) isn't locked out until tomorrow.
    static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(1);
    static readonly TimeSpan Window = TimeSpan.FromHours(1);
    const int WindowLimit = 10;
    // Identity's codes work for up to nine minutes (five at least).
    static readonly TimeSpan CodeLife = TimeSpan.FromMinutes(10);

    public bool IsAvailable => options.IsConfigured || env.IsDevelopment();

    /// <summary>Why a code can't be sent: no SMTP settings on this server (outside Development, which logs the codes).</summary>
    public const string NotSetUp =
        "Email isn't set up on this server, so no code can be sent. Set Smtp__Host and Smtp__FromAddress in the API's .env (SMTP_HOST and SMTP_FROM_ADDRESS).";

    static readonly byte[] Logo = ReadLogo();

    static byte[] ReadLogo()
    {
        using var stream = typeof(EmailSender).Assembly.GetManifestResourceStream("EmailLogo.png")
            ?? throw new InvalidOperationException("The EmailLogo.png resource is missing.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    /// <summary>
    /// Sends a code. False (and nothing sent) when one went to this address for this purpose within the last minute,
    /// or <see cref="WindowLimit"/> already went this hour; <see cref="WaitMessage"/> then says how long to wait.
    /// </summary>
    public async Task<bool> SendCodeAsync(string to, string purpose, CodeEmail mail, CancellationToken ct)
    {
        if (!IsAvailable)
            throw new InvalidOperationException("Smtp is not configured.");
        var (key, windowKey) = Keys(to, purpose);
        if (sent.TryGetValue(key, out _))
            return false;
        // The hour starts with the first code, and the count lives as long as it.
        var window = sent.GetOrCreate(windowKey, entry =>
        {
            var count = new WindowCount { Until = DateTimeOffset.UtcNow + Window };
            entry.AbsoluteExpiration = count.Until;
            return count;
        })!;
        if (window.Count >= WindowLimit)
        {
            log.LogWarning("Limit of {Limit} {Purpose} emails an hour reached for an address; not sending", WindowLimit, purpose);
            return false;
        }
        sent.Set(key, DateTimeOffset.UtcNow + Cooldown, Cooldown);
        sent.Set("valid-" + key, true, CodeLife);
        Interlocked.Increment(ref window.Count);

        if (!options.IsConfigured)
        {
            log.LogWarning("SMTP isn't configured; email to {To} not sent: {Subject}\n{Text}", to, mail.Subject, mail.ToText());
            return true;
        }

        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(options.FromName, options.FromAddress));
        message.To.Add(MailboxAddress.Parse(to));
        message.Subject = mail.Subject;
        // The styled version, with the plain one for mail apps that don't show HTML. The logo travels inside the email
        // (a cid: image): mail apps don't show SVG, and Gmail drops data: URLs.
        var body = new BodyBuilder { TextBody = mail.ToText() };
        var logo = body.LinkedResources.Add("studyjit.png", Logo, new ContentType("image", "png"));
        logo.ContentId = MimeKit.Utils.MimeUtils.GenerateMessageId();
        body.HtmlBody = mail.ToHtml($"cid:{logo.ContentId}");
        message.Body = body.ToMessageBody();

        try
        {
            using var client = new SmtpClient();
            // Auto: TLS from the start on port 465, STARTTLS on 587.
            await client.ConnectAsync(options.Host, options.Port, SecureSocketOptions.Auto, ct);
            if (!string.IsNullOrEmpty(options.Username))
                await client.AuthenticateAsync(options.Username, options.Password, ct);
            await client.SendAsync(new SendRequest(message), ct);
            await client.DisconnectAsync(true, ct);
        }
        catch
        {
            // Didn't go out: let the user ask again straight away, and it doesn't count towards this hour's.
            sent.Remove(key);
            Interlocked.Decrement(ref window.Count);
            throw;
        }
        return true;
    }

    /// <summary>
    /// Why <see cref="SendCodeAsync"/> just said no, with how long until another code can go to this address; that wait
    /// also goes on <paramref name="response"/> as Retry-After (seconds), for the apps' "Resend code (0:42)" countdowns.
    /// </summary>
    public string WaitMessage(string to, string purpose, HttpResponse response)
    {
        var (key, windowKey) = Keys(to, purpose);
        var now = DateTimeOffset.UtcNow;
        var hourFull = sent.TryGetValue(windowKey, out WindowCount? window) && window!.Count >= WindowLimit;
        var wait = hourFull ? window!.Until - now : sent.TryGetValue(key, out DateTimeOffset until) ? until - now : Cooldown;
        response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return hourFull
            ? $"That's {WindowLimit} codes in the last hour. Check your inbox and spam, or ask for another in {Wait(wait)}."
            : $"A code was just sent. Check your inbox and spam, or ask for another in {Wait(wait)}.";
    }

    /// <summary>
    /// Whether a code went to this address for this purpose recently enough to still work. Kept in memory: after a
    /// restart, another has to be asked for.
    /// </summary>
    public bool WasSent(string to, string purpose) => sent.TryGetValue("valid-" + Keys(to, purpose).Key, out _);

    /// <summary>How long until <see cref="SendCodeAsync"/> takes another code for this address and purpose; zero when it does now.</summary>
    public TimeSpan NextCodeIn(string to, string purpose)
    {
        var (key, windowKey) = Keys(to, purpose);
        var now = DateTimeOffset.UtcNow;
        var until = sent.TryGetValue(windowKey, out WindowCount? window) && window!.Count >= WindowLimit ? window.Until
            : sent.TryGetValue(key, out DateTimeOffset next) ? next : now;
        return until > now ? until - now : TimeSpan.Zero;
    }

    /// <summary>Whether a code went to this address for this purpose moments ago (within the last minute): it still works.</summary>
    public bool JustSent(string to, string purpose) => sent.TryGetValue(Keys(to, purpose).Key, out _);

    static (string Key, string WindowKey) Keys(string to, string purpose)
    {
        var key = $"email-code:{purpose}:{to.ToUpperInvariant()}";
        return (key, "window-" + key);
    }

    static string Wait(TimeSpan wait) =>
        wait.TotalSeconds <= 60
            ? $"{Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds))} seconds"
            : $"{(int)Math.Ceiling(wait.TotalMinutes)} minutes";
}

/// <summary>How many codes went to one address for one purpose this hour, and when the hour ends (see <see cref="EmailSender"/>).</summary>
sealed class WindowCount
{
    public int Count;
    public DateTimeOffset Until;
}

/// <summary>
/// A one-time code email, in the app's look: dark background, a card, the code large in the accent colour. The
/// styles are inline and the layout is tables, since that's what mail apps reliably render.
/// </summary>
public record CodeEmail(string Subject, string Heading, string Intro, string Code, string Footer)
{
    // The app's colours (StudyJit/Resources/Styles/Colors.xaml).
    const string Bg = "#0A0F1C", Surface = "#151821", Surface2 = "#1D212C", Stroke = "#2C3240",
        TextPrimary = "#E8EDF6", TextSecondary = "#9AA3B5", TextTertiary = "#626B7E", Accent = "#4C95F5";
    const string Font = "'Open Sans','Segoe UI',Roboto,Helvetica,Arial,sans-serif";

    public string ToText() => $"{Heading}\n\n{Intro}\n\n{Code}\n\nIt's valid for 5 minutes.\n\n{Footer}\n\n- StudyJit";

    /// <summary>The styled email; <paramref name="logoSrc"/> is where the logo image is, e.g. a cid: reference to the attached one.</summary>
    public string ToHtml(string logoSrc)
    {
        static string E(string s) => System.Net.WebUtility.HtmlEncode(s);
        return $"""
            <!doctype html>
            <html lang="en">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta name="color-scheme" content="dark">
            <meta name="supported-color-schemes" content="dark">
            <title>{E(Subject)}</title>
            </head>
            <body style="margin:0;padding:0;background:{Bg};">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="background:{Bg};">
              <tr><td align="center" style="padding:32px 16px;">
                <table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="max-width:480px;">
                  <tr><td style="padding:0 4px 20px;">
                    <table role="presentation" cellpadding="0" cellspacing="0" border="0"><tr>
                      <td style="vertical-align:middle;padding-right:10px;">
                        <img src="{E(logoSrc)}" width="32" height="32" alt="" style="display:block;border:0;outline:none;width:32px;height:32px;">
                      </td>
                      <td style="vertical-align:middle;font-family:{Font};font-size:20px;font-weight:700;color:{TextPrimary};">StudyJit</td>
                    </tr></table>
                  </td></tr>
                  <tr><td style="background:{Surface};border:1px solid {Stroke};border-radius:20px;padding:28px 24px;">
                    <div style="font-family:{Font};font-size:24px;font-weight:700;color:{TextPrimary};margin:0 0 10px;">{E(Heading)}</div>
                    <div style="font-family:{Font};font-size:15px;line-height:22px;color:{TextSecondary};margin:0 0 22px;">{E(Intro)}</div>
                    <div style="background:{Surface2};border-radius:14px;padding:18px 12px;text-align:center;">
                      <div style="font-family:{Font};font-size:12px;font-weight:600;letter-spacing:1.2px;color:{TextTertiary};margin:0 0 6px;">YOUR CODE</div>
                      <div style="font-family:'SFMono-Regular',Consolas,'Courier New',monospace;font-size:34px;font-weight:700;letter-spacing:8px;color:{Accent};">{E(Code)}</div>
                    </div>
                    <div style="font-family:{Font};font-size:13px;color:{TextTertiary};margin:14px 0 0;text-align:center;">It's valid for 5 minutes.</div>
                  </td></tr>
                  <tr><td style="padding:18px 8px 0;font-family:{Font};font-size:12px;line-height:18px;color:{TextTertiary};text-align:center;">
                    {E(Footer)}
                  </td></tr>
                </table>
              </td></tr>
            </table>
            </body>
            </html>
            """;
    }
}
