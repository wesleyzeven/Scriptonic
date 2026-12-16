# Scriptonic

Bedrijfswebsite + klantportaal van Scriptonic, gebouwd op **Umbraco 19 (.NET 11)**.

- **Marketing site** (Nederlands): diensten (websites, games, maatwerk), portfolio
  (Vivian den Hollander, Hans den Hollander, Trails of Hooves), over ons, contact.
- **Klantportaal** (`/portaal`): klanten loggen in **zonder wachtwoord**: ze
  vullen hun e-mailadres in en krijgen een **code van 6 cijfers** per e-mail
  (10 minuten geldig, één keer bruikbaar). Ze zijn dan ingelogd als Umbraco-member en zien hun
  **facturen live uit e-Boekhouden**, hun **offertes** (beheerd als content onder
  *Portaal* in de backoffice) en kunnen hun **gegevens inzien en wijzigen** —
  wijzigingen gaan via `PATCH /v1/relation` direct naar e-Boekhouden.
- **SEO**: per-pagina meta/OG-tags, canonical URLs, JSON-LD Organization,
  `/sitemap.xml` en `/robots.txt`.
- **Contactformulier** met honeypot; berichten in SQLite, uitlezen via
  `/admin/berichten?key=<SITE_ADMIN_KEY>`.

## e-Boekhouden

De REST API (`https://api.e-boekhouden.nl`) kent **geen offertes-endpoint** —
alleen facturen, relaties, mutaties enz. Daarom:

- **Facturen**: live via `GET /v1/invoice?relationId=…` + open posten via
  `GET /v1/mutation/invoice/outstanding`.
- **Offertes**: als content-items onder *Portaal* in de backoffice (nummer,
  bedrag, status, PDF), gekoppeld aan de klant via **relatiecode**.
- Members van type *Portaal klant* hebben `relationId` + `relationCode`
  properties. **Je hoeft klanten niet meer zelf aan te maken**: logt iemand in
  met het e-mailadres (of factuur-e-mailadres) van een relatie in e-Boekhouden,
  dan wordt bij de eerste geslaagde login de member aangemaakt en gekoppeld.
  Handmatig aanmaken kan nog steeds (de koppeling vult zich dan bij opslaan).
  Een member blokkeren: zet *Approved* uit in de backoffice.
- Adressen zonder member en zonder relatie krijgen geen code; de inlogpagina
  geeft hetzelfde antwoord, zodat niet te zien is welke adressen bekend zijn.

De codes gaan via Umbraco's mailer (`Umbraco:CMS:Global:Smtp`). Zonder
SMTP-instellingen kan niemand inloggen (in Development komt de code in het log).

Zonder `Site:Eboekhouden:ApiToken` draait het portaal in **demo-modus** met
voorbeelddata en (op acc/dev) demo-klanten `demo@scriptonic.nl`,
`klant2@scriptonic.nl` en `klant3@scriptonic.nl` (die laatste heeft nog geen
member: de eerste login maakt hem aan).

## Lokaal draaien

```bash
cd src/Scriptonic.Web
npm install && npm run build   # Tailwind → wwwroot/css/site.css
dotnet run                     # http://localhost:5210 (admin: wesley@scriptonic.nl / ChangeMe123!)
```

Of als container: `docker compose up --build` → http://localhost:8209.

Eerste boot: unattended install + idempotente seeding (documenttypes, templates,
membertype, startcontent). Templates zijn build-time gecompileerd
(ModelsBuilder `Nothing`) — views wijzig je in de repo, niet in de backoffice.

## Deploy

| Omgeving   | Branch                 | Waar                                                |
|------------|------------------------|-----------------------------------------------------|
| production | `main` / `v*`-tag      | Qweb (Plesk/IIS, Web Deploy) → scriptonic.nl        |
| staging    | `main` / `v*`-tag      | homelab Docker, poort 8220, scriptonic.local.io     |
| acceptance | `develop`/`acceptance` | homelab Docker, poort 8230, scriptonic-acc.local.io |

**Qweb (productie)**: `.github/workflows/deploy-qweb.yml` publiceert self-contained
win-x64 en pusht met Web Deploy naar Plesk (geen Docker daar). Secrets staan in
`secrets.json` in de site-root op de server. Setup en details: `deploy/qweb/README.md`.

**Homelab (staging/acceptance)**: GitHub Actions (self-hosted runner `homelab, windows`) bouwt de image en doet
`docker compose up -d` vanuit `C:\DockerProjects\Scriptonic\{acceptance,production}`.
Zet daar eerst `.env` neer (zie `deploy/*/.env.example`).

## Later

- **Sollicitatieportaal**: komt als aparte sectie/module op deze site.
- Contactformulier-notificaties per e-mail (SMTP staat nu klaar voor de inlogcodes).
