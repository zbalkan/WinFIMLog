using System;
using System.Runtime.InteropServices;

namespace WinFIMLog.Data
{
    /// <summary>Handles text from Windows, which can be invalid Unicode. Encodings would replace such characters.</summary>
    internal static class Utf16
    {
        internal static byte[] GetBytes(string text) => MemoryMarshal.AsBytes(text.AsSpan()).ToArray();

        internal static string GetString(byte[] bytes) => new(MemoryMarshal.Cast<byte, char>(bytes));

        internal static bool IsValid(string text)
        {
            for (var index = text.AsSpan().IndexOfAnyInRange('\uD800', '\uDFFF'); index >= 0 && index < text.Length; index++)
            {
                if (index + 1 < text.Length && char.IsSurrogatePair(text[index], text[index + 1]))
                {
                    index++;
                }
                else if (char.IsSurrogate(text[index]))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
