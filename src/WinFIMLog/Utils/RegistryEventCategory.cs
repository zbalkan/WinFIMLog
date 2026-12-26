namespace WinFIMLog.Utils
{
    /// <summary>
    ///     The kernel event types that change the registry
    /// </summary>
    /// <see href="https://github.com/microsoftarchive/bcl/blob/master/Tools/ETW/traceEvent/KernelTraceEventParser.cs" />
    internal enum RegistryEventCategory
    {
        Create = 10,
        Delete = 12,
        SetValue = 14,
        DeleteValue = 15,
        SetInformation = 20
    }
}
