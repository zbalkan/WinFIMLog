using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.Eventing.Reader;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using WinFIMLog.Events;

namespace WinFIMLog.IO
{
    /// <summary>Calls the ETW provider and Event Log reader for the channel defined in WinFIMLog.man.</summary>
    internal sealed unsafe partial class WindowsEventProviderChannel : IEventProviderChannel, IDisposable
    {
        internal const string ChannelName = "DeltaZulu-WinFIMLog-Monitor/Operational";
        internal const string ProviderName = "DeltaZulu-WinFIMLog-Monitor";

        // Assigned by the manifest: channel value 16, and the keyword mc.exe gives the first channel.
        private const byte ChannelValue = 16;
        private const ulong ChannelKeyword = 0x8000000000000000;

        internal static readonly Guid ProviderId = new("6B0C1F3E-6C0F-4F0B-9D0B-6D7E0B6B7A51");

        private readonly Lock registrationLock = new();
        private bool disposed;
        private ulong registration;

        public void Write(ushort eventId, byte version, byte level, IReadOnlyList<string> values)
        {
            var descriptor = new EventDescriptor
            {
                Id = eventId,
                Version = version,
                Channel = ChannelValue,
                Level = level,
                Keyword = ChannelKeyword
            };

            var handle = Registration();
            if (EventEnabled(handle, in descriptor) == 0)
            {
                throw new InvalidOperationException($"The Event Log channel '{ChannelName}' is not recording.");
            }

            // Every template field is a null-terminated string, so the payload is their concatenation.
            var payload = string.Concat(values.Select(value => value + '\0'));
            fixed (char* characters = payload)
            {
                var data = new EventDataDescriptor
                {
                    Pointer = (ulong)characters,
                    Size = checked((uint)(payload.Length * sizeof(char)))
                };
                ThrowOnError(EventWrite(handle, in descriptor, 1, in data));
            }
        }

        public IEnumerable<string> RecordIdsSince(DateTimeOffset time)
        {
            using var reader = new EventLogReader(new EventLogQuery(ChannelName, PathType.LogName)
            {
                ReverseDirection = true
            });
            while (reader.ReadEvent() is { } record)
            {
                using (record)
                {
                    // A clock change can end the search early. The event is then written again, which
                    // consumers must expect. Searching the whole log on every poll would be far slower.
                    if (record.TimeCreated is { } created && created.ToUniversalTime() < time.UtcDateTime)
                    {
                        yield break;
                    }

                    if (EventSchemas.RecordIdIndex < record.Properties.Count &&
                        record.Properties[EventSchemas.RecordIdIndex].Value is string recordId)
                    {
                        yield return recordId;
                    }
                }
            }
        }

        public void Dispose()
        {
            lock (registrationLock)
            {
                disposed = true;
                if (registration != 0)
                {
                    _ = EventUnregister(registration);
                    registration = 0;
                }
            }
        }

        private ulong Registration()
        {
            lock (registrationLock)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (registration == 0)
                {
                    ThrowOnError(EventRegister(in ProviderId, 0, 0, out registration));
                }

                return registration;
            }
        }

        private static void ThrowOnError(uint error)
        {
            if (error != 0)
            {
                throw new Win32Exception((int)error);
            }
        }

        [LibraryImport("advapi32.dll")]
        private static partial byte EventEnabled(ulong registration, in EventDescriptor descriptor);

        [LibraryImport("advapi32.dll")]
        private static partial uint EventRegister(in Guid providerId, nint enableCallback, nint callbackContext, out ulong registration);

        [LibraryImport("advapi32.dll")]
        private static partial uint EventUnregister(ulong registration);

        [LibraryImport("advapi32.dll")]
        private static partial uint EventWrite(ulong registration, in EventDescriptor descriptor, uint dataCount, in EventDataDescriptor data);

        [StructLayout(LayoutKind.Sequential)]
        private struct EventDescriptor
        {
            public ushort Id;
            public byte Version;
            public byte Channel;
            public byte Level;
            public byte Opcode;
            public ushort Task;
            public ulong Keyword;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct EventDataDescriptor
        {
            public ulong Pointer;
            public uint Size;
            public uint Reserved;
        }
    }
}
