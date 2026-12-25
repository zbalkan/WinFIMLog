using System.ComponentModel;
using System.Runtime.InteropServices;
using WinFIMLog.Health;

namespace WinFIMLog.Utils
{
    /// <summary>Reads the current time zone from Windows.</summary>
    /// <remarks>
    /// .NET keeps the zone from its first use. Clearing that copy would change the result of conversions
    /// that other threads are just making.
    /// </remarks>
    internal static unsafe partial class WindowsTimeZone
    {
        private const uint Daylight = 2;
        private const uint Invalid = 0xFFFFFFFF;

        /// <exception cref="Win32Exception">Windows cannot tell the time zone.</exception>
        internal static TimeZoneState Read()
        {
            Information zone;
            var period = GetDynamicTimeZoneInformation(&zone);
            if (period == Invalid)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }

            // Windows counts in the other direction: UTC = local time + bias.
            var bias = zone.Bias + (period == Daylight ? zone.DaylightBias : zone.StandardBias);
            return new TimeZoneState(new string(zone.KeyName), -bias);
        }

        [LibraryImport("kernel32", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static partial uint GetDynamicTimeZoneInformation(Information* information);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Information
        {
            internal int Bias;
            internal fixed char StandardName[32];
            internal fixed ushort StandardDate[8];
            internal int StandardBias;
            internal fixed char DaylightName[32];
            internal fixed ushort DaylightDate[8];
            internal int DaylightBias;
            internal fixed char KeyName[128];
            internal byte DynamicDaylightTimeDisabled;
        }
    }
}
