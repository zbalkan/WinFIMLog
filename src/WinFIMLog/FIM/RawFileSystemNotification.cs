using WinFIMLog.Utils;

namespace WinFIMLog.FIM
{
    /// <summary>The deliberately minimal record copied by a FileSystemWatcher callback.</summary>
    /// <param name="NeedsConfirmation">
    /// Whether only an attribute or size notification arrived, which can be sent without a change.
    /// </param>
    public readonly record struct RawFileSystemNotification(string Scope, string FullPath,
        ChangeCategory Category, Moment CapturedAt, string? OldPath = null, string? NewPath = null,
        bool NeedsConfirmation = false);
}
