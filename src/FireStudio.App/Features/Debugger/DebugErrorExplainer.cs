using FireStudio.Bridge;

namespace FireStudio.App.Features.Debugger;

// Translates common Firebird GDS error codes seen during debugging into actionable explanations (plan section 7.10).
public static class DebugErrorExplainer
{
    public const long Deadlock = 335544336;
    public const long LockConflict = 335544345;
    public const long NoPrivilege = 335544352;
    public const long UpdateConflict = 335544451;
    public const long ConfigStatementTimeout = 335545127;
    public const long AttachmentStatementTimeout = 335545128;
    public const long RequestStatementTimeout = 335545129;

    public static string? Explain(CoreException? error)
    {
        if (error is null)
            return null;
        if (error.HasCode(ConfigStatementTimeout) || error.HasCode(AttachmentStatementTimeout) || error.HasCode(RequestStatementTimeout))
            return "Statement timeout expired. A timeout configured in firebird.conf cannot be raised by the client.";
        if (error.HasCode(NoPrivilege))
            return "Insufficient privileges. The debugged EXECUTE BLOCK runs with the caller's privileges rather than the routine's own grants or SQL SECURITY DEFINER.";
        if (error.HasCode(UpdateConflict) || error.HasCode(Deadlock) || error.HasCode(LockConflict))
            return "Lock conflict (NOWAIT). Try setting a lock wait timeout in the launch dialog or Preferences.";
        return null;
    }
}
