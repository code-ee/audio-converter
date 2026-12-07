using System.Diagnostics;
using System.Runtime.InteropServices;
using AudioConverter.Core.Presentation;

namespace AudioConverter.App;

public sealed partial class ShellService : IShellService
{
    public void OpenFile(string path) =>
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();

    public void OpenFolder(string path)
    {
        Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
    }

    public void ShowInFolder(string path)
    {
        // SHOpenFolderAndSelectItems handles Unicode and long paths and reuses an open Explorer window.
        var pidl = ILCreateFromPathW(path);
        if (pidl != IntPtr.Zero)
        {
            try
            {
                if (SHOpenFolderAndSelectItems(pidl, 0, IntPtr.Zero, 0) == 0)
                {
                    return;
                }
            }
            finally
            {
                ILFree(pidl);
            }
        }

        var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
        psi.ArgumentList.Add($"/select,{path}");
        Process.Start(psi)?.Dispose();
    }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr ILCreateFromPathW(string path);

    [LibraryImport("shell32.dll")]
    private static partial void ILFree(IntPtr pidl);

    [LibraryImport("shell32.dll")]
    private static partial int SHOpenFolderAndSelectItems(IntPtr pidlFolder, uint cidl, IntPtr apidl, uint flags);
}
