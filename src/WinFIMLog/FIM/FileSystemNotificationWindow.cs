using System;
using System.Collections.Generic;

namespace WinFIMLog.FIM
{
    /// <summary>
    /// Collapses the burst of advisory watcher notifications produced by one logical operation.
    /// The window is deliberately bounded; it does not wait for the originating handle to close.
    /// </summary>
    internal static class FileSystemNotificationWindow
    {
        internal static IReadOnlyList<RawFileSystemNotification> Normalize(
            IReadOnlyList<RawFileSystemNotification> notifications)
        {
            var output = new List<RawFileSystemNotification>(notifications.Count);
            // Most paths of a large burst are new. Searching the output for each of them would take
            // time with the square of the number of notifications.
            var seen = new HashSet<string>(notifications.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var notification in notifications)
            {
                if (notification.OldPath is not null)
                {
                    // A pre-rename Changed notification describes the same logical operation.
                    if (seen.Contains(notification.OldPath))
                    {
                        output.RemoveAll(item => item.Category == ChangeCategory.Changed &&
                            string.Equals(item.FullPath, notification.OldPath, StringComparison.OrdinalIgnoreCase));
                    }

                    seen.Add(notification.FullPath);
                    output.Add(notification);
                    continue;
                }

                if (seen.Add(notification.FullPath))
                {
                    output.Add(notification);
                    continue;
                }

                if (notification.Category == ChangeCategory.Changed)
                {
                    var existing = output.FindLastIndex(item =>
                        string.Equals(item.FullPath, notification.FullPath, StringComparison.OrdinalIgnoreCase));
                    if (existing >= 0 &&
                        (output[existing].Category is ChangeCategory.Created or ChangeCategory.Changed ||
                         output[existing].OldPath is not null))
                    {
                        if (output[existing].NeedsConfirmation && !notification.NeedsConfirmation)
                        {
                            output[existing] = notification;
                        }

                        // Enrichment runs after the window and observes the final hash and ACL.
                        continue;
                    }
                }

                if (notification.Category is ChangeCategory.Created or ChangeCategory.Deleted)
                {
                    // Attribute and size notifications come from another watcher and can arrive first.
                    output.RemoveAll(item => item.NeedsConfirmation &&
                        string.Equals(item.FullPath, notification.FullPath, StringComparison.OrdinalIgnoreCase));
                }

                output.Add(notification);
            }

            return output;
        }
    }
}
