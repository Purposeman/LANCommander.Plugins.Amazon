using System.Buffers.Binary;
using System.Text;

namespace LANCommander.Amazon.Packaging;

/// <summary>
/// Tells whether a Windows executable is a .NET program, and which runtime it was built for, by
/// reading its PE headers. A program built for runtime v2.0 (.NET 2.0–3.5) needs .NET Framework 3.5
/// on Windows, which Windows 10 and 11 don't have until it is installed. On Linux, Wine Mono runs it.
/// </summary>
public static class DotNetDetector
{
    /// <summary>
    /// The metadata version string (<c>v2.0.50727</c>, <c>v4.0.30319</c>) of a .NET executable, or
    /// null when the file is a native program or not a PE file at all.
    /// </summary>
    public static string? RuntimeVersion(ReadOnlySpan<byte> file)
    {
        try
        {
            if (file.Length < 0x40 || file[0] != 'M' || file[1] != 'Z')
                return null;

            var pe = BinaryPrimitives.ReadInt32LittleEndian(file[0x3C..]);

            if (pe <= 0 || pe + 24 > file.Length || !file.Slice(pe, 4).SequenceEqual("PE\0\0"u8))
                return null;

            var sections = BinaryPrimitives.ReadUInt16LittleEndian(file[(pe + 6)..]);
            var optionalSize = BinaryPrimitives.ReadUInt16LittleEndian(file[(pe + 20)..]);
            var optional = pe + 24;
            var magic = BinaryPrimitives.ReadUInt16LittleEndian(file[optional..]);

            // Data directories start at 96 (PE32) or 112 (PE32+); the CLR header is entry 14.
            var directories = optional + magic switch { 0x10B => 96, 0x20B => 112, _ => -1 };

            if (directories < optional)
                return null;

            var clrEntry = directories + 14 * 8;

            if (clrEntry + 8 > optional + optionalSize)
                return null;

            var clrRva = BinaryPrimitives.ReadUInt32LittleEndian(file[clrEntry..]);

            if (clrRva == 0)
                return null;

            var sectionTable = optional + optionalSize;

            static int? Offset(ReadOnlySpan<byte> file, int sections, int sectionTable, uint rva)
            {
                for (var i = 0; i < sections; i++)
                {
                    var section = sectionTable + i * 40;
                    var size = BinaryPrimitives.ReadUInt32LittleEndian(file[(section + 8)..]);
                    var address = BinaryPrimitives.ReadUInt32LittleEndian(file[(section + 12)..]);
                    var raw = BinaryPrimitives.ReadUInt32LittleEndian(file[(section + 20)..]);

                    if (rva >= address && rva < address + Math.Max(size, BinaryPrimitives.ReadUInt32LittleEndian(file[(section + 16)..])))
                        return (int)(rva - address + raw);
                }

                return null;
            }

            // The CLR header points at the metadata, whose root starts "BSJB" and names the runtime.
            if (Offset(file, sections, sectionTable, clrRva) is not { } clr)
                return "";

            var metadataRva = BinaryPrimitives.ReadUInt32LittleEndian(file[(clr + 8)..]);

            if (Offset(file, sections, sectionTable, metadataRva) is not { } metadata || !file.Slice(metadata, 4).SequenceEqual("BSJB"u8))
                return "";

            var length = BinaryPrimitives.ReadInt32LittleEndian(file[(metadata + 12)..]);
            var version = file.Slice(metadata + 16, Math.Clamp(length, 0, 255));

            return Encoding.ASCII.GetString(version).TrimEnd('\0');
        }
        catch (ArgumentOutOfRangeException)
        {
            // A truncated or odd file: not something to judge.
            return null;
        }
    }

    /// <summary>True for runtime v1.x/v2.0, which .NET Framework 3.5 provides.</summary>
    public static bool NeedsFramework35(string? runtimeVersion) =>
        runtimeVersion is { Length: > 1 } version && (version.StartsWith("v2.", StringComparison.Ordinal) || version.StartsWith("v1.", StringComparison.Ordinal));
}
