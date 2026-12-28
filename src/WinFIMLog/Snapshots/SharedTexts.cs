using System;
using System.Collections.Generic;

namespace WinFIMLog.Snapshots
{
    /// <summary>Keeps equal texts in memory only once.</summary>
    /// <remarks>Windows and the database return a new text for each item, but many thousand items have the same permissions.</remarks>
    internal sealed class SharedTexts
    {
        private readonly HashSet<string> texts = new(StringComparer.Ordinal);

        internal string Share(string text)
        {
            if (texts.TryGetValue(text, out var known))
            {
                return known;
            }

            texts.Add(text);
            return text;
        }
    }
}
