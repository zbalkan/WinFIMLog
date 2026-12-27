using System;
using Microsoft.Diagnostics.Tracing.Parsers.Kernel;
using Microsoft.Win32;
using NUlid;
using WinFIMLog.Events;
using WinFIMLog.IO.Security;
using WinFIMLog.Jobs;
using WinFIMLog.Utils;

namespace WinFIMLog.FIM
{
    public partial class RegistryChange : Change
    {
        private const string EndUnknown = "ValueDataEndUnknown";

        internal RegistryChange()
        { }

        /// <param name="written">What the call wrote, or null when that is unknown or nothing was written.</param>
        internal RegistryChange(RegistryTraceData data, string fullName, RegistryValueWrite? written,
            ProcessTracker processes, EventTime time)
        {
            Id = Ulid.NewUlid().ToString();
            EventName = data.OpcodeName;
            IsValueWrite = (int)data.Opcode == (int)RegistryEventCategory.SetValue;
            ProcessID = data.ProcessID;
            ValueName = data.ValueName ?? string.Empty;
            ConfigChangeType = ConfigChangeType.Registry;
            SourceComputer = Environment.MachineName;
            DateTime = time.Utc;
            DateTimeSource = time.Source;
            KeyName = data.KeyName;
            ChangeCategory = Category((RegistryEventCategory)(int)data.Opcode);
            Entity = fullName;

            var hive = ParseHive(fullName);
            Hive = Enum.GetName(hive) ?? string.Empty;
            if (written is { IsComplete: true } or { Data.Length: > 0 })
            {
                ValueData = written.ToText();
            }

            CaptureEvidence(hive, fullName, written);
            ValueData = Shorten(ValueData);
            CaptureAttribution(data, processes);
        }

        /// <summary>Availability of optional live registry metadata for this already observed ETW event.</summary>
        public string EvidenceStatus { get; set; } = "Available";

        /// <summary>Machine-readable reason why live registry metadata is incomplete.</summary>
        public string? EvidenceMissingReason { get; set; }

        public string EventName { get; set; } = string.Empty;

        public string Hive { get; set; } = string.Empty;

        /// <summary>An event without a value name belongs to the key, or to its default value when it writes one.</summary>
        private bool IsValueWrite { get; }

        public string KeyName { get; set; } = string.Empty;

        public string? ValueData { get; set; }

        public string? ValueName { get; set; }

        public override string ToString() => $"Timestamp: {DateTime:O}\nEvent Name: {EventName}\nChange Category: {ChangeCategory}\nEntity: {Entity}\nKey Name: {KeyName}\nValue Name: {ValueName}\nValue Data: {ValueData}\nProcess: {ProcessName} (PID: {ProcessID})\nUser Info: {Username} (SID: {UserSID})\nAttribution Status: {AttributionStatus}\nEvidence Status: {EvidenceStatus}";

        internal static (string Value, string? MissingReason) GetEvidenceOrEmpty(Func<string> collect)
        {
            try
            {
                return (collect(), null);
            }
            catch (Exception exception)
            {
                return (string.Empty, exception.GetType().Name);
            }
        }

        private static ChangeCategory Category(RegistryEventCategory category) => category switch
        {
            RegistryEventCategory.Create => ChangeCategory.Created,
            RegistryEventCategory.SetValue or RegistryEventCategory.SetInformation => ChangeCategory.Changed,
            RegistryEventCategory.Delete or RegistryEventCategory.DeleteValue => ChangeCategory.Deleted,
            _ => ChangeCategory.Changed
        };

        private void CaptureAttribution(RegistryTraceData data, ProcessTracker processes)
        {
            var (status, missingReason, process) = processes.Resolve(data);
            AttributionStatus = status;
            AttributionMethod = ProcessTracker.Method;
            AttributionConfidence = process is null ? "None" : missingReason is null ? "High" : "Low";
            AttributionSourceTimestamp = DateTime;
            AttributionMissingReason = missingReason;
            ProcessName = process?.ProcessName ?? data.ProcessName;
            Image = process?.Image;
            Username = process?.Username;
            UserSID = process?.UserSid;
        }

        private void CaptureEvidence(RegistryHive hive, string fullName, RegistryValueWrite? written)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
                using var key = baseKey.OpenSubKey(StripFullName(fullName, ValueName ?? string.Empty), false);
                if (key is null)
                {
                    MarkEvidenceUnavailable(MissingEnd(written) ?? "KeyNotAvailable");
                    return;
                }

                if (KeyName?.Length == 0)
                {
                    KeyName = key.Name;
                }
                if (written is not { IsComplete: true } && ChangeCategory != ChangeCategory.Deleted)
                {
                    CaptureValueData(key, written);
                }

                var acl = GetEvidenceOrEmpty(key.GetACL);
                ACLs = acl.Value;
                if (acl.MissingReason is not null)
                {
                    MarkEvidencePartial(acl.MissingReason);
                }
            }
            catch (Exception exception)
            {
                MarkEvidenceUnavailable(MissingEnd(written) ?? exception.GetType().Name);
            }
        }

        /// <summary>Completes the data from the registry, where it can have changed again since the event.</summary>
        private void CaptureValueData(RegistryKey key, RegistryValueWrite? written)
        {
            var current = ExtractValueData(key);
            if (written is not { Data.Length: > 0 })
            {
                ValueData = current;
                if (IsValueWrite)
                {
                    MarkEvidencePartial("ValueDataReadLater");
                }

                return;
            }

            var beginning = written.ToText();
            var continues = current?.StartsWith(beginning, StringComparison.Ordinal) == true;
            ValueData = continues ? current : beginning;
            MarkEvidencePartial(continues ? "ValueDataEndReadLater" : EndUnknown);
        }

        private static string? MissingEnd(RegistryValueWrite? written) =>
            written is { IsComplete: false, Data.Length: > 0 } ? EndUnknown : null;

        private string? ExtractValueData(RegistryKey key)
        {
            if (string.IsNullOrEmpty(ValueName) && !IsValueWrite)
            {
                return null;
            }

            try
            {
                var value = key.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (value is null)
                {
                    return null;
                }

                return key.GetValueKind(ValueName) switch
                {
                    RegistryValueKind.DWord => Convert.ToString((int)value),
                    RegistryValueKind.QWord => Convert.ToString((long)value),
                    RegistryValueKind.Binary => FormatBinaryValue((byte[])value),
                    RegistryValueKind.MultiString => string.Join(" ", (string[])value),
                    _ => ValueOrNull(value)
                };
            }
            catch (Exception exception)
            {
                MarkEvidencePartial(exception.GetType().Name);
                return null;
            }
        }

        internal static string FormatBinaryValue(byte[] value)
        {
            if (value.Length == 0)
            {
                return string.Empty;
            }

            return string.Create(value.Length * 3 - 1, value, static (destination, bytes) =>
            {
                const string hexCharacters = "0123456789abcdef";
                var written = 0;
                for (var index = 0; index < bytes.Length; index++)
                {
                    if (index > 0)
                    {
                        destination[written++] = ' ';
                    }

                    var current = bytes[index];
                    destination[written++] = hexCharacters[current >> 4];
                    destination[written++] = hexCharacters[current & 0x0f];
                }
            });
        }

        /// <summary>Limits the data to what an event can show, because a value can have many megabytes.</summary>
        internal static string? Shorten(string? text) =>
            text is null || text.Length <= EventFieldFormatter.MaximumValueLength ? text : EventFieldFormatter.FormatValue(text);

        private static string? ValueOrNull(object value)
        {
            var text = value.ToString();
            return string.IsNullOrEmpty(text) ? null : text;
        }

        private void MarkEvidencePartial(string reason)
        {
            if (EvidenceStatus == "Available")
            {
                EvidenceStatus = "Partial";
            }

            EvidenceMissingReason ??= reason;
        }

        private void MarkEvidenceUnavailable(string reason)
        {
            EvidenceStatus = ValueData is null ? "Unavailable" : "Partial";
            EvidenceMissingReason ??= reason;
        }

        private static RegistryHive ParseHive(string keyName)
        {
            if (keyName.Contains("HKEY_LOCAL_MACHINE", StringComparison.OrdinalIgnoreCase))
            {
                return RegistryHive.LocalMachine;
            }

            if (keyName.Contains("HKEY_CURRENT_USER", StringComparison.OrdinalIgnoreCase))
            {
                return RegistryHive.CurrentUser;
            }

            if (keyName.Contains("HKEY_CURRENT_CONFIG", StringComparison.OrdinalIgnoreCase))
            {
                return RegistryHive.CurrentConfig;
            }

            if (keyName.Contains("HKEY_CLASSES_ROOT", StringComparison.OrdinalIgnoreCase))
            {
                return RegistryHive.ClassesRoot;
            }

            return RegistryHive.Users;
        }

        internal static string StripFullName(string fullName, string valueName)
        {
            if (string.IsNullOrEmpty(fullName))
            {
                return string.Empty;
            }

            var end = fullName.Length;
            if (!string.IsNullOrEmpty(valueName) &&
                end > valueName.Length &&
                fullName.AsSpan(0, end).EndsWith(valueName, StringComparison.Ordinal) &&
                fullName[end - valueName.Length - 1] == '\\')
            {
                end -= valueName.Length + 1;
            }

            var path = fullName.AsSpan(0, end);
            var hiveSeparator = path.IndexOf('\\');
            if (hiveSeparator <= 0 || hiveSeparator == path.Length - 1)
            {
                return end == fullName.Length ? fullName : fullName[..end];
            }

            // The registry API consumes this subkey string synchronously; materialize only the
            // final retained argument rather than a regex pattern, intermediate replacement, and
            // captured-group result.
            return path[(hiveSeparator + 1)..].ToString();
        }
    }
}
