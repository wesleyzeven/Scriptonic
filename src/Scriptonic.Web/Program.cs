using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Scriptonic.Web.Site;
using Scriptonic.Web.Site.Boekhouden;
using Scriptonic.Web.Site.Data;
using Scriptonic.Web.Site.Portal;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

// Qweb/Plesk (IIS) hosting: secrets are kept in secrets.json in the site root,
// outside git and outside the Web Deploy sync. Absent everywhere else.
builder.Configuration.AddJsonFile("secrets.json", optional: true, reloadOnChange: true);

builder.CreateUmbracoBuilder()
    .AddBackOffice()
    .AddWebsite()
    .AddComposers()
    .Build();

// Site services
builder.Services.Configure<SiteOptions>(builder.Configuration.GetSection(SiteOptions.SectionName));
// Resolve |DataDirectory| ourselves: Microsoft.Data.Sqlite only expands it when
// the AppDomain "DataDirectory" slot is set, which is not guaranteed on IIS.
string umbracoDataDir = Path.Combine(builder.Environment.ContentRootPath, "umbraco", "Data");
string siteDbDsn = (builder.Configuration.GetConnectionString("siteDbDSN")
        ?? "Data Source=|DataDirectory|/Site.sqlite.db;Cache=Shared;Foreign Keys=True;Pooling=True")
    .Replace("|DataDirectory|", umbracoDataDir);
builder.Services.AddDbContext<SiteDbContext>(options => options.UseSqlite(siteDbDsn));
builder.Services.AddHttpContextAccessor();
builder.Services.AddHttpClient();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddMemoryCache();

// Portal login: e-mail address + one-time code, sent with Umbraco's
// IEmailSender (SMTP settings in Umbraco:CMS:Global:Smtp).
builder.Services.Configure<LoginCodeOptions>(builder.Configuration.GetSection(LoginCodeOptions.SectionName));
builder.Services.AddScoped<PortalLoginService>();
builder.Services.AddSingleton<LoginCodeMailQueue>();
builder.Services.AddHostedService<LoginCodeMailSender>();
// A pickup folder (homelab, local dev) must exist before the first mail.
string? mailPickupDir = builder.Configuration["Umbraco:CMS:Global:Smtp:PickupDirectoryLocation"];
if (!string.IsNullOrWhiteSpace(mailPickupDir))
{
    Directory.CreateDirectory(mailPickupDir);
}

// Persist data-protection keys next to the SQLite databases. On IIS without a
// loaded user profile the keys would otherwise be ephemeral, logging everyone
// out (backoffice, portal, antiforgery) on every app-pool recycle. In Docker
// the folder is the umbraco-data volume, so keys survive restarts there too.
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(
        Path.Combine(builder.Environment.ContentRootPath, "umbraco", "Data", "DataProtection-Keys")));

// e-Boekhouden: live client when an API token is configured, otherwise a demo
// client with sample data (used on acceptance / local dev).
string? eboekToken = builder.Configuration["Site:Eboekhouden:ApiToken"];
if (!string.IsNullOrWhiteSpace(eboekToken))
{
    builder.Services.AddSingleton<EboekhoudenSessionCache>();
    builder.Services.AddSingleton<EboekhoudenEmailIndex>();
    builder.Services.AddScoped<IEboekhoudenClient, EboekhoudenClient>();
}
else
{
    builder.Services.AddSingleton<DemoEboekhoudenStore>();
    builder.Services.AddScoped<IEboekhoudenClient, DemoEboekhoudenClient>();
}

// Behind nginx-proxy-manager (homelab): honor X-Forwarded-Proto/For so
// absolute URLs use the public https hostname and the client IP is the real
// one. Only proxies on private networks are trusted: on Qweb, IIS faces the
// internet directly, and a client-sent X-Forwarded-For must not be able to
// fake the IP the portal login throttles on.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedFor;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
    foreach (string network in new[]
    {
        "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "127.0.0.0/8", "::1/128", "fc00::/7",
        "::ffff:10.0.0.0/104", "::ffff:172.16.0.0/108", "::ffff:192.168.0.0/112", "::ffff:127.0.0.0/104",
    })
    {
        options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
    }
});

// Make sure the SQLite folder exists before anything opens a connection.
Directory.CreateDirectory(umbracoDataDir);

WebApplication app = builder.Build();

app.UseForwardedHeaders();

await app.BootUmbracoAsync();

// Apply site schema migrations (contact messages) after Umbraco boot.
using (IServiceScope scope = app.Services.CreateScope())
{
    SiteDbContext siteDb = scope.ServiceProvider.GetRequiredService<SiteDbContext>();
    siteDb.Database.Migrate();
}

string appVersion = builder.Configuration["Site:AppVersion"] ?? "dev";
app.MapGet("/health", () => Results.Ok(new { status = "ok", version = appVersion }));

// Site assets (css/js/img) are referenced with asp-append-version, so a
// changed file always gets a new URL: fingerprinted responses can be cached
// for a year, plain ones for a day. Umbraco media (/media, ImageSharp) is
// deliberately left to Umbraco's own pipeline.
app.UseWhen(
    ctx => ctx.Request.Path.StartsWithSegments("/css")
        || ctx.Request.Path.StartsWithSegments("/js")
        || ctx.Request.Path.StartsWithSegments("/img")
        || ctx.Request.Path == "/favicon.png",
    branch => branch.UseStaticFiles(new StaticFileOptions
    {
        OnPrepareResponse = r => r.Context.Response.Headers.CacheControl =
            r.Context.Request.Query.ContainsKey("v")
                ? "public,max-age=31536000,immutable"
                : "public,max-age=86400",
    }));

app.UseUmbraco()
    .WithMiddleware(u =>
    {
        u.UseBackOffice();
        u.UseWebsite();
    })
    .WithEndpoints(u =>
    {
        u.UseBackOfficeEndpoints();
        u.UseWebsiteEndpoints();
    });

// Attribute-routed controllers (/portaal, /contact, /sitemap.xml, /admin/berichten).
app.MapControllers();

await app.RunAsync();
