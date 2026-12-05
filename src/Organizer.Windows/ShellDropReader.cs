using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Organizer.Core;

namespace Organizer.Windows;

/// <summary>Reads the Shell's CIDA drag format, including non-file objects such as Recycle Bin.</summary>
public static class ShellDropReader
{
    public const string Format = "Shell IDList Array";
    public static IReadOnlyList<string> ReadIds(Stream stream)
    {
        if (!stream.CanSeek || stream.Length is < 8 or > 4 * 1024 * 1024) return [];
        stream.Position = 0; var bytes = new byte[(int)stream.Length]; stream.ReadExactly(bytes);
        var count = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        if (count > 4096 || 4L + (count + 1L) * 4 > bytes.Length) return [];
        var offsets = new int[count + 1]; var minimum = 4 + offsets.Length * 4;
        for (var i = 0; i < offsets.Length; i++)
        {
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4 + i * 4));
            if (offset < minimum || offset > bytes.Length - 2 || !ValidPidl(bytes, (int)offset)) return [];
            offsets[i] = (int)offset;
        }
        var data = Marshal.AllocCoTaskMem(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, data, bytes.Length); var result = new List<string>();
            for (var i = 1; i < offsets.Length; i++)
            {
                var pidl = ILCombine(data + offsets[0], data + offsets[i]);
                if (pidl == 0) return []; // Never accept a partial multi-item payload.
                try
                {
                    var location = NativeMethods.PidlName(pidl, 0x80028000);
                    result.Add(DesktopCatalog.Identity(location, location.StartsWith("::", StringComparison.Ordinal) ? ItemKind.System : ItemKind.File));
                }
                finally { Marshal.FreeCoTaskMem(pidl); }
            }
            return result;
        }
        finally { Marshal.FreeCoTaskMem(data); }
    }
    private static bool ValidPidl(byte[] bytes, int offset)
    {
        var start = offset;
        while (offset <= bytes.Length - 2 && offset - start <= 65536)
        {
            var size = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset));
            if (size == 0) return true;
            if (size < 2 || size > bytes.Length - offset) return false;
            offset += size;
        }
        return false;
    }
    [DllImport("shell32.dll")] private static extern nint ILCombine(nint parent, nint child);
}
