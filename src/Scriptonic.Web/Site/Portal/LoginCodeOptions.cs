namespace Scriptonic.Web.Site.Portal;

/// <summary>
/// Settings for the portal's e-mail login codes (section <c>Site:LoginCode</c>).
/// The defaults are what production uses; override per environment if needed.
/// </summary>
public class LoginCodeOptions
{
    public const string SectionName = "Site:LoginCode";

    /// <summary>How long a code stays valid.</summary>
    public int CodeLifetimeMinutes { get; set; } = 10;

    /// <summary>Guesses allowed per code before it is burned.</summary>
    public int MaxAttempts { get; set; } = 5;

    /// <summary>Minimum time between two code requests for the same address.</summary>
    public int ResendCooldownSeconds { get; set; } = 60;

    /// <summary>Code requests per address per hour.</summary>
    public int MaxCodesPerEmailPerHour { get; set; } = 5;

    /// <summary>Code requests per address per 24 hours (caps the mail a stranger can trigger).</summary>
    public int MaxCodesPerEmailPerDay { get; set; } = 10;

    /// <summary>
    /// Wrong guesses per address per 24 hours, over all its codes. Once reached
    /// the address gets no codes and no logins until the window has passed:
    /// this, not the per-code limit, is what bounds guessing a 6-digit code.
    /// </summary>
    public int MaxFailedGuessesPerEmailPerDay { get; set; } = 15;

    /// <summary>Code requests per client (IP, IPv6 /64) per 10 minutes, all addresses together.</summary>
    public int MaxRequestsPerIpPerTenMinutes { get; set; } = 5;

    /// <summary>Code requests per client (IP, IPv6 /64) per hour, all addresses together.</summary>
    public int MaxRequestsPerIpPerHour { get; set; } = 15;

    /// <summary>Failed code entries per client (IP, IPv6 /64) per hour, all addresses together.</summary>
    public int MaxFailedGuessesPerIpPerHour { get; set; } = 30;
}
