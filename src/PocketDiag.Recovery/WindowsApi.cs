using System.Runtime.InteropServices;

namespace PocketDiag;

// Resolve optional capabilities at runtime, including the close functions.
// Do not look for a DLL in the USB drive's working directory.
internal sealed unsafe class WindowsApi : IDisposable
{
    private readonly nint kernel = Load("kernel32.dll");
    private readonly nint registry = Load("advapi32.dll");
    private readonly delegate* unmanaged<uint, uint*, int> setMode;
    private readonly uint oldMode;
    private readonly bool resetMode;

    internal WindowsApi()
    {
        setMode = (delegate* unmanaged<uint, uint*, int>)Kernel("SetThreadErrorMode");
        var getMode = (delegate* unmanaged<uint>)Kernel("GetThreadErrorMode");
        if (setMode == null || getMode == null) return;

        // SEM_FAILCRITICALERRORS keeps empty removable drives from opening modal dialogs.
        uint previous;
        resetMode = setMode(getMode() | 1, &previous) != 0;
        if (resetMode) oldMode = previous;
    }

    private static nint Load(string file)
    {
        string dir = Environment.SystemDirectory;
        return Path.IsPathFullyQualified(dir) && NativeLibrary.TryLoad(Path.Combine(dir, file), out nint handle)
            ? handle : 0;
    }

    private static nint Export(nint module, string name) =>
        module != 0 && NativeLibrary.TryGetExport(module, name, out nint address) ? address : 0;

    internal nint Kernel(string name) => Export(kernel, name);
    internal nint Registry(string name) => Export(registry, name);

    internal int MiniNtStatus()
    {
        var open = (delegate* unmanaged<nint, char*, uint, uint, nint*, int>)Export(registry, "RegOpenKeyExW");
        var close = (delegate* unmanaged<nint, int>)Export(registry, "RegCloseKey");
        if (open == null || close == null) return 127; // ERROR_PROC_NOT_FOUND

        const int LocalMachine = unchecked((int)0x80000002);
        const uint QueryValue = 1;
        nint key;
        fixed (char* path = @"SYSTEM\CurrentControlSet\Control\MiniNT")
        {
            int status = open(LocalMachine, path, 0, QueryValue, &key);
            if (status == 0) close(key);
            return status;
        }
    }

    public void Dispose()
    {
        if (resetMode) setMode(oldMode, null);
        if (registry != 0) NativeLibrary.Free(registry);
        if (kernel != 0) NativeLibrary.Free(kernel);
    }
}
