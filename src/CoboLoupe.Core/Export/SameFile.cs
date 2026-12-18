using System;
using System.IO;
using System.Runtime.InteropServices;

namespace CoboLoupe.Core.Export
{
    /// <summary>
    /// 2 つのパスが同じファイルを指すか。パスの文字列が違っても同じ実体なら同じとみなす。
    /// Windows はボリューム番号とファイル ID（ハードリンク・シンボリックリンク・短い名前も同じ扱い）、
    /// Mac・Linux はシンボリックリンクを解決したパスで比べる（Unix のハードリンクは対象外）。
    /// </summary>
    internal static class SameFile
    {
        public static bool Check(string a, string b)
        {
            string fa = Path.GetFullPath(a), fb = Path.GetFullPath(b);
            if (PathEquals(fa, fb)) return true;
            if (!File.Exists(fa) || !File.Exists(fb)) return false;
            try
            {
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                {
                    var ia = WinId(fa); var ib = WinId(fb);
                    return ia != null && ib != null && ia.Value.Equals(ib.Value);
                }
                var ra = RealPath(fa); var rb = RealPath(fb);
                return ra != null && rb != null && PathEquals(ra, rb);
            }
            catch { return false; }
        }

        /// <summary>Linux は大文字小文字を区別、Windows・Mac（既定の APFS）は区別しない。</summary>
        private static bool PathEquals(string a, string b) =>
            string.Equals(a, b, RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

        // ---------- Windows ----------
        [StructLayout(LayoutKind.Sequential)]
        private struct ByHandleFileInformation
        {
            public uint Attributes;
            public long CreationTime, LastAccessTime, LastWriteTime;
            public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(IntPtr h, out ByHandleFileInformation info);
        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr h);

        private static (uint Vol, uint Hi, uint Lo)? WinId(string path)
        {
            // アクセス 0（属性だけ）・全共有で開くので、他のプログラムが使用中でも開ける
            var h = CreateFileW(path, 0, 7, IntPtr.Zero, 3 /*OPEN_EXISTING*/, 0x02000000 /*BACKUP_SEMANTICS*/, IntPtr.Zero);
            if (h == new IntPtr(-1)) return null;
            try
            {
                if (!GetFileInformationByHandle(h, out var i)) return null;
                return (i.VolumeSerialNumber, i.FileIndexHigh, i.FileIndexLow);
            }
            finally { CloseHandle(h); }
        }

        // ---------- Mac・Linux ----------
        [DllImport("libc", EntryPoint = "realpath", SetLastError = true)]
        private static extern IntPtr realpath(string path, IntPtr resolved);
        [DllImport("libc", EntryPoint = "free")]
        private static extern void free(IntPtr p);

        private static string? RealPath(string path)
        {
            var p = realpath(path, IntPtr.Zero);
            if (p == IntPtr.Zero) return null;
            try { return Marshal.PtrToStringAnsi(p); } finally { free(p); }
        }
    }
}
