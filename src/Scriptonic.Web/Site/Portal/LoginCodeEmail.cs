using System.Net;

namespace Scriptonic.Web.Site.Portal;

/// <summary>HTML body of the login-code e-mail (inline styles only, for mail clients).</summary>
public static class LoginCodeEmail
{
    public static string Html(string code, int lifetimeMinutes, string siteUrl)
    {
        string url = WebUtility.HtmlEncode(siteUrl);
        string host = WebUtility.HtmlEncode(new Uri(siteUrl).Host);
        return $$"""
            <!doctype html>
            <html lang="nl">
            <head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Je inlogcode</title></head>
            <body style="margin:0;padding:0;background:#fafaf8;font-family:'Segoe UI',Arial,sans-serif;color:#16181d">
              <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="background:#fafaf8;padding:32px 16px">
                <tr><td align="center">
                  <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="max-width:480px;background:#ffffff;border:1px solid #e3e5e9;border-radius:12px">
                    <tr><td style="padding:28px 32px 8px;font-family:'Courier New',monospace;font-weight:bold;font-size:15px;color:#4f709a">{ scriptonic }</td></tr>
                    <tr><td style="padding:8px 32px 0;font-size:20px;font-weight:600">Je inlogcode voor het klantportaal</td></tr>
                    <tr><td style="padding:12px 32px 0;font-size:15px;line-height:1.6;color:#4b5058">Vul deze code in op de inlogpagina om verder te gaan:</td></tr>
                    <tr><td align="center" style="padding:24px 32px">
                      <div style="display:inline-block;padding:14px 24px;background:#eef2f7;border-radius:10px;font-family:'Courier New',monospace;font-size:32px;font-weight:bold;letter-spacing:8px;color:#35516f">{{code}}</div>
                    </td></tr>
                    <tr><td style="padding:0 32px;font-size:14px;line-height:1.6;color:#4b5058">De code is {{lifetimeMinutes}} minuten geldig en werkt één keer.</td></tr>
                    <tr><td style="padding:12px 32px 28px;font-size:14px;line-height:1.6;color:#4b5058">Heb je deze code niet aangevraagd? Dan kun je deze e-mail negeren: zonder de code kan niemand inloggen.</td></tr>
                    <tr><td style="padding:16px 32px;border-top:1px solid #e3e5e9;font-size:12px;color:#4b5058">Scriptonic &middot; <a href="{{url}}" style="color:#4f709a">{{host}}</a></td></tr>
                  </table>
                </td></tr>
              </table>
            </body>
            </html>
            """;
    }
}
