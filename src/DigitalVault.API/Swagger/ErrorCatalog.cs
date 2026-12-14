namespace DigitalVault.API.Swagger;

/// <summary>
/// OpenAPI-only metadata of the endpoints whose answers differ from the defaults (a success status other than 200,
/// and the business error <c>code</c>s the services can throw). Keyed by "Controller.Action". The common errors
/// (401/403/404/429/400 validation) are derived from the endpoint itself by <see cref="ApiDocsOperationFilter"/>.
/// </summary>
public static class ErrorCatalog
{
    private static EndpointDoc Doc(int success, params string[] errors) => new(success, Parse(errors));

    private static EndpointDoc Errors(params string[] errors) => new(200, Parse(errors));

    /// <summary>"409 CODE_A CODE_B" means: HTTP 409 with code CODE_A or CODE_B.</summary>
    private static IReadOnlyDictionary<int, string[]> Parse(string[] errors)
        => errors.Select(e => e.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .ToDictionary(p => int.Parse(p[0], System.Globalization.CultureInfo.InvariantCulture), p => p[1..]);

    private const string Editable = "VAULT_NOT_EDITABLE HANDOVER_IN_PROGRESS";
    private const string Beneficiary = "BENEFICIARY_NOT_ELIGIBLE CANNOT_ALLOCATE_TO_SELF ALLOCATION_EXCEEDS_100";

    public static IReadOnlyDictionary<string, EndpointDoc> Endpoints { get; } = new Dictionary<string, EndpointDoc>
    {
        // ---- auth
        ["Auth.Register"] = Doc(201, "409 EMAIL_ALREADY_EXISTS DUPLICATE_DATA"),
        ["Auth.VerifyEmail"] = Doc(204, "400 INVALID_OTP"),
        ["Auth.ResendVerification"] = Doc(204),
        ["Auth.Login"] = Errors("401 INVALID_CREDENTIALS ACCOUNT_LOCKED_OUT EMAIL_NOT_VERIFIED ACCOUNT_DISABLED"),
        ["Auth.VerifyTwoFactor"] = Errors("401 INVALID_TWO_FACTOR_CODE ACCOUNT_LOCKED_OUT"),
        ["Auth.ResendTwoFactor"] = Doc(204),
        ["Auth.Google"] = Errors("401 INVALID_GOOGLE_TOKEN ACCOUNT_DISABLED EMAIL_NOT_VERIFIED",
            "409 GOOGLE_ACCOUNT_MISMATCH", "503 GOOGLE_LOGIN_NOT_CONFIGURED GOOGLE_UNAVAILABLE"),
        ["Auth.Refresh"] = Errors("401 INVALID_REFRESH_TOKEN REFRESH_TOKEN_REUSED"),
        ["Auth.Logout"] = Doc(204),
        ["Auth.ForgotPassword"] = Doc(204),
        ["Auth.ResetPassword"] = Doc(204, "400 INVALID_OTP"),

        // ---- me
        ["Me.ChangePassword"] = Errors("400 INVALID_PASSWORD PASSWORD_UNCHANGED", "403 ACCOUNT_LOCKED_OUT", "409 PASSWORD_NOT_SET"),
        ["Me.RequestSetPasswordCode"] = Doc(204, "409 PASSWORD_ALREADY_SET"),
        ["Me.SetPassword"] = Errors("400 INVALID_OTP", "409 PASSWORD_ALREADY_SET"),
        ["Me.SetupTotp"] = Errors("400 INVALID_PASSWORD", "403 ACCOUNT_LOCKED_OUT", "409 TWO_FACTOR_ALREADY_ENABLED"),
        ["Me.EnableTotp"] = Errors("400 TOTP_SETUP_REQUIRED INVALID_TWO_FACTOR_CODE", "409 TWO_FACTOR_ALREADY_ENABLED"),
        ["Me.SetupEmail"] = Doc(204, "409 TWO_FACTOR_ALREADY_ENABLED"),
        ["Me.EnableEmail"] = Errors("400 INVALID_TWO_FACTOR_CODE", "409 TWO_FACTOR_ALREADY_ENABLED"),
        ["Me.RequestDisableCode"] = Doc(204, "409 TWO_FACTOR_NOT_ENABLED TWO_FACTOR_NOT_EMAIL"),
        ["Me.DisableTwoFactor"] = Errors("400 INVALID_PASSWORD INVALID_TWO_FACTOR_CODE", "403 ACCOUNT_LOCKED_OUT", "409 TWO_FACTOR_NOT_ENABLED"),
        ["Me.RevokeSession"] = Doc(204),

        // ---- owner
        ["Owner.ConfirmProofOfLife"] = Errors("409 HANDOVER_IN_PROGRESS"),

        // ---- beneficiary
        ["Beneficiary.VerifyStepUp"] = Errors("400 INVALID_OTP"),
        ["Beneficiary.Inheritances"] = Errors("403 STEP_UP_REQUIRED"),
        ["Beneficiary.Inheritance"] = Errors("403 STEP_UP_REQUIRED"),
        ["Beneficiary.InheritanceDocuments"] = Errors("403 STEP_UP_REQUIRED"),
        ["Beneficiary.DownloadInheritanceDocument"] = new(200, new Dictionary<int, string[]> { [403] = ["STEP_UP_REQUIRED"] }, IsFile: true),

        // ---- notifications
        ["Notifications.MarkRead"] = Doc(204),
        ["Notifications.MarkAllRead"] = Doc(204),

        // ---- vaults
        ["Vaults.Create"] = Doc(201, "422 PLAN_VAULT_LIMIT_REACHED"),
        ["Vaults.Update"] = Errors($"409 CONCURRENCY_CONFLICT {Editable}"),
        ["Vaults.UpdateHandoverInstructions"] = Errors($"409 CONCURRENCY_CONFLICT {Editable}"),
        ["Vaults.Delete"] = Doc(204, $"409 CONCURRENCY_CONFLICT {Editable}"),

        // ---- assets
        ["Assets.Create"] = Doc(201, $"409 DUPLICATE_BENEFICIARY {Editable}", $"422 {Beneficiary}"),
        ["Assets.Update"] = Errors($"409 CONCURRENCY_CONFLICT {Editable}"),
        ["Assets.UpdateHandoverInstructions"] = Errors($"409 CONCURRENCY_CONFLICT {Editable}"),
        ["Assets.Delete"] = Doc(204, $"409 {Editable}"),
        ["Assets.CreateAllocation"] = Doc(201, $"409 DUPLICATE_BENEFICIARY {Editable}", $"422 {Beneficiary}"),

        // ---- allocations
        ["Allocations.Update"] = Errors($"409 CONCURRENCY_CONFLICT {Editable}", "422 ALLOCATION_EXCEEDS_100"),
        ["Allocations.Revoke"] = Doc(204, $"409 {Editable}"),
        ["Allocations.RemoveBeneficiary"] = Doc(204, $"409 {Editable}"),
        ["Allocations.CreateForVault"] = Doc(201, $"409 DUPLICATE_BENEFICIARY {Editable}", $"422 VAULT_HAS_NO_ASSETS {Beneficiary}"),

        // ---- documents
        ["Documents.Upload"] = Doc(201, $"409 {Editable}", "413 PAYLOAD_TOO_LARGE", "415 UNSUPPORTED_FILE_TYPE",
            "422 DOCUMENT_LIMIT_REACHED PLAN_STORAGE_LIMIT_REACHED"),
        ["Documents.Download"] = new(200, new Dictionary<int, string[]>(), IsFile: true),
        ["Documents.Delete"] = Doc(204, $"409 {Editable}"),

        // ---- subscription & payments
        ["Payments.CreateVnPay"] = Errors("404 NOT_FOUND", "422 PLAN_NOT_PURCHASABLE", "503 PAYMENT_NOT_CONFIGURED"),
        ["Payments.VnPayReturn"] = Errors("400 INVALID_PAYMENT_SIGNATURE INVALID_PAYMENT_AMOUNT", "404 NOT_FOUND", "503 PAYMENT_NOT_CONFIGURED"),

        // ---- invitations
        ["ExecutorInvitations.Invite"] = Doc(201, "409 VAULT_CLOSED VAULT_INVALID_STATE EXECUTOR_ALREADY_ASSIGNED INVITATION_COOLDOWN", "422 CANNOT_INVITE_SELF INVITATION_DAILY_LIMIT"),
        ["ExecutorInvitations.Revoke"] = Doc(204, "409 INVITATION_INVALID_STATE"),
        ["Invitations.Accept"] = Errors("409 INVITATION_INVALID_STATE INVITATION_EXPIRED VAULT_INVALID_STATE EXECUTOR_ALREADY_ASSIGNED", "422 EXECUTOR_NOT_ELIGIBLE"),
        ["Invitations.Decline"] = Errors("409 INVITATION_INVALID_STATE INVITATION_EXPIRED"),

        // ---- handover & legal
        ["Legal.Approve"] = Errors("409 HANDOVER_INVALID_STATE CONCURRENCY_CONFLICT", "422 EVIDENCE_REQUIRED CANNOT_APPROVE"),
        ["Executor.SubmitCase"] = Errors("409 HANDOVER_INVALID_STATE", "422 EVIDENCE_REQUIRED NO_ELIGIBLE_LEGAL_VERIFIER"),
        ["Executor.ReleaseCase"] = Errors("409 HANDOVER_INVALID_STATE COOLING_OFF_ACTIVE", "422 CANNOT_RELEASE"),
        ["HandoverCases.SendMessage"] = Doc(201, "409 CONVERSATION_READ_ONLY", "413 PAYLOAD_TOO_LARGE", "415 UNSUPPORTED_FILE_TYPE"),

        // ---- admin
        ["Admin.CreateUser"] = Doc(201, "409 EMAIL_ALREADY_EXISTS DUPLICATE_DATA"),
        ["Admin.UpdateUser"] = Errors("409 EMAIL_ALREADY_EXISTS DUPLICATE_DATA"),
        ["Admin.DeleteUser"] = Doc(204, "422 CANNOT_DELETE_SELF"),
        ["Admin.ResetUserPassword"] = Doc(204, "409 USER_NOT_ACTIVE"),
        ["Admin.UpdateRoles"] = Errors("422 CANNOT_REMOVE_OWN_ADMIN_ROLE"),
        ["Admin.LockUser"] = Errors("422 CANNOT_LOCK_SELF"),
        ["Admin.UnlockUser"] = Errors("409 USER_NOT_LOCKED"),
        ["Admin.UpdateProfessionalProfile"] = Errors("422 INVALID_PROFESSIONAL_ROLE"),
        ["Admin.ReassignExecutor"] = Errors("409 HANDOVER_INVALID_STATE", "422 EXECUTOR_NOT_ELIGIBLE NO_ELIGIBLE_EXECUTOR"),
        ["Admin.ReassignVerifier"] = Errors("409 HANDOVER_INVALID_STATE", "422 NO_ELIGIBLE_LEGAL_VERIFIER"),
        ["Admin.CancelCase"] = Errors("409 HANDOVER_INVALID_STATE"),
        ["Admin.ResolveSecurityAlert"] = Errors("409 ALERT_ALREADY_RESOLVED"),
    };
}

/// <param name="Success">The real success status; 204 and 201 replace the default 200 inferred from the action.</param>
/// <param name="Errors">HTTP status to the business error codes of this endpoint (in addition to the common ones).</param>
/// <param name="IsFile">The 200 body is a file (the content type is decided by the server from the stored file).</param>
public sealed record EndpointDoc(int Success, IReadOnlyDictionary<int, string[]> Errors, bool IsFile = false);
