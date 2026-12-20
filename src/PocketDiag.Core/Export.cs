using System.Text;

namespace PocketDiag.Core;

public static class Export
{
    public static bool ValidPath(string path,bool json=false)
    {
        if (path.Length is < 8 or > 245 || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
            path[2] != '\\' || !path.EndsWith(json ? ".json" : ".txt",StringComparison.OrdinalIgnoreCase)) return false;
        foreach (string part in path[3..].Split('\\'))
        {
            if (part.Length == 0 || part.EndsWith(' ') || part.EndsWith('.') ||
                part.IndexOfAny([':', '/', '*', '?', '"', '<', '>', '|']) >= 0 || part.Any(char.IsControl)) return false;
            string stem = part.Split('.')[0].Trim().ToUpperInvariant();
            if (stem is "" or "CON" or "PRN" or "NUL" or "AUX" or "CONIN$" or "CONOUT$" ||
                (stem.Length == 4 && (stem.StartsWith("COM",StringComparison.Ordinal) ||
                stem.StartsWith("LPT",StringComparison.Ordinal)) && "0123456789¹²³".Contains(stem[3]))) return false;
        }
        return true;
    }

    public static void Write(Stream destination, string report,bool json=false)
    {
        using var writer = new StreamWriter(destination,new UTF8Encoding(!json),1024,true);
        writer.Write(report);
    }

    public static void SaveNew(string path, string report, Host host,bool json=false)
    {
        if (!ValidPath(path,json)) throw new ArgumentException("Проверьте полный путь и расширение файла отчёта.");
        if (host.Recovery && path.StartsWith(host.Root,StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Укажите постоянный носитель вместо RAM-диска WinRE.");
        var drive = new DriveInfo(path[..3]);
        if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new ArgumentException("Выберите локальный или съёмный накопитель.");
        var directory = path[..3];
        foreach (var component in path[3..].Split('\\')[..^1])
        {
            directory = Path.Combine(directory,component);
            var dir = new DirectoryInfo(directory);
            if (!dir.Exists || dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new ArgumentException("Нужна существующая папка без перенаправлений.");
        }
        using var stream = new FileStream(path, FileMode.CreateNew,FileAccess.Write,FileShare.None);
        Write(stream, report,json);
    }
}
