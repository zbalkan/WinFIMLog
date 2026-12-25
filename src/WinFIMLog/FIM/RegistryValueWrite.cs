using System;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Microsoft.Win32;

namespace WinFIMLog.FIM
{
    /// <summary>What a call wrote into a registry value, as Windows reported it with the call.</summary>
    /// <param name="Size">Length of the written data. Windows reports only its beginning when it is long.</param>
    internal sealed record RegistryValueWrite(int Type, int Size, byte[] Data)
    {
        internal bool IsComplete => Data.Length == Size;

        /// <summary>Shows the data in the same way as a value that is read from the registry.</summary>
        /// <remarks>A program can store data that doesn't fit the type. It is shown as bytes.</remarks>
        internal string ToText() => ((RegistryValueKind)Type, Data.Length) switch
        {
            (RegistryValueKind.DWord, sizeof(int)) =>
                BinaryPrimitives.ReadInt32LittleEndian(Data).ToString(CultureInfo.InvariantCulture),
            (RegistryValueKind.QWord, sizeof(long)) =>
                BinaryPrimitives.ReadInt64LittleEndian(Data).ToString(CultureInfo.InvariantCulture),
            (RegistryValueKind.String or RegistryValueKind.ExpandString, var length) when length % 2 == 0 =>
                WithoutTerminator(Encoding.Unicode.GetString(Data)),
            (RegistryValueKind.MultiString, var length) when length % 2 == 0 =>
                (IsComplete ? Encoding.Unicode.GetString(Data).TrimEnd('\0') : Encoding.Unicode.GetString(Data)).Replace('\0', ' '),
            _ => RegistryChange.FormatBinaryValue(Data)
        };

        // A NUL at the end of incomplete data belongs to the text, because the terminator comes later.
        private string WithoutTerminator(string text) => IsComplete && text.EndsWith('\0') ? text[..^1] : text;
    }
}
