using System.Globalization;
using System.Net;
using System.Net.Mail;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Scriptonic.Web.Site.Boekhouden;
using Scriptonic.Web.Site.Data;
using Umbraco.Cms.Core.Mail;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;

namespace Scriptonic.Web.Site.Portal;

public enum LoginCodeRequestResult
{
    /// <summary>Shown as "if the address is known, a code is on its way", also for addresses that get nothing.</summary>
    Accepted,

    /// <summary>Too many requests or wrong guesses for this address, or too many requests from this client.</summary>
    Throttled,
}

public enum LoginCodeVerifyStatus
{
    Success,

    /// <summary>
    /// No login. Deliberately one status for a wrong code, an expired, used or
    /// burned code, an address that never got a code and a throttled client,
    /// so the answer never shows whether an address is known.
    /// </summary>
    Invalid,

    /// <summary>The code was right, but the member could not be found or created.</summary>
    Unavailable,
}

public sealed record LoginCodeVerification(LoginCodeVerifyStatus Status, MemberIdentityUser? Member = null);

/// <summary>
/// Passwordless portal login: a visitor enters an e-mail address, gets a
/// 6-digit one-time code by mail and logs in with it.
/// <list type="bullet">
/// <item>An approved, not locked-out portal member gets a code.</item>
/// <item>An address without a member gets a code when an e-Boekhouden relation
/// has it as e-mail or invoice e-mail; on the first successful login the member
/// is created and linked to that relation (relationId, relationCode,
/// companyName), the link <see cref="MemberRelationAutoLinkHandler"/> makes for
/// members created by hand.</item>
/// <item>Any other address gets nothing, and the visitor can't tell the
/// difference: same responses, same work (the e-Boekhouden lookup runs for
/// every address), mail sent in the background.</item>
/// </list>
/// Codes are stored as salted HMACs, work once, expire, and only the newest code
/// of an address works. Guessing is bounded per code, per address per day and
/// per client per hour (see <see cref="LoginCodeOptions"/>).
/// </summary>
public class PortalLoginService
{
    // Requests and verifications for one address run one at a time (striped
    // by hash: a single-process app, so in-memory locks are enough).
    private static readonly SemaphoreSlim[] AddressLocks =
        Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    private readonly SiteDbContext _db;
    private readonly IMemberService _memberService;
    private readonly IMemberManager _memberManager;
    private readonly IEboekhoudenClient _boekhouden;
    private readonly IEmailSender _emailSender;
    private readonly LoginCodeMailQueue _mailQueue;
    private readonly IMemoryCache _cache;
    private readonly LoginCodeOptions _options;
    private readonly IWebHostEnvironment _environment;
    private readonly TimeProvider _time;
    private readonly ILogger<PortalLoginService> _logger;

    public PortalLoginService(
        SiteDbContext db,
        IMemberService memberService,
        IMemberManager memberManager,
        IEboekhoudenClient boekhouden,
        IEmailSender emailSender,
        LoginCodeMailQueue mailQueue,
        IMemoryCache cache,
        IOptions<LoginCodeOptions> options,
        IWebHostEnvironment environment,
        TimeProvider time,
        ILogger<PortalLoginService> logger)
    {
        _db = db;
        _memberService = memberService;
        _memberManager = memberManager;
        _boekhouden = boekhouden;
        _emailSender = emailSender;
        _mailQueue = mailQueue;
        _cache = cache;
        _options = options.Value;
        _environment = environment;
        _time = time;
        _logger = logger;
    }

    /// <summary>Trims and lower-cases an e-mail address; false when it is not a plain, valid address.</summary>
    public static bool TryNormalizeEmail(string? input, out string email)
    {
        email = (input ?? string.Empty).Trim().ToLowerInvariant();
        return email.Length is > 0 and <= 254
            && MailAddress.TryCreate(email, out MailAddress? parsed)
            && parsed.Address == email
            && string.IsNullOrEmpty(parsed.DisplayName);
    }

    /// <summary>Throttling key for a client: its IPv4 address, or its IPv6 /64 (one subscriber's whole range).</summary>
    public static string? ClientKey(IPAddress? address)
    {
        if (address is null)
        {
            return null;
        }
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }
        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address.ToString();
        }
        byte[] bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }

    // ---- Request -----------------------------------------------------------

    public async Task<LoginCodeRequestResult> RequestCodeAsync(string normalizedEmail, string? clientKey, CancellationToken ct)
    {
        string email = normalizedEmail;
        SemaphoreSlim gate = LockFor(email);
        await gate.WaitAsync(ct);
        try
        {
            DateTime now = _time.GetUtcNow().UtcDateTime;
            DateTime hourAgo = now.AddHours(-1);
            DateTime dayAgo = now.AddDays(-1);
            await _db.LoginCodes.Where(c => c.CreatedUtc < now.AddDays(-2)).ExecuteDeleteAsync(ct);

            // Throttle before the eligibility check, and count every request,
            // known address or not, so throttling never tells the two apart.
            List<DateTime> recent = await _db.LoginCodes
                .Where(c => c.Email == email && c.CreatedUtc > dayAgo)
                .Select(c => c.CreatedUtc)
                .ToListAsync(ct);
            DateTime cooldownStart = now.AddSeconds(-_options.ResendCooldownSeconds);
            if (recent.Count >= _options.MaxCodesPerEmailPerDay
                || recent.Count(t => t > hourAgo) >= _options.MaxCodesPerEmailPerHour
                || recent.Any(t => t > cooldownStart))
            {
                _logger.LogInformation("Login code request for {Email} throttled (address limit)", email);
                return LoginCodeRequestResult.Throttled;
            }
            if (await FailedGuessesAsync(email, dayAgo, ct) >= _options.MaxFailedGuessesPerEmailPerDay)
            {
                _logger.LogWarning("Login code request for {Email} refused: too many wrong codes in 24 h", email);
                return LoginCodeRequestResult.Throttled;
            }
            if (clientKey is not null)
            {
                List<DateTime> fromClient = await _db.LoginCodes
                    .Where(c => c.RequestIp == clientKey && c.CreatedUtc > hourAgo)
                    .Select(c => c.CreatedUtc)
                    .ToListAsync(ct);
                DateTime tenMinutesAgo = now.AddMinutes(-10);
                if (fromClient.Count >= _options.MaxRequestsPerIpPerHour
                    || fromClient.Count(t => t > tenMinutesAgo) >= _options.MaxRequestsPerIpPerTenMinutes)
                {
                    _logger.LogWarning("Login code request for {Email} throttled (client limit for {Client})", email, clientKey);
                    return LoginCodeRequestResult.Throttled;
                }
            }

            (bool allowed, long? relationId) = await CheckEligibilityAsync(email, ct);

            var row = new LoginCode
            {
                Email = email,
                CreatedUtc = now,
                ExpiresUtc = now.AddMinutes(_options.CodeLifetimeMinutes),
                RequestIp = clientKey,
                RelationId = relationId,
            };
            string? code = null;
            if (allowed)
            {
                code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
                row.Salt = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
                row.CodeHash = HashCode(row.Salt, code);

                // Only the newest code of an address works.
                await _db.LoginCodes
                    .Where(c => c.Email == email && c.CodeHash != null && c.UsedUtc == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(c => c.UsedUtc, now), ct);
            }
            _db.LoginCodes.Add(row);
            await _db.SaveChangesAsync(ct);

            if (code is null)
            {
                _logger.LogInformation("Login code requested for {Email}: no portal member or e-Boekhouden relation, nothing sent", email);
            }
            else if (!_emailSender.IsEmailConfigured())
            {
                if (_environment.IsDevelopment())
                {
                    _logger.LogWarning("SMTP not configured; development login code for {Email}: {Code}", email, code);
                }
                else
                {
                    _logger.LogError("Cannot send a login code to {Email}: no SMTP settings (Umbraco:CMS:Global:Smtp)", email);
                }
            }
            else if (!_mailQueue.TryEnqueue(email, code))
            {
                _logger.LogError("Login code mail queue full; nothing sent to {Email}", email);
            }
            return LoginCodeRequestResult.Accepted;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<(bool Allowed, long? RelationId)> CheckEligibilityAsync(string email, CancellationToken ct)
    {
        IMember? member = _memberService.GetByEmail(email);

        // Look the relation up for every address, members included, so the
        // response time doesn't show whether the address belongs to a member.
        EboekRelation? relation = null;
        try
        {
            relation = await _boekhouden.FindRelationByEmailAsync(email, ct);
        }
        catch (Exception ex)
        {
            _logger.Log(member is null ? LogLevel.Error : LogLevel.Warning, ex,
                "e-Boekhouden lookup failed for login code request {Email}", email);
        }

        if (member is not null)
        {
            return (await GetActivePortalMemberAsync(member) is not null, null);
        }
        return relation is null ? (false, null) : (true, relation.Id);
    }

    // ---- Verify ------------------------------------------------------------

    public async Task<LoginCodeVerification> VerifyCodeAsync(string? rawEmail, string? rawCode, string? clientKey, CancellationToken ct)
    {
        if (clientKey is not null && ClientFailures(clientKey) >= _options.MaxFailedGuessesPerIpPerHour)
        {
            _logger.LogWarning("Login code check refused for client {Client}: too many wrong codes this hour", clientKey);
            return new(LoginCodeVerifyStatus.Invalid);
        }
        string code = new((rawCode ?? string.Empty).Where(char.IsAsciiDigit).ToArray());
        if (!TryNormalizeEmail(rawEmail, out string email) || code.Length != 6)
        {
            RecordClientFailure(clientKey);
            return new(LoginCodeVerifyStatus.Invalid);
        }

        long? relationId;
        SemaphoreSlim gate = LockFor(email);
        await gate.WaitAsync(ct);
        try
        {
            DateTime now = _time.GetUtcNow().UtcDateTime;
            if (await FailedGuessesAsync(email, now.AddDays(-1), ct) >= _options.MaxFailedGuessesPerEmailPerDay)
            {
                _logger.LogWarning("Login code check for {Email} refused: too many wrong codes in 24 h", email);
                RecordClientFailure(clientKey);
                return new(LoginCodeVerifyStatus.Invalid);
            }

            LoginCode? row = await _db.LoginCodes.AsNoTracking()
                .Where(c => c.Email == email && c.CodeHash != null && c.UsedUtc == null)
                .OrderByDescending(c => c.CreatedUtc)
                .FirstOrDefaultAsync(ct);
            if (row is null || row.ExpiresUtc <= now)
            {
                RecordClientFailure(clientKey);
                return new(LoginCodeVerifyStatus.Invalid);
            }

            // Count the guess atomically, so parallel posts can't exceed the limit.
            int counted = await _db.LoginCodes
                .Where(c => c.Id == row.Id && c.UsedUtc == null && c.Attempts < _options.MaxAttempts)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Attempts, c => c.Attempts + 1), ct);
            if (counted == 0)
            {
                RecordClientFailure(clientKey);
                return new(LoginCodeVerifyStatus.Invalid);
            }

            bool match = CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(HashCode(row.Salt!, code)),
                Encoding.ASCII.GetBytes(row.CodeHash!));
            if (!match)
            {
                RecordClientFailure(clientKey);
                if (row.Attempts + 1 >= _options.MaxAttempts)
                {
                    await _db.LoginCodes.Where(c => c.Id == row.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.UsedUtc, now), ct);
                    _logger.LogWarning("Login code for {Email} burned after {Attempts} wrong guesses", email, _options.MaxAttempts);
                }
                return new(LoginCodeVerifyStatus.Invalid);
            }

            // Single use: only one request can claim the code.
            int claimed = await _db.LoginCodes
                .Where(c => c.Id == row.Id && c.UsedUtc == null)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(c => c.UsedUtc, now)
                    .SetProperty(c => c.VerifiedUtc, now), ct);
            if (claimed == 0)
            {
                return new(LoginCodeVerifyStatus.Invalid);
            }
            relationId = row.RelationId;
        }
        finally
        {
            gate.Release();
        }

        try
        {
            MemberIdentityUser? member = await EnsureMemberAsync(email, relationId, ct);
            return member is null
                ? new(LoginCodeVerifyStatus.Unavailable)
                : new(LoginCodeVerifyStatus.Success, member);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not find or create the portal member for {Email}", email);
            return new(LoginCodeVerifyStatus.Unavailable);
        }
    }

    /// <summary>
    /// Returns the member for a verified address, creating and linking it on
    /// the first login. Null when the address may (no longer) log in.
    /// </summary>
    private async Task<MemberIdentityUser?> EnsureMemberAsync(string email, long? relationId, CancellationToken ct)
    {
        IMember? member = _memberService.GetByEmail(email);
        if (member is not null)
        {
            MemberIdentityUser? identity = await GetActivePortalMemberAsync(member);
            if (identity is null)
            {
                _logger.LogWarning("Verified login for {Email}, but the member is not an approved, active portal member", email);
                return null;
            }
            if (member.GetValue<int>("relationId") <= 0)
            {
                // Not linked yet: saving lets MemberRelationAutoLinkHandler try again.
                _memberService.Save(member);
            }
            return identity;
        }

        EboekRelation? relation = relationId is long id
            ? await _boekhouden.GetRelationAsync(id, ct)
            : await _boekhouden.FindRelationByEmailAsync(email, ct);
        if (relation is null || !relation.HasEmail(email))
        {
            _logger.LogWarning("Verified login for {Email}, but e-Boekhouden relation {RelationId} no longer has this address; no member created", email, relationId);
            return null;
        }

        string name = string.IsNullOrWhiteSpace(relation.Contact) ? relation.Name : relation.Contact.Trim();
        member = _memberService.CreateMember(email, email, string.IsNullOrWhiteSpace(name) ? email : name, SiteAliases.MemberType);
        member.IsApproved = true;
        member.SetValue("relationId", (int)relation.Id);
        member.SetValue("relationCode", relation.Code ?? string.Empty);
        member.SetValue("companyName", relation.Name);
        _memberService.Save(member);
        _memberService.AssignRoles([member.Id], [SiteAliases.MemberGroup]);
        _logger.LogInformation("Created portal member {Email} on first login, linked to e-Boekhouden relation {Id} ({Code}, {Name})",
            email, relation.Id, relation.Code, relation.Name);

        return await _memberManager.FindByIdAsync(member.Key.ToString());
    }

    /// <summary>The member's identity when it is an approved portal member that Umbraco doesn't consider locked out.</summary>
    private async Task<MemberIdentityUser?> GetActivePortalMemberAsync(IMember member)
    {
        if (member.ContentType.Alias != SiteAliases.MemberType || !member.IsApproved)
        {
            return null;
        }
        MemberIdentityUser? identity = await _memberManager.FindByIdAsync(member.Key.ToString());
        return identity is null || await _memberManager.IsLockedOutAsync(identity) ? null : identity;
    }

    // ---- Helpers -----------------------------------------------------------

    private static SemaphoreSlim LockFor(string email)
        => AddressLocks[(StringComparer.Ordinal.GetHashCode(email) & int.MaxValue) % AddressLocks.Length];

    /// <summary>Wrong guesses for an address since <paramref name="since"/>, over all its codes.</summary>
    private Task<int> FailedGuessesAsync(string email, DateTime since, CancellationToken ct)
        => _db.LoginCodes
            .Where(c => c.Email == email && c.CodeHash != null && c.CreatedUtc > since)
            .SumAsync(c => c.VerifiedUtc == null ? c.Attempts : c.Attempts - 1, ct);

    private int ClientFailures(string clientKey)
        => _cache.TryGetValue(FailureKey(clientKey), out StrongBox<int>? box) ? box!.Value : 0;

    private void RecordClientFailure(string? clientKey)
    {
        if (clientKey is null)
        {
            return;
        }
        StrongBox<int> box = _cache.GetOrCreate(FailureKey(clientKey), entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(1);
            return new StrongBox<int>();
        })!;
        Interlocked.Increment(ref box.Value);
    }

    private static string FailureKey(string clientKey) => "portal-login-failures:" + clientKey;

    private static string HashCode(string saltHex, string code)
        => Convert.ToHexString(HMACSHA256.HashData(Convert.FromHexString(saltHex), Encoding.ASCII.GetBytes(code)));
}
