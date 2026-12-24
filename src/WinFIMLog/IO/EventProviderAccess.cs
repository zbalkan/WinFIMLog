using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace WinFIMLog.IO
{
    /// <summary>Restricts who may register the event provider, and so who can write its events.</summary>
    /// <remarks>
    /// Without this, any process may register the provider and write events that look like findings.
    /// An administrator can still remove the restriction deliberately.
    /// </remarks>
    internal static unsafe partial class EventProviderAccess
    {
        private const uint AllAccess = 0x001F0FFF;
        private const uint EnableProvider = 0x0080;
        private const uint Query = 0x0001 | 0x00020000;

        private const uint FileNotFound = 2;
        private const uint AddDacl = 2;
        private const uint SetDacl = 0;

        /// <summary>Allows only SYSTEM, which runs the service, to register the provider.</summary>
        internal static void Restrict()
        {
            Apply(SetDacl, WellKnownSidType.LocalSystemSid, AllAccess);
            // The Event Log service runs as LocalService and enables the provider for the channel.
            Apply(AddDacl, WellKnownSidType.LocalServiceSid, EnableProvider | Query);
            Apply(AddDacl, WellKnownSidType.BuiltinAdministratorsSid, EnableProvider | Query);
        }

        internal static void Remove()
        {
            var error = EventAccessRemove(in WindowsEventProviderChannel.ProviderId);
            if (error is not 0 and not FileNotFound)
            {
                throw new Win32Exception((int)error);
            }
        }

        private static void Apply(uint operation, WellKnownSidType account, uint rights)
        {
            var identifier = new SecurityIdentifier(account, null);
            var sid = new byte[identifier.BinaryLength];
            identifier.GetBinaryForm(sid, 0);
            fixed (byte* pointer = sid)
            {
                var error = EventAccessControl(in WindowsEventProviderChannel.ProviderId, operation, pointer, rights, 1);
                if (error != 0)
                {
                    throw new Win32Exception((int)error);
                }
            }
        }

        [LibraryImport("advapi32.dll")]
        private static partial uint EventAccessControl(in Guid guid, uint operation, byte* sid, uint rights, byte allow);

        [LibraryImport("advapi32.dll")]
        private static partial uint EventAccessRemove(in Guid guid);
    }
}
