using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Qubo;

public static class ExportLocation
{
    // A single card can appear under multiple drive letters, junctions or mounted folders.
    // Compare directory handles in the Windows device namespace before replacing anything.
    public static void CheckOutsideLibrary(string root, string output)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(output)) ?? throw new IOException("Choose a destination folder.");
        var card = FinalPath(root).TrimEnd(Path.DirectorySeparatorChar);
        var folder = FinalPath(parent).TrimEnd(Path.DirectorySeparatorChar);
        if (folder.Equals(card, StringComparison.OrdinalIgnoreCase) || folder.StartsWith(card + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a destination outside the recording folder to protect the originals.");
    }

    public static string FinalPath(string path)
    {
        using var handle = CreateFileW(Path.GetFullPath(path), 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
        if (handle.IsInvalid) throw new IOException("Cannot verify the selected folder or file.", new Win32Exception(Marshal.GetLastWin32Error()));
        var buffer = new StringBuilder(512);
        while (true) {
            uint length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 2);
            if (length == 0) throw new IOException("Cannot resolve the location on disk.", new Win32Exception(Marshal.GetLastWin32Error()));
            if (length < buffer.Capacity) return buffer.ToString();
            buffer.EnsureCapacity(checked((int)length + 1));
        }
    }

    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share, IntPtr security, uint mode, uint flags, IntPtr template);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path, uint capacity, uint flags);
}
