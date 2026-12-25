using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using Microsoft.Diagnostics.Tracing.Session;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.Attribution;
using WinFIMLog.FIM;
using WinFIMLog.Jobs;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class OptionalAttributionTests
{
    private static readonly DateTimeOffset Started = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
    private static readonly IReadOnlyDictionary<short, OpCode> OpCodesByValue = CreateOpCodeMap();

    [TestMethod]
    public void Disabled_sacl_tier_has_no_scope_dependency() => new SaclAttributionOptions { Enabled = false }.Validate();

    [TestMethod]
    public void Enabled_sacl_tier_requires_small_explicit_scope()
    {
        Assert.Throws<InvalidOperationException>(() =>
            new SaclAttributionOptions { Enabled = true }.Validate());
        Assert.Throws<InvalidOperationException>(() =>
            new SaclAttributionOptions { Enabled = true, FileScopes = [@"C:\Users\*"] }.Validate());

        new SaclAttributionOptions { Enabled = true, FileScopes = [@"C:\Sensitive"] }.Validate();
    }

    [TestMethod]
    public void File_attribution_does_not_send_capture_state_to_the_kernel_provider()
    {
        var monitor = typeof(FileSystemEventAttributionMonitor).GetMethod("Monitor",
            BindingFlags.Instance | BindingFlags.NonPublic)!;

        Assert.IsFalse(CallsMethod(monitor, typeof(TraceEventSession), nameof(TraceEventSession.CaptureState)),
            "CaptureState is a user-mode provider command and fails with E_INVALIDARG for the kernel provider.");
    }

    [TestMethod]
    public void File_attribution_uses_one_stable_etw_session_and_recognizes_legacy_names()
    {
        Assert.AreEqual("WinFIMLog-FileIO", FileSystemEventAttributionMonitor.SessionName);
        Assert.IsTrue(typeof(FileSystemEventAttributionMonitor.Attribution).IsValueType,
            "The ETW hot path must not allocate an attribution wrapper for every event.");
        Assert.IsTrue(FileSystemEventAttributionMonitor.IsLegacySessionName("WinFIMLog-FileIO-1234"));
        Assert.IsFalse(FileSystemEventAttributionMonitor.IsLegacySessionName("WinFIMLog-FileIO"));
        Assert.IsFalse(FileSystemEventAttributionMonitor.IsLegacySessionName("WinFIMLog-FileIO-other"));
        Assert.IsFalse(FileSystemEventAttributionMonitor.IsLegacySessionName("Unrelated-1234"));
    }

    [TestMethod]
    public void Missing_states_are_explicit_contract_values()
    {
        Assert.IsTrue(Enum.IsDefined(AttributionStatus.RundownMissing));
        Assert.IsTrue(Enum.IsDefined(AttributionStatus.ImpersonationAmbiguous));
    }

    [TestMethod]
    public void Process_that_ended_still_explains_its_earlier_file_events()
    {
        var store = new ProcessInstanceStore();
        store.Record(new ProcessInstanceEvidence(321, "first", Started));

        store.End(321, Started.AddSeconds(10));

        Assert.IsTrue(store.TryResolve(321, Started.AddSeconds(10), out var process));
        Assert.AreEqual("first", process.ProcessName);
        Assert.IsFalse(store.TryResolve(321, Started.AddSeconds(11), out _));
    }

    [TestMethod]
    public void Lost_events_make_known_processes_uncertain_until_they_are_seen_starting()
    {
        var store = new ProcessInstanceStore();
        store.Record(new ProcessInstanceEvidence(321, "first", Started));

        store.MarkUncertain();

        Assert.IsTrue(store.TryResolve(321, Started.AddSeconds(1), out var process));
        Assert.IsTrue(process.Uncertain);
        store.Record(new ProcessInstanceEvidence(321, "second", Started.AddSeconds(2)));
        Assert.IsTrue(store.TryResolve(321, Started.AddSeconds(3), out process));
        Assert.IsFalse(process.Uncertain);
    }

    [TestMethod]
    public void Reused_process_id_is_not_attributed_to_the_wrong_process()
    {
        var store = new ProcessInstanceStore();
        store.Record(new ProcessInstanceEvidence(321, "first", Started));
        store.End(321, Started.AddSeconds(10));
        store.Record(new ProcessInstanceEvidence(321, "second", Started.AddSeconds(20)));

        // A late stop event of the first process must not end the second one.
        store.End(321, Started.AddSeconds(10));

        Assert.IsFalse(store.TryResolve(321, Started.AddSeconds(15), out _));
        Assert.IsTrue(store.TryResolve(321, Started.AddSeconds(30), out var process));
        Assert.AreEqual("second", process.ProcessName);
        Assert.IsFalse(store.TryResolve(322, Started.AddSeconds(30), out _));
    }

    [TestMethod]
    public void Process_from_before_the_trace_explains_every_later_event()
    {
        var store = new ProcessInstanceStore();
        store.Record(new ProcessInstanceEvidence(321, "running", DateTimeOffset.MinValue));

        Assert.IsTrue(store.TryResolve(321, Started, out _));
    }

    private static bool CallsMethod(MethodInfo subject, Type declaringType, string methodName)
    {
        var il = subject.GetMethodBody()!.GetILAsByteArray()!;
        for (var offset = 0; offset < il.Length;)
        {
            short value = il[offset++];
            if (value == 0xfe)
            {
                value = (short)(0xfe00 | il[offset++]);
            }

            var opCode = OpCodesByValue[value];

            if (opCode.OperandType == OperandType.InlineMethod)
            {
                var called = subject.Module.ResolveMethod(BitConverter.ToInt32(il, offset));
                if (called?.DeclaringType == declaringType && called.Name == methodName)
                {
                    return true;
                }
            }

            offset += OperandSize(opCode.OperandType, il, offset);
        }

        return false;
    }

    private static IReadOnlyDictionary<short, OpCode> CreateOpCodeMap()
    {
        var result = new Dictionary<short, OpCode>();
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is OpCode opCode)
            {
                result[opCode.Value] = opCode;
            }
        }

        return result;
    }

    private static int OperandSize(OperandType operandType, byte[] il, int offset) => operandType switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineI or OperandType.InlineBrTarget or OperandType.InlineField or OperandType.InlineMethod or
            OperandType.InlineSig or OperandType.InlineString or OperandType.InlineTok or OperandType.InlineType or
            OperandType.ShortInlineR => 4,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        OperandType.InlineSwitch => 4 + (BitConverter.ToInt32(il, offset) * 4),
        _ => throw new InvalidOperationException($"Unsupported IL operand type {operandType}.")
    };

    [TestMethod]
    [DataRow(@"C:\Windows\System32\reg.exe", "reg", true)]
    [DataRow(@"C:\Tools\A-very-long-program.exe", "a-very-long-pr", true)]
    [DataRow(@"C:\Windows\System32\cmd.exe", "reg", false)]
    [DataRow(@"C:\Windows\System32\regsvr32.exe", "reg", false)]
    [DataRow(@"C:\reg\cmd.exe", "reg", false)]
    [DataRow(@"C:\Windows\System32\cmd.exe", "", false)]
    public void Image_of_a_reused_process_id_is_not_attributed(string path, string processName, bool expected) =>
        Assert.AreEqual(expected, Jobs.ProcessTracker.IsImageOf(path, processName));

    [TestMethod]
    public void Security_event_id_is_stable_and_differs_after_the_log_was_cleared()
    {
        var before = new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc);

        var evidence = SecurityAuditAttributionService.EvidenceId(before, 1);

        Assert.AreEqual(evidence, SecurityAuditAttributionService.EvidenceId(before.ToLocalTime(), 1));
        Assert.AreNotEqual(evidence, SecurityAuditAttributionService.EvidenceId(before.AddHours(1), 1));
        Assert.AreNotEqual(evidence, SecurityAuditAttributionService.EvidenceId(before, 2));
    }
}
