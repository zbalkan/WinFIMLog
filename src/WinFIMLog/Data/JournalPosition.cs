namespace WinFIMLog.Data
{
    /// <summary>The position in the change journal of a drive up to which nothing was missed.</summary>
    public sealed class JournalPosition
    {
        /// <summary>The drive, such as <c>C:</c>.</summary>
        public string Id { get; set; } = string.Empty;

        // LiteDB has no unsigned type of this size.
        public long JournalId { get; set; }

        public long Position { get; set; }
    }
}
