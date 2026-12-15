using System;
using System.Globalization;

namespace TiaMcp.PlcWorker
{
    // One fixed stderr line for a crash, read by the host (WorkerClient.ReceiveDiagnostic) for its local log: the innermost
    // exception type and HResult, nothing else. Uses only mscorlib, so it still works when a worker assembly cannot be loaded.
    internal static class WorkerFatalReport
    {
        internal static void Register() => AppDomain.CurrentDomain.UnhandledException += (_, error) =>
        {
            if (error.IsTerminating && error.ExceptionObject is Exception failure) Console.Error.WriteLine(Line(failure));
        };

        internal static string Line(Exception failure)
        {
            var cause = failure.GetBaseException();
            return "PLC_WORKER_UNHANDLED type=" + cause.GetType().Name + " hresult=0x" + cause.HResult.ToString("X8", CultureInfo.InvariantCulture);
        }
    }
}
