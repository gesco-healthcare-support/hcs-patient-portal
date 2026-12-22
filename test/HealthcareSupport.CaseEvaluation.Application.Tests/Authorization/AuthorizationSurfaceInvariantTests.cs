using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Shouldly;
using Xunit;

namespace HealthcareSupport.CaseEvaluation.Authorization;

/// <summary>
/// #707 layer 2 -- the structural invariant.
///
/// Layer 1 (<see cref="AuthorizationSurfaceSnapshotTests"/>) compares the surface against
/// an approved file, and a snapshot can always be regenerated carelessly to make a build
/// go green. This layer refuses the SHAPE regardless of what the snapshot says, so a
/// thoughtless regeneration still fails:
///
///   1. Every public app-service method must DECLARE something -- a permission, a bare
///      [Authorize], or an explicit [AllowAnonymous]. A method carrying none of the three
///      is not "public by design", it is a method nobody decided about.
///   2. Every [AllowAnonymous] must appear on the allow-list below WITH A REASON. That is
///      the list that actually matters: these are the endpoints reachable with no
///      credential at all.
///   3. The allow-list may not carry stale entries, so it cannot quietly stop covering a
///      method that was renamed.
/// </summary>
public sealed class AuthorizationSurfaceInvariantTests
{
    /// <summary>
    /// Every deliberately anonymous app-service method, and why it is allowed to be.
    ///
    /// Each reason below was read off the implementation, not assumed from the name. The
    /// recurring shape is that the caller has no session yet but does hold a
    /// single-purpose secret (a consent token, a verification code, a one-time download
    /// token) that the method itself validates.
    ///
    /// Adding an entry here is a security decision. It belongs in a PR that says so.
    /// </summary>
    private static readonly Dictionary<string, string> AnonymousAllowList = new(StringComparer.Ordinal)
    {
        // Public consent links mailed to an external party, who has no portal account.
        // Both resolve the raw token through ChangeRequestConsentManager first; an
        // unresolvable token yields nothing.
        ["HealthcareSupport.CaseEvaluation.AppointmentChangeRequests.PublicChangeRequestConsentAppService.GetConsentInfoAsync(String)"]
            = "public consent link; ResolveByRawTokenAsync validates the token",
        ["HealthcareSupport.CaseEvaluation.AppointmentChangeRequests.PublicChangeRequestConsentAppService.SubmitDecisionAsync(String, SubmitChangeRequestConsentDto)"]
            = "public consent link; ResolveByRawTokenAsync validates the token",

        // Anonymous document upload, gated on a per-document verification code plus
        // appointment state (DocumentUploadGate.EnsureVerificationCodeMatches and
        // EnsureAppointmentApprovedAndNotPastDueDate).
        ["HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocumentsAppService.UploadByVerificationCodeAsync(Guid, Guid, String, String, Int64, Stream)"]
            = "upload-by-code; DocumentUploadGate validates code and appointment state",

        // Chunked upload from the emailed link (release 2). The same authorization as the single-request
        // upload-by-code above: the document's verification code, re-checked on EVERY call, plus appointment
        // state. A session id alone is never enough: another document's code gets the refusal an unknown id gets.
        ["HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocumentsAppService.CreateUploadSessionByVerificationCodeAsync(Guid, Guid, String, AppointmentDocumentUploadSessionCreateDto)"]
            = "upload-by-code session; DocumentUploadGate validates code and appointment state; per-code and per-address session limits",
        ["HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocumentsAppService.UploadChunkByVerificationCodeAsync(Guid, Guid, Guid, Int32, Stream, Nullable<Int64>)"]
            = "upload-by-code chunk; the code and the session's owning document are re-checked on every call",
        ["HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocumentsAppService.GetUploadSessionByVerificationCodeAsync(Guid, Guid, Guid)"]
            = "upload-by-code status; the code and the session's owning document are re-checked",
        ["HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocumentsAppService.CompleteUploadSessionByVerificationCodeAsync(Guid, Guid, Guid)"]
            = "upload-by-code complete; the code, the session's owning document and the upload gate are re-checked",
        ["HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocumentsAppService.AbortUploadSessionByVerificationCodeAsync(Guid, Guid, Guid)"]
            = "upload-by-code abort; the code and the session's owning document are re-checked",

        // The one-time download link a browser follows with no credentials (PR-3). The ticket in the path
        // is a 60 second bearer token: 32 random bytes, single use, stamped with the office and document and
        // re-checked at redeem (user still active, document still cleared). It cannot be bound to a user,
        // because a link carries none. Every refusal is the same bare 404.
        ["HealthcareSupport.CaseEvaluation.AppointmentDocuments.DocumentDownloadAppService.RedeemAsync(String)"]
            = "one-time download link; the ticket is a single-use 60 second bearer token, re-checked at redeem",

        // Rendered on the sign-in page, before anyone can possibly be authenticated.
        ["HealthcareSupport.CaseEvaluation.Branding.BrandingAppService.DownloadLogoAsync()"]
            = "login-page branding, read before sign-in",
        ["HealthcareSupport.CaseEvaluation.Branding.BrandingAppService.GetBrandingAsync()"]
            = "login-page branding, read before sign-in",

        // Account recovery: by definition the caller cannot authenticate yet.
        ["HealthcareSupport.CaseEvaluation.ExternalAccount.ExternalAccountAppService.ResendEmailVerificationAsync(ResendEmailVerificationInput)"]
            = "pre-authentication account recovery",
        ["HealthcareSupport.CaseEvaluation.ExternalAccount.ExternalAccountAppService.ResetPasswordAsync(ResetPasswordInput)"]
            = "pre-authentication account recovery",
        ["HealthcareSupport.CaseEvaluation.ExternalAccount.ExternalAccountAppService.SendPasswordResetCodeAsync(SendPasswordResetCodeInput)"]
            = "pre-authentication account recovery",

        // Tenant resolution on the sign-in / sign-up screens, before a session exists.
        ["HealthcareSupport.CaseEvaluation.ExternalSignups.ExternalSignupAppService.ResolveTenantByNameAsync(String)"]
            = "office resolution before sign-in",

        // Self-registration and invite acceptance, both pre-account by definition.
        ["HealthcareSupport.CaseEvaluation.ExternalSignups.ExternalSignupAppService.RegisterAsync(ExternalUserSignUpDto)"]
            = "external self-registration",
        ["HealthcareSupport.CaseEvaluation.ExternalSignups.ExternalSignupAppService.ValidateInviteAsync(String)"]
            = "invite-token validation before an account exists",

        // ABP's standard Excel-download shape: a browser download cannot carry the
        // Authorization header, so the endpoint is anonymous and validates a one-time
        // DownloadToken from the cache, throwing AbpAuthorizationException otherwise.
        ["HealthcareSupport.CaseEvaluation.WcabOffices.WcabOfficesAppService.GetListAsExcelFileAsync(WcabOfficeExcelDownloadDto)"]
            = "ABP download-token pattern; the method validates input.DownloadToken",
    };

    /// <summary>
    /// A method with no [Authorize], no bare [Authorize] and no [AllowAnonymous] at either
    /// level. Currently empty, and it should stay that way: a genuine exception belongs
    /// here with a reason, never by loosening the assertion below.
    /// </summary>
    private static readonly HashSet<string> UnauthorizedAllowList = new(StringComparer.Ordinal);

    [Fact]
    public void Every_public_app_service_method_declares_some_authorization()
    {
        var offenders = Surface()
            .Where(m => AuthorizationSurface.HasNoDeclaredAuthorization(m.Method))
            .Select(m => m.Key)
            .Where(key => !UnauthorizedAllowList.Contains(key))
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();

        offenders.ShouldBeEmpty(
            "These public application-service methods declare no authorization at all -- " +
            "not a permission, not a bare [Authorize], not even an explicit " +
            "[AllowAnonymous]. Decide which they are and say so in the attribute. If one " +
            "genuinely must be unauthorized, add it to UnauthorizedAllowList with a " +
            "reason rather than relaxing this test:\n  " +
            string.Join("\n  ", offenders));
    }

    [Fact]
    public void Every_anonymous_method_is_on_the_justified_allow_list()
    {
        var unjustified = Surface()
            .Where(m => AuthorizationSurface.MethodAuthorization(m.Method) == AuthorizationSurface.Anonymous
                     || AuthorizationSurface.ClassAuthorization(m.Method.DeclaringType!) == AuthorizationSurface.Anonymous)
            .Select(m => m.Key)
            .Where(key => !AnonymousAllowList.ContainsKey(key))
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();

        unjustified.ShouldBeEmpty(
            "These methods are reachable with no credential at all and are not on the " +
            "reviewed allow-list. Adding [AllowAnonymous] is a security decision; record " +
            "why in AnonymousAllowList in the same pull request:\n  " +
            string.Join("\n  ", unjustified));
    }

    /// <summary>
    /// Without this, renaming an anonymous method leaves its allow-list entry behind
    /// covering nothing, and the rename itself shows up as a NEW unjustified anonymous
    /// method -- two confusing failures instead of one clear one. It also stops the list
    /// growing into a graveyard nobody trusts.
    /// </summary>
    [Fact]
    public void Allow_list_carries_no_stale_entries()
    {
        var anonymous = Surface()
            .Where(m => AuthorizationSurface.MethodAuthorization(m.Method) == AuthorizationSurface.Anonymous
                     || AuthorizationSurface.ClassAuthorization(m.Method.DeclaringType!) == AuthorizationSurface.Anonymous)
            .Select(m => m.Key)
            .ToHashSet(StringComparer.Ordinal);

        var stale = AnonymousAllowList.Keys
            .Where(key => !anonymous.Contains(key))
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();

        stale.ShouldBeEmpty(
            "These allow-list entries no longer match any anonymous method. If the method " +
            "was renamed, update the key; if [AllowAnonymous] was removed (good), delete " +
            "the entry:\n  " + string.Join("\n  ", stale));
    }

    /// <summary>
    /// Guards the guards. If the reflection filter ever stopped matching app services,
    /// every test above would pass over an empty sequence and report nothing wrong --
    /// the same shape as a lint job reporting "0 file(s), 0 error(s)" while looking green.
    /// </summary>
    [Fact]
    public void Invariants_are_evaluated_against_a_non_trivial_surface()
    {
        Surface().Count.ShouldBeGreaterThan(200,
            "the app-service surface is known to be in the hundreds of methods; a much " +
            "smaller number means these invariants are checking almost nothing.");
    }

    // Concrete List rather than IReadOnlyList: this is a private helper whose only
    // callers are the facts above, so the interface buys nothing and CA1859 flags the
    // indirection.
    private static List<(string Key, MethodInfo Method)> Surface()
    {
        var assembly = typeof(CaseEvaluationApplicationModule).Assembly;

        return AuthorizationSurface.Services(assembly)
            .SelectMany(service => AuthorizationSurface.Methods(service)
                .Select(method => (
                    Key: service.FullName + "." + AuthorizationSurface.Signature(method),
                    Method: method)))
            .ToList();
    }
}
