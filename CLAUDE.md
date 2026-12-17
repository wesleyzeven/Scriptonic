# Scriptonic site — notes for Claude

Umbraco 19 (.NET 11) company site + customer portal. Follows the same
conventions as D:\Repos\ToyShop (see that repo's CLAUDE.md heritage):

- SQLite (`|DataDirectory|/…` connection strings), no external DB.
- ModelsBuilder `Nothing`, Razor precompiled at build → **edit views in the
  repo**, backoffice template editing does nothing.
- `SiteSeedHandler` seeds doc types/templates/member type/content idempotently
  on first boot; it never overwrites editor changes.
- Custom EF `SiteDbContext` (contact messages) migrates after `BootUmbracoAsync`.
- Tailwind v4 via `@tailwindcss/cli`; source `Assets/site.css`, output
  `wwwroot/css/site.css` (gitignored, built in Dockerfile stage).

Portal specifics:

- Members (type `portalKlant`) log in at `/portaal/login` **without a
  password**: e-mail address -> 6-digit code by mail -> `/portaal/login/code`
  (`Site/Portal/PortalLoginService.cs`). Codes live hashed in the site DB
  (`LoginCodes`), single use, 10 min, 5 guesses per code and 15 wrong guesses
  per address per day, throttled per address and per client (IPv6 per /64:
  5 code requests per 10 min, 15 per hour).
  Unknown addresses get the same responses, timing and messages but no mail
  (mail goes out from a background queue, `LoginCodeMailQueue`). An address with no
  member but a matching e-Boekhouden relation (email or invoice email) gets a
  member created + linked on first login. Mail goes through Umbraco's
  `IEmailSender` (`Umbraco:CMS:Global:Smtp`); homelab writes .eml files to
  umbraco/Logs/mail, Qweb needs real SMTP in secrets.json.
- Properties `relationId`/`relationCode` link members to e-Boekhouden.
- `IEboekhoudenClient`: live REST client when `Site:Eboekhouden:ApiToken` set,
  else demo client with sample data. Session token cached in
  `EboekhoudenSessionCache`, retried once on 401.
- e-Boekhouden REST API has **no quotes endpoint**: offertes are content nodes
  under the hidden "Portaal" node, matched by `relationCode`.
- The offerte doc type intentionally has **no template** (no public URL).

- Forwarded headers are trusted only from private-network proxies (homelab
  nginx-proxy-manager); on Qweb IIS faces the internet, so a client-sent
  X-Forwarded-For can't spoof the IP the login throttles on.

SEO (helpers in `Site/Seo.cs`):

- `_Layout.cshtml` emits robots/canonical/Open Graph and a JSON-LD graph
  (Organization, WebSite, WebPage, BreadcrumbList from the content tree);
  views add extras via `ViewData["JsonLd"]`, `["OgImage"]`, `["PageType"]`.
- Every doc type has an SEO group: `seoTitle`, `seoDescription`, `seoNoIndex`
  (noindex + out of the sitemap), `umbracoNaviHide` (menu only).
- MVC pages (portal, admin) set `ViewData["NoIndex"]` in the controller.
- The seeded "Pagina niet gevonden" node has a fixed key that
  `Umbraco:CMS:Content:Error404Collection` in appsettings.json points to.
- Media goes through `Seo.Crop`/`Seo.Srcset` (signed ImageSharp WebP crops).

Deploy:

- **Production = Qweb** (Plesk/IIS on a shared Windows server, no Docker):
  `deploy-qweb.yml` publishes self-contained win-x64 and pushes it with Web
  Deploy to IIS site `scriptonic.nl`. Secrets live in `secrets.json` in the site
  root (skipped by the sync); non-secret prod config is in
  `src/Scriptonic.Web/web.config`. Details: `deploy/qweb/README.md`.
- **Homelab (Linux, Docker) = staging/acceptance**: main → port 8220
  (scriptonic.local.io), develop/acceptance → 8230 (scriptonic-acc.local.io);
  8200/8210 are taken by the Beszel/Scrutiny monitoring stack. Compose dirs
  under C:\DockerProjects\Scriptonic\.

Planned: application portal ("sollicitatieportaal") as a later addition.
