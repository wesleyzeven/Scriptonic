using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Scriptonic.Web.Site;
using Scriptonic.Web.Site.Boekhouden;
using Scriptonic.Web.Site.Portal;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Web.Common.Security;

namespace Scriptonic.Web.Controllers;

public record PortalUser(string Name, string Email, long RelationId, string RelationCode, string CompanyName);

public class PortalLoginModel
{
    public string Email { get; set; } = string.Empty;
    public string? ReturnUrl { get; set; }
}

public class PortalLoginCodeModel
{
    public string Email { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string? ReturnUrl { get; set; }
}

public class PortalProfileModel
{
    public string Name { get; set; } = string.Empty;
    public string? Contact { get; set; }
    public string? Address { get; set; }
    public string? PostalCode { get; set; }
    public string? City { get; set; }
    public string? Country { get; set; }
    public string? PhoneNumber { get; set; }
    public string? EmailAddress { get; set; }
    public string? Website { get; set; }
}

/// <summary>
/// Customer portal: passwordless login (e-mail + one-time code, see
/// <see cref="PortalLoginService"/>), dashboard, invoices and quotes ("facturen en
/// offertes"), and profile editing synced to e-Boekhouden. All pages except
/// login require an authenticated Umbraco member of type portalKlant.
/// </summary>
[Route("portaal")]
public class PortalController : Controller
{
    private readonly IMemberManager _memberManager;
    private readonly IMemberSignInManager _signInManager;
    private readonly IMemberService _memberService;
    private readonly IEboekhoudenClient _boekhouden;
    private readonly PortalLoginService _login;
    private readonly SiteContentService _siteContent;
    private readonly ILogger<PortalController> _logger;

    public PortalController(
        IMemberManager memberManager,
        IMemberSignInManager signInManager,
        IMemberService memberService,
        IEboekhoudenClient boekhouden,
        PortalLoginService login,
        SiteContentService siteContent,
        ILogger<PortalController> logger)
    {
        _memberManager = memberManager;
        _signInManager = signInManager;
        _memberService = memberService;
        _boekhouden = boekhouden;
        _login = login;
        _siteContent = siteContent;
        _logger = logger;
    }

    /// <summary>Portal pages (login included) are private: never indexed, no canonical.</summary>
    public override void OnActionExecuting(ActionExecutingContext context)
    {
        ViewData["NoIndex"] = true;
        base.OnActionExecuting(context);
    }

    // ---- Auth -------------------------------------------------------------

    private const string LoginEmailKey = "PortalLoginEmail";
    private const string LoginNoticeKey = "PortalLoginNotice";
    private const string LoginView = "~/Views/Portal/Login.cshtml";
    private const string LoginCodeView = "~/Views/Portal/LoginCode.cshtml";

    [HttpGet("login")]
    public async Task<IActionResult> Login(string? returnUrl = null)
    {
        if (await GetPortalUserAsync() is not null)
        {
            return RedirectToAction(nameof(Dashboard));
        }
        return View(LoginView, new PortalLoginModel { ReturnUrl = returnUrl });
    }

    /// <summary>Step 1: e-mail address in, code out (if the address may log in).</summary>
    [HttpPost("login")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Login(PortalLoginModel model, CancellationToken ct)
    {
        if (!PortalLoginService.TryNormalizeEmail(model.Email, out string email))
        {
            ModelState.AddModelError(string.Empty, "Vul een geldig e-mailadres in.");
            return View(LoginView, model);
        }

        if (await _login.RequestCodeAsync(email, ClientKey(), ct) == LoginCodeRequestResult.Throttled)
        {
            TempData[LoginNoticeKey] = "Je hebt kort geleden al een code aangevraagd. Gebruik de code uit de laatste e-mail, of probeer het later opnieuw.";
        }

        TempData[LoginEmailKey] = email;
        return RedirectToAction(nameof(LoginCode), new { returnUrl = model.ReturnUrl });
    }

    /// <summary>Step 2: the code form for the address from step 1.</summary>
    [HttpGet("login/code")]
    public async Task<IActionResult> LoginCode(string? returnUrl = null)
    {
        if (await GetPortalUserAsync() is not null)
        {
            return RedirectToAction(nameof(Dashboard));
        }
        if (TempData.Peek(LoginEmailKey) is not string email)
        {
            return RedirectToAction(nameof(Login), new { returnUrl });
        }
        ViewData["Notice"] = TempData[LoginNoticeKey];
        return View(LoginCodeView, new PortalLoginCodeModel { Email = email, ReturnUrl = returnUrl });
    }

    [HttpPost("login/code")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> LoginCode(PortalLoginCodeModel model, CancellationToken ct)
    {
        LoginCodeVerification verification = await _login.VerifyCodeAsync(model.Email, model.Code, ClientKey(), ct);
        switch (verification.Status)
        {
            case LoginCodeVerifyStatus.Success:
                await _signInManager.SignInAsync(verification.Member!, isPersistent: true);
                TempData.Remove(LoginEmailKey);
                _logger.LogInformation("Portal login with e-mail code for {Email}", verification.Member!.Email);
                return !string.IsNullOrEmpty(model.ReturnUrl) && Url.IsLocalUrl(model.ReturnUrl)
                    ? Redirect(model.ReturnUrl)
                    : RedirectToAction(nameof(Dashboard));
            case LoginCodeVerifyStatus.Invalid:
                // One message for wrong, expired, used and never-sent codes alike.
                ModelState.AddModelError(string.Empty, "Deze code klopt niet of is verlopen. Controleer de code in de e-mail, of vraag hieronder een nieuwe code aan.");
                break;
            default:
                ModelState.AddModelError(string.Empty, "Inloggen lukt nu even niet. Probeer het later opnieuw of neem contact met ons op.");
                break;
        }
        model.Code = string.Empty;
        return View(LoginCodeView, model);
    }

    /// <summary>"Stuur een nieuwe code" on the code form.</summary>
    [HttpPost("login/nieuwe-code")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ResendLoginCode(PortalLoginModel model, CancellationToken ct)
    {
        if (!PortalLoginService.TryNormalizeEmail(model.Email, out string email))
        {
            return RedirectToAction(nameof(Login), new { returnUrl = model.ReturnUrl });
        }

        TempData[LoginNoticeKey] = await _login.RequestCodeAsync(email, ClientKey(), ct) == LoginCodeRequestResult.Throttled
            ? "Je hebt kort geleden al een code aangevraagd. Gebruik de code uit de laatste e-mail, of probeer het later opnieuw."
            : "Als dit adres bij ons bekend is, hebben we een nieuwe code gestuurd. Alleen de nieuwste code werkt.";
        TempData[LoginEmailKey] = email;
        return RedirectToAction(nameof(LoginCode), new { returnUrl = model.ReturnUrl });
    }

    [HttpPost("logout")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await _signInManager.SignOutAsync();
        return Redirect("/");
    }

    // ---- Pages ------------------------------------------------------------

    [HttpGet("")]
    public async Task<IActionResult> Dashboard()
    {
        PortalUser? user = await GetPortalUserAsync();
        if (user is null)
        {
            return RedirectToLogin();
        }

        ViewData["PortalUser"] = user;
        ViewData["IsDemo"] = _boekhouden.IsDemo;
        try
        {
            ViewData["Outstanding"] = await _boekhouden.GetOutstandingInvoicesAsync(user.RelationId);
            ViewData["Invoices"] = (await _boekhouden.GetInvoicesAsync(user.RelationId)).Take(5).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "e-Boekhouden unreachable for dashboard of relation {RelationId}", user.RelationId);
            ViewData["BoekhoudenError"] = true;
        }
        ViewData["Offertes"] = _siteContent.GetOffertes(user.RelationCode);
        return View("~/Views/Portal/Dashboard.cshtml");
    }

    [HttpGet("facturen")]
    public async Task<IActionResult> Invoices()
    {
        PortalUser? user = await GetPortalUserAsync();
        if (user is null)
        {
            return RedirectToLogin();
        }

        ViewData["PortalUser"] = user;
        ViewData["IsDemo"] = _boekhouden.IsDemo;
        try
        {
            ViewData["Invoices"] = await _boekhouden.GetInvoicesAsync(user.RelationId);
            ViewData["Outstanding"] = await _boekhouden.GetOutstandingInvoicesAsync(user.RelationId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "e-Boekhouden unreachable for invoices of relation {RelationId}", user.RelationId);
            ViewData["BoekhoudenError"] = true;
        }
        return View("~/Views/Portal/Invoices.cshtml");
    }

    [HttpGet("offertes")]
    public async Task<IActionResult> Quotes()
    {
        PortalUser? user = await GetPortalUserAsync();
        if (user is null)
        {
            return RedirectToLogin();
        }

        ViewData["PortalUser"] = user;
        ViewData["Offertes"] = _siteContent.GetOffertes(user.RelationCode);
        return View("~/Views/Portal/Quotes.cshtml");
    }

    [HttpGet("profiel")]
    public async Task<IActionResult> Profile()
    {
        PortalUser? user = await GetPortalUserAsync();
        if (user is null)
        {
            return RedirectToLogin();
        }

        ViewData["PortalUser"] = user;
        ViewData["IsDemo"] = _boekhouden.IsDemo;
        try
        {
            EboekRelation? relation = await _boekhouden.GetRelationAsync(user.RelationId);
            if (relation is not null)
            {
                return View("~/Views/Portal/Profile.cshtml", new PortalProfileModel
                {
                    Name = relation.Name,
                    Contact = relation.Contact,
                    Address = relation.Address,
                    PostalCode = relation.PostalCode,
                    City = relation.City,
                    Country = relation.Country,
                    PhoneNumber = relation.PhoneNumber,
                    EmailAddress = relation.EmailAddress,
                    Website = relation.Website,
                });
            }
            ViewData["RelationMissing"] = true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "e-Boekhouden unreachable for profile of relation {RelationId}", user.RelationId);
            ViewData["BoekhoudenError"] = true;
        }
        return View("~/Views/Portal/Profile.cshtml", new PortalProfileModel { Name = user.CompanyName });
    }

    [HttpPost("profiel")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Profile(PortalProfileModel model)
    {
        PortalUser? user = await GetPortalUserAsync();
        if (user is null)
        {
            return RedirectToLogin();
        }

        ViewData["PortalUser"] = user;
        ViewData["IsDemo"] = _boekhouden.IsDemo;

        if (string.IsNullOrWhiteSpace(model.Name))
        {
            ModelState.AddModelError(nameof(model.Name), "Naam is verplicht.");
            return View("~/Views/Portal/Profile.cshtml", model);
        }

        try
        {
            await _boekhouden.UpdateRelationAsync(user.RelationId, new EboekRelationUpdate
            {
                Name = model.Name.Trim(),
                Contact = model.Contact?.Trim(),
                Address = model.Address?.Trim(),
                PostalCode = model.PostalCode?.Trim(),
                City = model.City?.Trim(),
                Country = model.Country?.Trim(),
                PhoneNumber = model.PhoneNumber?.Trim(),
                EmailAddress = model.EmailAddress?.Trim(),
                Website = model.Website?.Trim(),
            });
            TempData["ProfileSaved"] = true;
            return RedirectToAction(nameof(Profile));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Profile update failed for relation {RelationId}", user.RelationId);
            ModelState.AddModelError(string.Empty, "Opslaan is niet gelukt. Probeer het later opnieuw of neem contact met ons op.");
            return View("~/Views/Portal/Profile.cshtml", model);
        }
    }

    // ---- Helpers ----------------------------------------------------------

    private string? ClientKey() => PortalLoginService.ClientKey(HttpContext.Connection.RemoteIpAddress);

    private IActionResult RedirectToLogin()
        => RedirectToAction(nameof(Login), new { returnUrl = Request.Path.Value });

    private async Task<PortalUser?> GetPortalUserAsync()
    {
        MemberIdentityUser? identity = await _memberManager.GetCurrentMemberAsync();
        if (identity is null)
        {
            return null;
        }

        var member = _memberService.GetById(identity.Key);
        if (member is null || member.ContentType.Alias != SiteAliases.MemberType)
        {
            return null;
        }

        long relationId = member.GetValue<int>("relationId");
        string relationCode = member.GetValue<string>("relationCode") ?? string.Empty;
        string company = member.GetValue<string>("companyName") ?? member.Name ?? identity.Email ?? "Klant";
        return new PortalUser(member.Name ?? company, identity.Email ?? string.Empty, relationId, relationCode, company);
    }
}
