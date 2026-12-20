using System.Runtime.InteropServices;
using System.Text;

namespace PocketDiag;

internal static partial class Terminal
{
    internal static bool Ascii { get; set; }
    internal static string T(string ru, string en) => Ascii ? en : ru;

    // Write UTF-16 directly to the console. Never change the user's code page.
    // For redirected output, write UTF-8 without a BOM.
    private static readonly nint Output = GetStdHandle(-11);
    private static readonly bool ConsoleMode = GetConsoleMode(Output, out _) != 0;

    internal static unsafe string? Read()
    {
        nint input = GetStdHandle(-10);
        if (GetConsoleMode(input,out _) == 0) return Console.ReadLine()?.Trim();
        char* text = stackalloc char[1024];
        if (ReadConsoleW(input,text,1024,out uint n,0) == 0 || n == 0) return null;
        return new string(text,0,(int)n).Trim();
    }

    [LibraryImport("kernel32.dll")]
    private static unsafe partial int ReadConsoleW(nint handle, char* text, uint length, out uint read, nint reserved);

    internal static unsafe void Line(string value)
    {
        string text = value + "\r\n";
        if (ConsoleMode)
        {
            fixed (char* p = text)
            {
                int offset=0;
                while (offset<text.Length)
                {
                    if (WriteConsoleW(Output, p+offset, (uint)(text.Length-offset), out uint written, 0)==0 || written==0)
                        throw new IOException();
                    offset+=(int)written;
                }
                return;
            }
        }
        byte[] data = Encoding.UTF8.GetBytes(text);
        fixed (byte* p = data)
        {
            int offset=0;
            while (offset<data.Length)
            {
                if (WriteFile(Output, p+offset, (uint)(data.Length-offset), out uint written, 0)==0 || written==0)
                    throw new IOException();
                offset+=(int)written;
            }
        }
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetStdHandle(int handle);
    [LibraryImport("kernel32.dll")]
    private static partial int GetConsoleMode(nint handle, out uint mode);
    [LibraryImport("kernel32.dll")]
    private static unsafe partial int WriteConsoleW(nint handle, char* text, uint length, out uint written, nint reserved);
    [LibraryImport("kernel32.dll")]
    private static unsafe partial int WriteFile(nint handle, byte* bytes, uint length, out uint written, nint overlapped);
}
