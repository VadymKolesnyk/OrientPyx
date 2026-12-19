using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Threading;

namespace LrCheck;

// The folder watch of LiveResults Client's «IOF XML» source (OEForm.cs): Filter = "*.xml", NotifyFilter = LastWrite,
// only the Changed event. Each scenario writes a file the way a program could, and counts what the watcher reports.
internal static class WatchCheck
{
    public static int Run(string folder)
    {
        Directory.CreateDirectory(folder);
        var events = new ConcurrentQueue<string>();
        using var watcher = new FileSystemWatcher(folder)
        {
            Filter = "*.xml",
            NotifyFilter = NotifyFilters.LastWrite,
            IncludeSubdirectories = false,
        };
        watcher.Changed += (_, e) => events.Enqueue(e.Name);
        watcher.EnableRaisingEvents = true;
        var body = Encoding.UTF8.GetBytes("<ResultList iofVersion=\"3.0\"/>");
        var path = Path.Combine(folder, "results.xml");
        var temp = path + ".tmp";

        int Count(string name, Action write)
        {
            Thread.Sleep(300);
            while (events.TryDequeue(out _)) { }
            write();
            Thread.Sleep(700);
            var n = events.Count;
            Console.WriteLine("  " + name + ": " + n + " Changed event(s)");
            return n;
        }

        Console.WriteLine("watching " + folder + " like LiveResults (Filter *.xml, NotifyFilter LastWrite, Changed)");
        File.Delete(path);
        var a = Count("temp + move, file absent (LiveResults deleted it)", () => { File.WriteAllBytes(temp, body); File.Move(temp, path, true); });
        var b = Count("temp + move over the existing file", () => { File.WriteAllBytes(temp, body); File.Move(temp, path, true); });
        File.Delete(path);
        var c = Count("temp + move + SetLastWriteTimeUtc, file absent", () => { File.WriteAllBytes(temp, body); File.Move(temp, path, true); File.SetLastWriteTimeUtc(path, DateTime.UtcNow); });
        var d = Count("temp + move + SetLastWriteTimeUtc, over the existing file", () => { File.WriteAllBytes(temp, body); File.Move(temp, path, true); File.SetLastWriteTimeUtc(path, DateTime.UtcNow); });
        File.Delete(path);
        var e2 = Count("write in place (MeOS), file absent", () => File.WriteAllBytes(path, body));
        var f = Count("write in place (MeOS), existing file", () => File.WriteAllBytes(path, body));
        File.Delete(path);
        return 0;
    }
}
