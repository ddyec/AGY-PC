using System.Runtime.InteropServices;
using System.Security.Cryptography;
namespace AGY.PC.WinUI;
internal static class Dpapi {
    [StructLayout(LayoutKind.Sequential)] private struct Blob { public int Length; public IntPtr Data; }
    [DllImport("crypt32.dll",SetLastError=true,CharSet=CharSet.Unicode)] [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref Blob input, string? description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);
    [DllImport("crypt32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref Blob input, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
    public static byte[] Protect(byte[] bytes) => Transform(bytes,true);
    public static byte[] Unprotect(byte[] bytes) => Transform(bytes,false);
    private static byte[] Transform(byte[] bytes, bool protect) {
        var input = new Blob { Length = bytes.Length, Data = Marshal.AllocHGlobal(bytes.Length) };
        try {
            Marshal.Copy(bytes,0,input.Data,bytes.Length);
            Blob output;
            var ok = protect ? CryptProtectData(ref input,"AGY-PC",IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,1,out output)
                : CryptUnprotectData(ref input,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,1,out output);
            if (!ok) throw new CryptographicException(Marshal.GetLastWin32Error());
            try { var result = new byte[output.Length]; Marshal.Copy(output.Data,result,0,result.Length); return result; }
            finally { LocalFree(output.Data); }
        } finally {
            Marshal.Copy(new byte[bytes.Length],0,input.Data,bytes.Length); Marshal.FreeHGlobal(input.Data);
        }
    }
}

internal static class NativeFileDialogs {
    private const int OFN_EXPLORER = 0x00080000;
    private const int OFN_FILEMUSTEXIST = 0x00001000;
    private const int OFN_PATHMUSTEXIST = 0x00000800;
    private const int OFN_ALLOWMULTISELECT = 0x00000200;
    private const int OFN_OVERWRITEPROMPT = 0x00000002;
    private const int OFN_NOCHANGEDIR = 0x00000008;
    private const uint BIF_RETURNONLYFSDIRS = 0x0001;
    private const uint BIF_NEWDIALOGSTYLE = 0x0040;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OpenFileName {
        public int lStructSize;
        public IntPtr hwndOwner;
        public IntPtr hInstance;
        public string lpstrFilter;
        public string? lpstrCustomFilter;
        public int nMaxCustFilter;
        public int nFilterIndex;
        public IntPtr lpstrFile;
        public int nMaxFile;
        public IntPtr lpstrFileTitle;
        public int nMaxFileTitle;
        public string? lpstrInitialDir;
        public string? lpstrTitle;
        public int Flags;
        public short nFileOffset;
        public short nFileExtension;
        public string? lpstrDefExt;
        public IntPtr lCustData;
        public IntPtr lpfnHook;
        public string? lpTemplateName;
        public IntPtr pvReserved;
        public int dwReserved;
        public int FlagsEx;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct BrowseInfo {
        public IntPtr hwndOwner;
        public IntPtr pidlRoot;
        public IntPtr pszDisplayName;
        public string lpszTitle;
        public uint ulFlags;
        public IntPtr lpfn;
        public IntPtr lParam;
        public int iImage;
    }

    [DllImport("comdlg32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetOpenFileNameW(ref OpenFileName ofn);

    [DllImport("comdlg32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSaveFileNameW(ref OpenFileName ofn);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHBrowseForFolderW(ref BrowseInfo bi);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SHGetPathFromIDListW(IntPtr pidl, System.Text.StringBuilder pszPath);

    [DllImport("ole32.dll")]
    private static extern void CoTaskMemFree(IntPtr pv);

    public static string[] PickOpenFiles(IntPtr owner) {
        const int maxChars = 32768;
        var buffer = Marshal.AllocHGlobal(maxChars * 2);
        try {
            Marshal.WriteInt16(buffer, 0);
            var ofn = new OpenFileName {
                lStructSize = Marshal.SizeOf<OpenFileName>(),
                hwndOwner = owner,
                lpstrFilter = "所有文件 (*.*)\0*.*\0\0",
                lpstrFile = buffer,
                nMaxFile = maxChars,
                lpstrTitle = "选择要上传的文件",
                Flags = OFN_EXPLORER | OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST | OFN_ALLOWMULTISELECT | OFN_NOCHANGEDIR
            };
            if (!GetOpenFileNameW(ref ofn)) return [];
            var items = new List<string>();
            int offset = 0;
            while (offset < maxChars) {
                var s = Marshal.PtrToStringUni(buffer + offset * 2);
                if (string.IsNullOrEmpty(s)) break;
                items.Add(s);
                offset += s.Length + 1;
            }
            if (items.Count <= 1) return [..items];
            var dir = items[0];
            return items.Skip(1).Select(name => Path.Combine(dir, name)).ToArray();
        } finally {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public static string? PickSaveFile(IntPtr owner, string suggestedName) {
        const int maxChars = 4096;
        var buffer = Marshal.AllocHGlobal(maxChars * 2);
        try {
            var chars = suggestedName.ToCharArray();
            var copyLen = Math.Min(chars.Length, maxChars - 1);
            Marshal.Copy(chars, 0, buffer, copyLen);
            Marshal.WriteInt16(buffer, copyLen * 2, 0);
            var ofn = new OpenFileName {
                lStructSize = Marshal.SizeOf<OpenFileName>(),
                hwndOwner = owner,
                lpstrFilter = "所有文件 (*.*)\0*.*\0\0",
                lpstrFile = buffer,
                nMaxFile = maxChars,
                lpstrTitle = "保存文件",
                Flags = OFN_EXPLORER | OFN_OVERWRITEPROMPT | OFN_NOCHANGEDIR
            };
            return GetSaveFileNameW(ref ofn) ? Marshal.PtrToStringUni(buffer) : null;
        } finally {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public static string? PickFolder(IntPtr owner) {
        var display = Marshal.AllocHGlobal(520);
        try {
            var bi = new BrowseInfo {
                hwndOwner = owner,
                pszDisplayName = display,
                lpszTitle = "选择本地文件夹",
                ulFlags = BIF_RETURNONLYFSDIRS | BIF_NEWDIALOGSTYLE
            };
            var pidl = SHBrowseForFolderW(ref bi);
            if (pidl == IntPtr.Zero) return null;
            try {
                var sb = new System.Text.StringBuilder(1024);
                return SHGetPathFromIDListW(pidl, sb) ? sb.ToString() : null;
            } finally {
                CoTaskMemFree(pidl);
            }
        } finally {
            Marshal.FreeHGlobal(display);
        }
    }
}
