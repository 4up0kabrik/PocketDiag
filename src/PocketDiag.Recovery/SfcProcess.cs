using System.Diagnostics;
using System.Text;
using PocketDiag.Core;

namespace PocketDiag;

internal static class SfcProcess
{
    internal static Finding Verify(ProcessStartInfo start,string targetName,TimeSpan timeout,CancellationToken stop,Action<string> progress)
    {
        stop.ThrowIfCancellationRequested();
        using var child=new Process { StartInfo=start };
        if (!child.Start()) return Integrity.Unavailable("Запуск SFC не удался.");
        try
        {
            child.StandardInput.Close();
            var output=new Tail();
            var errors=new Tail();
            var drain=Task.WhenAll(output.Read(child.StandardOutput.BaseStream),errors.Read(child.StandardError.BaseStream));
            var watch=Stopwatch.StartNew();
            long last=-1;
            while (!child.WaitForExit(200))
            {
                if (stop.IsCancellationRequested || watch.Elapsed>=timeout)
                {
                    bool stopped=Stop(child);
                    string message=stop.IsCancellationRequested ? "Запрошена остановка." : "Истекло время проверки.";
                    return Incomplete(message+(stopped?" Проверка прервана.":" Завершение SFC не подтверждено. Проверьте процесс."));
                }
                long seconds=watch.ElapsedMilliseconds/1000;
                if (last!=seconds)
                {
                    last=seconds;
                    var percent=Integrity.Progress(output.Text());
                    progress($"SFC · {targetName} · {watch.Elapsed:mm\\:ss}"+(percent!=null?$" · {percent}%":""));
                }
            }
            if (!drain.Wait(3000)) return Incomplete("Не удалось прочитать ответ SFC полностью.");
            return Integrity.Result(output.Text()+" "+errors.Text(),child.ExitCode);
        }
        catch
        {
            if (!Stop(child)) return Incomplete("Связь с SFC потеряна. Завершение процесса не подтверждено.");
            throw;
        }
    }

    private static Finding Incomplete(string message)=>new(State.Partial,Integrity.Title,message,Integrity.Source);
    private static bool Stop(Process child)
    {
        try
        {
            if (!child.HasExited) child.Kill();
            return child.WaitForExit(3000);
        }
        catch(Exception) { return false; }
    }

    private sealed class Tail
    {
        private readonly byte[] tail=new byte[16384];
        private int length;
        public async Task Read(Stream stream)
        {
            byte[] buffer=new byte[2048];
            int count;
            while ((count=await stream.ReadAsync(buffer).ConfigureAwait(false))>0)
            {
                lock(tail)
                {
                    int drop=Math.Max(0,length+count-tail.Length);
                    if ((drop&1)!=0) drop++; // preserve UTF-16 boundaries across odd-sized reads
                    if (drop!=0) { Array.Copy(tail,drop,tail,0,length-drop); length-=drop; }
                    Array.Copy(buffer,0,tail,length,count);
                    length+=count;
                }
            }
        }
        public string Text()
        {
            lock(tail)
            {
                // SFC normally writes UTF-16LE to redirected handles. Samples can split a code unit.
                if (tail.AsSpan(0,length).Contains((byte)0) || length>=2 && tail[0]==255 && tail[1]==254)
                    return Encoding.Unicode.GetString(tail,0,length&~1);
                return Encoding.UTF8.GetString(tail,0,length);
            }
        }
    }
}
