using System.Runtime.InteropServices;
using PocketDiag.Core;
using static PocketDiag.Terminal;

namespace PocketDiag;

internal sealed unsafe class VolumeProbe
{
    private readonly delegate* unmanaged<char*, ulong*, ulong*, ulong*, int> getSpace;
    private readonly delegate* unmanaged<char*, char*, uint, uint*, int> getPaths;
    private readonly delegate* unmanaged<char*, uint> getType;
    private readonly string currentRoot;
    private uint seenLetters;
    private readonly nint getInfo;
    private readonly List<Volume> volumes = [];
    private readonly List<Finding> issues = [];
    private bool pathsComplete = true;

    private VolumeProbe(WindowsApi api, string root)
    {
        currentRoot = root;
        getInfo = api.Kernel("GetVolumeInformationW");
        getSpace = (delegate* unmanaged<char*, ulong*, ulong*, ulong*, int>)api.Kernel("GetDiskFreeSpaceExW");
        getPaths = (delegate* unmanaged<char*, char*, uint, uint*, int>)api.Kernel("GetVolumePathNamesForVolumeNameW");
        getType = (delegate* unmanaged<char*, uint>)api.Kernel("GetDriveTypeW");
    }

    internal static Inventory Read(WindowsApi api, string root)
    {
        var probe = new VolumeProbe(api, root);
        bool byName = probe.EnumerateNames(api);
        // Also catches RAM drives (including WinRE) and empty drive letters.
        bool byLetter = probe.AddLetters(api);
        if (probe.volumes.Count == 0)
            probe.issues.Add(new(State.Unknown,"Тома","Нет данных о томах.","Win32"));
        return new(probe.volumes,probe.issues,byName && byLetter && probe.pathsComplete);
    }

    private bool EnumerateNames(WindowsApi api)
    {
        var first = (delegate* unmanaged<char*, uint, nint>)api.Kernel("FindFirstVolumeW");
        var next = (delegate* unmanaged<nint, char*, uint, int>)api.Kernel("FindNextVolumeW");
        var close = (delegate* unmanaged<nint, int>)api.Kernel("FindVolumeClose");
        if (first == null || next == null || close == null)
            return Missing("FindFirstVolumeW / FindNextVolumeW / FindVolumeClose");

        const int capacity = 128; // Volume GUID names, not mount paths.
        char* buffer = stackalloc char[capacity];
        nint search = first(buffer, capacity);
        if (search == -1)
            return Error("FindFirstVolumeW", Marshal.GetLastSystemError());

        try
        {
            while (true)
            {
                string guid = new(buffer);
                string? letters = Letters(guid, out int pathError, out bool current);
                Show(letters ?? guid, guid, current);
                if (pathError != 0)
                {
                    pathsComplete = false;
                    Error("GetVolumePathNamesForVolumeNameW", pathError);
                }
                if (next(search, buffer, capacity) != 0) continue;
                int error = Marshal.GetLastSystemError();
                return error == 18 || Error("FindNextVolumeW", error); // ERROR_NO_MORE_FILES
            }
        }
        finally { close(search); }
    }

    private string? Letters(string guid, out int error, out bool current)
    {
        current = false;
        error = 0;
        if (getPaths == null) { error = 127; return null; }
        uint capacity = 512;
        for (int attempt = 0; attempt < 3; ++attempt)
        {
            char[] paths = new char[capacity];
            uint required;
            fixed (char* name = guid, buffer = paths)
            {
                if (getPaths(name, buffer, capacity, &required) == 0)
                {
                    error = Marshal.GetLastSystemError();
                    if (error != 234 || required <= capacity || required > 1_048_576)
                        return null; // ERROR_MORE_DATA or unavailable
                    capacity = required;
                    continue;
                }
            }

            error = 0;
            string? letters = null;
            // MULTI_SZ can also contain private directory names. Show only drive roots.
            foreach (var range in paths.AsSpan().Split('\0'))
            {
                ReadOnlySpan<char> path = paths.AsSpan()[range];
                if (path.IsEmpty) break;
                if (path.Length != 3 || path[1] != ':' || path[2] != '\\') continue;
                char drive = char.ToUpperInvariant(path[0]);
                if (drive is < 'A' or > 'Z') continue;
                seenLetters |= 1u << (drive - 'A');
                current |= path.Equals(currentRoot, StringComparison.OrdinalIgnoreCase);
                letters = letters is null ? path.ToString() : letters + " " + path.ToString();
            }
            return letters;
        }
        return null;
    }

    private bool AddLetters(WindowsApi api)
    {
        var logical = (delegate* unmanaged<uint>)api.Kernel("GetLogicalDrives");
        if (logical == null) return Missing("GetLogicalDrives");
        uint mask = logical();
        if (mask == 0) return Error("GetLogicalDrives", Marshal.GetLastSystemError());
        for (int i = 0; i < 26; ++i)
        {
            if ((mask & ~seenLetters & (1u << i)) == 0) continue;
            string root = $"{(char)('A' + i)}:\\";
            bool current = root.Equals(currentRoot, StringComparison.OrdinalIgnoreCase);
            fixed (char* p = root)
            {
                if (getType == null)
                {
                    Write(root, current, T("нет GetDriveTypeW, пропущен", "GetDriveTypeW unavailable, skipped"));
                    pathsComplete = false;
                    continue;
                }
                uint kind = getType(p);
                if (kind == 4) // DRIVE_REMOTE
                {
                    Write(root, current, T("сетевой, пропущен", "remote, skipped"), false);
                    continue;
                }
                if (kind is 0 or 1) // DRIVE_UNKNOWN / DRIVE_NO_ROOT_DIR
                {
                    Write(root, current, kind == 0
                        ? T("тип неизвестен, пропущен", "unknown type, skipped")
                        : T("корень тома недоступен", "root unavailable"));
                    continue;
                }
            }
            Show(root, root, current);
        }
        return true;
    }

    private void Show(string label, string root, bool current)
    {
        if (getSpace == null)
        {
            Write(label, current, T("нет GetDiskFreeSpaceExW", "GetDiskFreeSpaceExW unavailable"));
            return;
        }

        fixed (char* p = root)
        {
            ulong bytes, available;
            if (getSpace(p, &available, &bytes, null) == 0)
            {
                int code = Marshal.GetLastSystemError();
                Write(label, current, Reason(code));
                return;
            }
            string format = "";
            var info = (delegate* unmanaged<char*, char*, uint, uint*, uint*, uint*, char*, uint, int>)getInfo;
            if (info != null)
            {
                char* fs = stackalloc char[64];
                if (info(p,null,0,null,null,null,fs,64) != 0) format = new string(fs);
            }
            volumes.Add(new(root,label,current,bytes,available,format,null));
        }
    }

    private void Write(string label, bool current, string detail, bool local = true)
    {
        volumes.Add(new(label,label,current,null,null,"",detail,local));
    }

    internal static string Reason(int code) => $"Win32 {code} / " + (code switch
    {
        1 => T("функция не поддерживается", "invalid function"),
        2 or 3 or 15 => T("путь недоступен", "path unavailable"),
        5 => T("нет доступа", "access denied"),
        21 => T("устройство не готово", "device not ready"),
        23 => T("ошибка CRC", "CRC error"),
        32 => T("занято", "sharing violation"),
        50 => T("не поддерживается", "not supported"),
        127 => T("нет функции API", "API unavailable"),
        1005 => T("ФС не распознана", "unrecognized file system"),
        1117 => T("ошибка ввода-вывода", "I/O error"),
        4390 => T("перенаправление не проверяется", "redirect skipped"),
        _ => T("нет данных", "unavailable")
    });

    private bool Error(string name, int code)
    {
        issues.Add(new(State.Partial,name,Reason(code),"Win32"));
        return false;
    }

    private bool Missing(string name) => Error(name, 127);
}
