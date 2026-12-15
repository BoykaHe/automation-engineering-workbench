using System;
using System.Collections.Generic;
using System.Security;

namespace TiaMcp.Adapters.Contracts;

public static partial class EngineeringCredentialRules
{
    public const string PasswordPolicyRefusal =
        "The password was refused by the configured password policy; nothing changed. Read ManagePasswordPolicy before choosing another password.";

    public static void ValidateDrivePassword(string action, string password)
    {
        if (action is "activateEncryption" or "deactivateEncryption")
        {
            if (string.IsNullOrEmpty(password))
                throw ArgumentRefusal.WithParameter(action + " needs password (the DDE password; never logged).", nameof(password));
        }
        else if (!string.IsNullOrEmpty(password))
            throw ArgumentRefusal.WithParameter("password applies to activateEncryption / deactivateEncryption only.", nameof(password));
    }

    public static void ValidateTeamcenterPassword(string action, string password)
    {
        if (action == "connect")
        {
            if (string.IsNullOrEmpty(password))
                throw ArgumentRefusal.WithParameter(
                    "password is required for connect (official: TeamcenterConnectionProvider.Connect takes a SecureString; it "
                    + "is never logged).", nameof(password));
        }
        else if (!string.IsNullOrEmpty(password))
            throw ArgumentRefusal.WithParameter(
                action == "connectSso" ? "password applies to connect only." : "password applies to connect / connectSso only.",
                nameof(password));
    }

    public static void ValidateCfcPassword(string action, string currentPassword)
    {
        if (action is "change" or "remove")
        {
            if (string.IsNullOrEmpty(currentPassword))
                throw ArgumentRefusal.WithParameter(
                    "currentPassword is required for " + action + " (official: SecureString; never logged).", nameof(currentPassword));
        }
        else if (!string.IsNullOrEmpty(currentPassword))
            throw ArgumentRefusal.WithParameter("currentPassword applies to change / remove only.", nameof(currentPassword));
    }

    public static void ValidateBlockWritePassword(string action, string password)
    {
        if (action == "read")
        {
            if (!string.IsNullOrEmpty(password)) throw ArgumentRefusal.WithParameter("read takes no password.", nameof(password));
        }
        else if (string.IsNullOrEmpty(password))
            throw ArgumentRefusal.WithParameter(action + " requires the current password (define: the password to set).", nameof(password));
    }

    public static void ValidateBlockWriteNewPassword(string action, string newPassword)
    {
        if (action == "change")
        {
            if (string.IsNullOrEmpty(newPassword))
                throw ArgumentRefusal.WithParameter("change requires newPassword; use remove to drop the password entirely.", nameof(newPassword));
        }
        else if (!string.IsNullOrEmpty(newPassword))
            throw ArgumentRefusal.WithParameter(action == "read" ? "read takes no password." : "newPassword applies to change only.", nameof(newPassword));
    }

    public static void ValidateCertificatePassword(string action, string password)
    {
        if (!string.IsNullOrEmpty(password) && action != "import")
            throw ArgumentRefusal.WithParameter(
                "password applies to action=import only (CertificateComposition.Import(file, SecureString)); it is never echoed.",
                nameof(password));
    }

    public static void ValidateHardwareUtilityPassword(string action, string password)
    {
        if (!string.IsNullOrEmpty(password) && action != "exportCardReaderPsc")
            throw ArgumentRefusal.WithParameter("password applies to exportCardReaderPsc only (encrypted PSC, CPU V40.0+; never echoed).", nameof(password));
    }

    public static bool ProjectUserNeedsPassword(string action) => action is "createUser" or "setUserPassword";

    public static void ValidateProjectUserPassword(string action, string password)
    {
        if (ProjectUserNeedsPassword(action))
        {
            if (string.IsNullOrEmpty(password))
                throw ArgumentRefusal.WithParameter("password required for " + action + "; it is passed to the API as SecureString and never logged.",
                    nameof(password));
        }
        else if (!string.IsNullOrEmpty(password)) throw ArgumentRefusal.WithParameter("password is not accepted for " + action + ".", nameof(password));
    }

    public static void ValidateUmcCredentialAction(string action, string parameter)
    {
        if (action is not ("importFromServer" or "checkConsistency" or "synchronize"))
            throw ArgumentRefusal.WithParameter("serverUserName/serverPassword apply to importFromServer, checkConsistency and synchronize only (UMC server "
                + "authentication).", parameter);
    }

    // Only wrap one password setter, before any other mutation in the operation.
    public static bool TrySetPassword(Action setter, IDictionary<string, object?> meta)
    {
        meta["mayHaveChanged"] = true;
        try { setter(); return true; }
        catch (Exception error) when (PasswordPolicyViolation(error))
        {
            meta["mayHaveChanged"] = false;
            meta["operationSuccess"] = false;
            meta["apiCallSuccess"] = false;
            meta["status"] = "PreconditionFailed";
            meta["precondition"] = "password-policy";
            meta["refusal"] = PasswordPolicyRefusal;
            return false;
        }
    }

    // Preserve the typed admission exception before unwrapping its native cause.
    public static bool TryRecordRefusal(Exception error, IDictionary<string, object?> meta)
    {
        if (!meta.TryGetValue("mayHaveChanged", out var changed) || changed is not false) return false;
        for (Exception? cause = error; cause != null; cause = cause.InnerException)
            if (cause is AdapterPreconditionException refusal)
            {
                meta["mayHaveChanged"] = false;
                meta["operationSuccess"] = false;
                meta["apiCallSuccess"] = false;
                meta["status"] = "PreconditionFailed";
                meta["precondition"] = refusal.Condition ?? refusal.ParamName ?? BeforeOperationFailure.Condition;
                meta["refusal"] = refusal.Message;
                return true;
            }
        return false;
    }

    private static bool PasswordPolicyViolation(Exception error)
    {
        for (Exception? current = error; current != null; current = current.InnerException)
            if (current.GetType().FullName == "Siemens.Engineering.EngineeringPasswordPolicyViolationException") return true;
        return false;
    }

    // Serialize event callbacks with disposal: even a late callback never uses a disposed password.
    public sealed class AuthenticationScope : IDisposable
    {
        private readonly object gate = new object();
        private SecureString? password;
        public AuthenticationScope(string value) => password = ToSecureString(value);
        public void Use(Action<SecureString> callback)
        {
            lock (gate)
            {
                if (password == null) throw new InvalidOperationException("The UMC authentication operation has ended.");
                callback(password);
            }
        }
        public void Dispose()
        {
            lock (gate) { password?.Dispose(); password = null; }
        }
    }

    public static SecureString ToSecureString(string password)
    {
        var secure = new SecureString();
        foreach (char character in password) secure.AppendChar(character);
        secure.MakeReadOnly();
        return secure;
    }
}
