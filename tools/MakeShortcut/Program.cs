using System.Runtime.InteropServices;
using System.Text;

namespace MakeShortcut;

/// <summary>
/// 创建 Windows 快捷方式（.lnk）。走 IShellLinkW + IPersistFile，
/// 不依赖 WScript.Shell（PowerShell 侧会被安全策略拦截）。
///
/// 用法：
///   MakeShortcut &lt;目标exe&gt; &lt;输出lnk&gt; [工作目录] [说明]
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length < 2)
        {
            Console.WriteLine("usage: MakeShortcut <target.exe> <out.lnk> [workdir] [description]");
            return 1;
        }

        var target = Path.GetFullPath(args[0]);
        var link = Path.GetFullPath(args[1]);
        var workDir = args.Length > 2 ? args[2] : Path.GetDirectoryName(target)!;
        var description = args.Length > 3 ? args[3] : string.Empty;

        if (!File.Exists(target))
        {
            Console.WriteLine("target not found: " + target);
            return 2;
        }

        try
        {
            var shellLink = (IShellLinkW)new ShellLink();
            shellLink.SetPath(target);
            shellLink.SetWorkingDirectory(workDir);
            if (!string.IsNullOrEmpty(description)) shellLink.SetDescription(description);
            shellLink.SetIconLocation(target, 0);
            shellLink.SetShowCmd(SW_SHOWNORMAL);

            var persist = (IPersistFile)shellLink;
            persist.Save(link, true);

            Marshal.FinalReleaseComObject(shellLink);

            Console.WriteLine("created: " + link);
            Console.WriteLine("target : " + target);
            Console.WriteLine("workdir: " + workDir);
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("failed: " + ex.Message);
            return 3;
        }
    }

    private const int SW_SHOWNORMAL = 1;

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink
    {
    }

    [ComImport]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile,
                     int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath,
                             int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [Guid("0000010B-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig]
        int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFileName([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }
}
