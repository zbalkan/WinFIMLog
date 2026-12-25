# Writes file events of a given size with the same Windows call as the service. PowerShell's
# New-WinEvent accepts at most eight strings. The channel accepts writes only from the service and
# SYSTEM, so event-provider-test.ps1 runs this script as SYSTEM.
param([string]$RecordId, [int[]]$ValueLength, [string]$ResultPath)
Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class RawEvent {
  [StructLayout(LayoutKind.Sequential)] struct D { public ushort Id; public byte Version, Channel, Level, Opcode; public ushort Task; public ulong Keyword; }
  [StructLayout(LayoutKind.Sequential)] struct V { public IntPtr Pointer; public uint Size, Reserved; }
  [DllImport("advapi32.dll")] static extern uint EventRegister(ref Guid id, IntPtr callback, IntPtr context, out ulong handle);
  [DllImport("advapi32.dll")] static extern uint EventWrite(ulong handle, ref D descriptor, uint count, ref V data);
  [DllImport("advapi32.dll")] static extern uint EventUnregister(ulong handle);
  public static uint Write(string provider, ushort id, string[] values) {
    var guid = new Guid(provider); ulong handle;
    var error = EventRegister(ref guid, IntPtr.Zero, IntPtr.Zero, out handle);
    if (error != 0) return error;
    var payload = string.Join("\0", values) + "\0";
    var data = new V { Pointer = Marshal.StringToHGlobalUni(payload), Size = (uint)payload.Length * 2 };
    var descriptor = new D { Id = id, Version = 2, Channel = 16, Level = 4, Keyword = 0x8000000000000000 };
    error = EventWrite(handle, ref descriptor, 1, ref data);
    Marshal.FreeHGlobal(data.Pointer); EventUnregister(handle);
    return error;
  }
}
'@
foreach ($length in $ValueLength) {
    $long = 'x' * $length
    # Field order of the FileSystemFinding template, with every other field at a realistic maximum.
    $values = @('2026-12-24T12:00:00.0000000+00:00', "$RecordId-$length", ('s' * 71), 'RenamedOrMoved', $long, $long, 'ReparsePoint',
        ('h' * 64), ('h' * 64), ('1' * 19), ('1' * 19), $long, $long) + @('m' * 32) * 7 + @(('1' * 10), ('p' * 255), $long, ('S' * 184), $long, 'Notification')
    $result = [RawEvent]::Write('6B0C1F3E-6C0F-4F0B-9D0B-6D7E0B6B7A51', 7777, $values)
    "length $length, payload $(2 * (($values -join '0').Length + 1)) bytes, result $result" | Add-Content $ResultPath
    Start-Sleep -Milliseconds 1200
}
