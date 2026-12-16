using System.Threading.Channels;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Core.Configuration.Models;
using Umbraco.Cms.Core.Mail;
using Umbraco.Cms.Core.Models.Email;

namespace Scriptonic.Web.Site.Portal;

/// <summary>
/// Login codes are mailed in the background, so the login page answers just
/// as fast (and just the same) whether or not an address gets a code, and a
/// slow or failing mail server can't be used to tell addresses apart.
/// </summary>
public class LoginCodeMailQueue
{
    private readonly Channel<(string Email, string Code)> _channel =
        Channel.CreateBounded<(string, string)>(new BoundedChannelOptions(500) { FullMode = BoundedChannelFullMode.DropWrite });

    public bool TryEnqueue(string email, string code) => _channel.Writer.TryWrite((email, code));

    public IAsyncEnumerable<(string Email, string Code)> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
}

public class LoginCodeMailSender : BackgroundService
{
    private const string EmailType = "PortalLoginCode";

    private readonly LoginCodeMailQueue _queue;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IOptionsMonitor<GlobalSettings> _globalSettings;
    private readonly IOptionsMonitor<LoginCodeOptions> _options;
    private readonly IOptionsMonitor<SiteOptions> _siteOptions;
    private readonly ILogger<LoginCodeMailSender> _logger;

    public LoginCodeMailSender(
        LoginCodeMailQueue queue,
        IServiceScopeFactory scopeFactory,
        IOptionsMonitor<GlobalSettings> globalSettings,
        IOptionsMonitor<LoginCodeOptions> options,
        IOptionsMonitor<SiteOptions> siteOptions,
        ILogger<LoginCodeMailSender> logger)
    {
        _queue = queue;
        _scopeFactory = scopeFactory;
        _globalSettings = globalSettings;
        _options = options;
        _siteOptions = siteOptions;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach ((string email, string code) in _queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                using IServiceScope scope = _scopeFactory.CreateScope();
                IEmailSender sender = scope.ServiceProvider.GetRequiredService<IEmailSender>();
                string siteUrl = _siteOptions.CurrentValue.PublicBaseUrl.TrimEnd('/');
                int lifetime = _options.CurrentValue.CodeLifetimeMinutes;
                var message = new EmailMessage(
                    _globalSettings.CurrentValue.Smtp?.From,
                    email,
                    $"Je inlogcode voor het Scriptonic klantportaal: {code}",
                    LoginCodeEmail.Html(code, lifetime, siteUrl),
                    isBodyHtml: true);
                await sender.SendAsync(message, EmailType, enableNotification: false, expires: null);
                _logger.LogInformation("Login code sent to {Email}", email);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Sending the login code to {Email} failed", email);
            }
        }
    }
}
