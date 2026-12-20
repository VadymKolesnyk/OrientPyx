// OrientPyx test runner: builds the tests solution and runs the tests under the shared build lock, printing only what
// matters — compile errors, the failed tests (message, stack, the test's own output) and a summary. Full logs, TRX files
// and timings.csv (seconds per test class) go to artifacts/test-runs/<time>/.
//
// A .NET file-based app: it needs only the .NET 10 SDK — no PowerShell, no Python — so it runs the same on Windows and
// macOS. Start it through a wrapper: scripts/test.sh (bash / zsh / Git Bash) or scripts/test.ps1 (PowerShell).
//
//   scripts/test.sh SheetSelection Undo   tests whose full name contains either word (FullyQualifiedName~word);
//                                         a word holding = ~ ! & | ( ) is passed as a raw dotnet test filter
//   scripts/test.sh --full                the whole suite: one build, then the shards below in parallel processes
//   scripts/test.sh --build               build only;   --no-build   skips the build
//
// Two kinds of lock, so several sessions can test at once:
// - the build lock, the named mutex Global\OrientPyxBuildLock (the one scripts/locked-build.ps1 and scripts/run.ps1
//   take), is held only for the build and for copying the test binaries out of bin/ — a few seconds to a minute;
// - a test slot, Global\OrientPyxTestSlot-<n> (n = 1..HostSlots), is held for the whole run: the tests run from the
//   slot's own copy, artifacts/test-hosts/<n>/, so another session's build never rewrites a DLL under a running test
//   host, and up to HostSlots runs go side by side. A copy updates only the files that changed since the slot's last run.
//
// The wrappers run a copy of this file in <temp>/orientpyx-test-runner/<content hash>/: `dotnet run` compiles it once (a
// few seconds) and reuses the build, and an edited version builds beside a run that still holds the old one (rebuilding
// in place would fail with "test.dll … being used by another process"). The repository is found from the working
// directory, which the wrappers set to the repo root.

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

Console.OutputEncoding = new UTF8Encoding(false);
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

var repo = FindRepo();
var solution = Path.Combine(repo, "tests", "OrientPyx.Tests.slnx");
var testBin = Path.Combine(repo, "tests", "OrientPyx.Tests", "bin", "Debug", "net10.0");

// Test runs that may go at once, each from its own copy of the test binaries (≈0.7 GB each). Several full runs at once
// share the cores (see the shards below), so they take longer each — but a short run never waits for a long one.
const int HostSlots = 3;

// The full run's shards: the slowest classes (timings.csv of a --full run) split off so the four take about as long;
// every test lands in exactly one shard (ui-1 = uiHeavy, core-1 = coreHeavy, ui-2 / core-2 = the other UI / core
// classes). Each test process has its own data root (%TEMP%/OrientPyx.Tests/<time>-<pid>). On 8 logical cores more
// processes only slow each other down (two shards ran each test ~1.3x slower than alone; four: 5.5 min against 11-13
// min in one process).
string[] uiHeavy = ["Ui.UndoTests.", "Ui.SheetSelectionMemoryTests.", "Ui.ParticipantsReloadMemoryTests.",
    "Ui.SheetArrowScrollTests."];
// core-1 takes three UI classes too: its own heavy tests got lighter (every UI class is in one xunit collection, so
// they run one at a time in any process).
string[] coreHeavy = ["Core.OutputsTests.", "Core.DisciplineSweepTests.", "Core.Network.", "Core.ArchiveRoundTripTests.",
    "Ui.SheetSelectionTests.", "Ui.RelayCellsRefreshUiTests.", "Ui.HeadlessWorkflowTests."];
List<(string Name, string Filter)> shards =
[
    ("ui-1", AnyOf(uiHeavy)),
    ("ui-2", "FullyQualifiedName~OrientPyx.Tests.Ui.&" + NoneOf(uiHeavy) + "&" + NoneOf(coreHeavy)),
    ("core-1", AnyOf(coreHeavy)),
    ("core-2", "FullyQualifiedName!~OrientPyx.Tests.Ui.&" + NoneOf(coreHeavy)),
];

bool full = false, buildOnly = false, noBuild = false;
var names = new List<string>();
foreach (var a in args)
{
    if (!a.StartsWith('-'))
    {
        names.Add(a);
        continue;
    }
    switch (a.TrimStart('-').ToLowerInvariant())
    {
        case "full": full = true; break;
        case "build" or "build-only" or "buildonly": buildOnly = true; break;
        case "no-build" or "nobuild": noBuild = true; break;
        default: Console.WriteLine($"Unknown option {a}"); return 2;
    }
}
if (!full && !buildOnly && names.Count == 0)
{
    Console.WriteLine("Usage: scripts/test.sh <name>... | --full | --build   [--no-build]");
    return 2;
}

var total = Stopwatch.StartNew();

// Synchronous on the main thread throughout: a mutex is released by the thread that took it.
// A test slot first (a build-only run needs none), then the build lock for the build and the copy only.
var (slotMutex, slot) = buildOnly ? ((Mutex?)null, 0) : TakeSlot();
var hostDir = Path.Combine(repo, "artifacts", "test-hosts", slot.ToString(CultureInfo.InvariantCulture));
var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
var runDir = Path.Combine(repo, "artifacts", "test-runs", stamp);
if (Directory.Exists(runDir))
    runDir += "-" + slot.ToString(CultureInfo.InvariantCulture);   // another session started in the same second
Directory.CreateDirectory(runDir);
try
{
    var prepared = Prepare();
    return prepared != 0 || buildOnly ? prepared : Run();
}
finally
{
    slotMutex?.ReleaseMutex();
    slotMutex?.Dispose();
}

// Takes the first free test slot; when all are busy, waits for one (polling: waiting on several named mutexes at once
// is not supported on macOS / Linux).
(Mutex Mutex, int Slot) TakeSlot()
{
    var slots = Enumerable.Range(1, HostSlots).Select(n => new Mutex(false, $@"Global\OrientPyxTestSlot-{n}")).ToArray();
    var waiting = false;
    while (true)
    {
        for (var i = 0; i < slots.Length; i++)
        {
            if (!Take(slots[i]))
                continue;
            for (var j = 0; j < slots.Length; j++)
                if (j != i)
                    slots[j].Dispose();
            if (waiting)
                Console.WriteLine($"Got test slot {i + 1} after {Span(total.Elapsed)}");
            return (slots[i], i + 1);
        }
        if (!waiting)
        {
            Console.WriteLine($"Waiting for a free test slot (all {HostSlots} are running tests)...");
            waiting = true;
        }
        Thread.Sleep(1000);
    }
}

// Under the build lock: builds the tests solution and copies its output into the slot.
int Prepare()
{
    using var buildLock = new Mutex(false, @"Global\OrientPyxBuildLock");
    var waitWatch = Stopwatch.StartNew();
    if (!Take(buildLock))
    {
        Console.WriteLine("Waiting for the build lock (another session is building)...");
        Take(buildLock, Timeout.Infinite);
        Console.WriteLine($"Got the build lock after {Span(waitWatch.Elapsed)}");
    }
    try
    {
        // ── Build
        if (!noBuild)
        {
            var watch = Stopwatch.StartNew();
            var buildLog = Path.Combine(runDir, "build.log");
            var (code, output) = Capture("dotnet",
                ["build", solution, "-nologo", "-v", "q", "-clp:ErrorsOnly;NoSummary", $"-flp:logfile={buildLog};verbosity=minimal"]);
            if (code != 0)
            {
                var errors = output.Where(l => l.Contains(": error "))
                    .Select(l => Rel(Regex.Replace(l, @"\s+\[[^\]]+\]\s*$", "")).Trim()).Distinct().ToList();
                Console.WriteLine($"BUILD FAILED ({Span(watch.Elapsed)}), {errors.Count} error(s):");
                foreach (var l in errors.Count == 0 ? output.TakeLast(30) : errors.Take(40))
                    Console.WriteLine("  " + l);
                if (errors.Count > 40)
                    Console.WriteLine($"  ... {errors.Count - 40} more in {Rel(buildLog)}");
                return 1;
            }
            Console.WriteLine($"Build OK ({Span(watch.Elapsed)})");
        }
        if (buildOnly)
            return 0;

        if (!File.Exists(Path.Combine(testBin, "OrientPyx.Tests.dll")))
        {
            Console.WriteLine($"No test build in {Rel(testBin)}: run without --no-build.");
            return 1;
        }
        var copyWatch = Stopwatch.StartNew();
        try
        {
            var copied = Mirror(testBin, hostDir);
            if (copied > 0)
                Console.WriteLine($"Test slot {slot}: {copied} file(s) copied ({Span(copyWatch.Elapsed)})");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or AggregateException)
        {
            Console.WriteLine($"Copying the test build into {Rel(hostDir)} failed (a test host left by a killed run?): "
                + (e is AggregateException agg ? agg.InnerExceptions[0].Message : e.Message));
            return 1;
        }
        return 0;
    }
    finally
    {
        buildLock.ReleaseMutex();
    }
}

int Run()
{

    // ── Test runs, one process per shard, in parallel
    List<(string Name, string Filter)> runs = full
        ? shards
        : [("tests", string.Join("|", names.Select(n => Regex.IsMatch(n, "[=~!&|()]") ? n : "FullyQualifiedName~" + n)))];
    var finished = new ConcurrentDictionary<string, TimeSpan>();
    var started = new List<(string Name, string Filter, Process Proc, StreamWriter Log, Stopwatch Watch)>();
    foreach (var (name, filter) in runs)
    {
        var log = new StreamWriter(Path.Combine(runDir, name + ".log"), false, new UTF8Encoding(false));
        var watch = Stopwatch.StartNew();
        var proc = Start("dotnet",
            ["test", Path.Combine(hostDir, "OrientPyx.Tests.dll"), "--nologo", "--filter", filter, "--results-directory", runDir,
             "--logger", $"trx;LogFileName={name}.trx", "--logger", "console;verbosity=minimal"],
            line => { lock (log) log.WriteLine(line); },
            () => finished[name] = watch.Elapsed);
        started.Add((name, filter, proc, log, watch));
    }
    foreach (var s in started)
    {
        s.Proc.WaitForExit();
        lock (s.Log) s.Log.Dispose();
    }

    // ── Report from the TRX files
    XNamespace ns = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";
    var exit = 0;
    var failed = new List<(string Shard, XElement Result, double Seconds)>();
    var timings = new List<(string Shard, string Class, double Seconds)>();
    foreach (var s in started)
    {
        var elapsed = finished.TryGetValue(s.Name, out var e) ? e : s.Watch.Elapsed;
        var trx = Path.Combine(runDir, s.Name + ".trx");
        var logPath = Path.Combine(runDir, s.Name + ".log");
        var logLines = File.Exists(logPath) ? File.ReadAllLines(logPath) : [];
        if (!File.Exists(trx))
        {
            exit = 1;
            if (logLines.Any(l => l.Contains("No test matches the given testcase filter")))
                Console.WriteLine($"{s.Name}: no test matches {s.Filter}");
            else
            {
                Console.WriteLine($"{s.Name}: no TRX (test host crashed?) after {Span(elapsed)}, end of {Rel(logPath)}:");
                foreach (var l in logLines.TakeLast(30))
                    Console.WriteLine("  " + l);
            }
            continue;
        }
        var doc = XDocument.Load(trx);
        var counters = doc.Root!.Element(ns + "ResultSummary")?.Element(ns + "Counters");
        int Count(string attribute) => int.TryParse(counters?.Attribute(attribute)?.Value, out var n) ? n : 0;
        var results = doc.Root.Element(ns + "Results")?.Elements(ns + "UnitTestResult").ToList() ?? [];
        if (results.Count == 0)
        {
            exit = 1;   // a mistyped name must not read as a pass
            Console.WriteLine($"{s.Name}: no test matches {s.Filter}");
            continue;
        }
        var skipped = results.Count(r => (string?)r.Attribute("outcome") == "NotExecuted");
        Console.WriteLine($"{s.Name}: {Count("passed")} passed, {Count("failed")} failed, {skipped} skipped ({Span(elapsed)})");
        if (Count("failed") > 0 || Count("error") > 0)
            exit = 1;
        else if (s.Proc.ExitCode != 0)
        {
            exit = 1;
            Console.WriteLine($"  exit code {s.Proc.ExitCode} with no failed test — end of {Rel(logPath)}:");
            foreach (var l in logLines.TakeLast(15))
                Console.WriteLine("    " + l);
        }
        foreach (var r in results)
        {
            var seconds = TimeSpan.TryParse((string?)r.Attribute("duration"), CultureInfo.InvariantCulture, out var d) ? d.TotalSeconds : 0;
            var method = Regex.Replace((string?)r.Attribute("testName") ?? "", @"\(.*$", "");
            var dot = method.LastIndexOf('.');
            timings.Add((s.Name, dot > 0 ? method[..dot] : method, seconds));
            if ((string?)r.Attribute("outcome") == "Failed")
                failed.Add((s.Name, r, seconds));
        }
    }

    foreach (var (shard, r, seconds) in failed)
    {
        Console.WriteLine();
        Console.WriteLine($"FAILED {(string?)r.Attribute("testName")}  [{shard}, {seconds:0.0} s]");
        var output = r.Element(ns + "Output");
        if (output?.Element(ns + "ErrorInfo") is { } info)
        {
            foreach (var l in Lines(info.Element(ns + "Message")?.Value).Take(15))
                Console.WriteLine("  " + l);
            foreach (var l in Lines(info.Element(ns + "StackTrace")?.Value).Where(l => l.Contains("OrientPyx")).Take(6))
                Console.WriteLine("  " + Rel(l.Trim()));
        }
        var stdout = Lines(output?.Element(ns + "StdOut")?.Value);
        if (stdout.Count > 0)
        {
            Console.WriteLine("  output" + (stdout.Count > 20 ? $" (last 20 of {stdout.Count} lines)" : "") + ":");
            foreach (var l in stdout.TakeLast(20))
                Console.WriteLine("    " + l);
        }
    }

    if (timings.Count > 0)
    {
        var byClass = timings.GroupBy(t => (t.Shard, t.Class))
            .Select(g => (g.Key.Shard, g.Key.Class, Seconds: g.Sum(t => t.Seconds), Tests: g.Count()))
            .OrderByDescending(c => c.Seconds).ToList();
        File.WriteAllLines(Path.Combine(runDir, "timings.csv"),
            ["Shard,Class,Seconds,Tests", .. byClass.Select(c => $"{c.Shard},{c.Class},{c.Seconds:0.000},{c.Tests}")]);
        if (full)
        {
            Console.WriteLine();
            Console.WriteLine("Slowest classes:");
            foreach (var c in byClass.Take(8))
                Console.WriteLine($"  {c.Shard,-7}{c.Seconds,7:0.0} s  {c.Class.Replace("OrientPyx.Tests.", "")} ({c.Tests})");
        }
    }

    Console.WriteLine();
    Console.WriteLine($"{(exit == 0 ? "PASSED" : "FAILED")} in {Span(total.Elapsed)}; logs: {Rel(runDir)}");
    return exit;
}

Process Start(string file, IEnumerable<string> arguments, Action<string> onLine, Action? onExit = null)
{
    var info = new ProcessStartInfo(file)
    {
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        WorkingDirectory = repo,
    };
    foreach (var a in arguments)
        info.ArgumentList.Add(a);
    var process = new Process { StartInfo = info, EnableRaisingEvents = true };
    process.OutputDataReceived += (_, e) => { if (e.Data is not null) onLine(e.Data); };
    process.ErrorDataReceived += (_, e) => { if (e.Data is not null) onLine(e.Data); };
    if (onExit is not null)
        process.Exited += (_, _) => onExit();
    process.Start();
    process.BeginOutputReadLine();
    process.BeginErrorReadLine();
    return process;
}

(int Code, List<string> Lines) Capture(string file, IEnumerable<string> arguments)
{
    var lines = new List<string>();
    using var process = Start(file, arguments, l => { lock (lines) lines.Add(l); });
    process.WaitForExit();   // also waits for the redirected output to drain
    return (process.ExitCode, lines);
}

string Rel(string text) => text.Replace(repo + Path.DirectorySeparatorChar, "");

static bool Take(Mutex mutex, int timeout = 0)
{
    try
    {
        return mutex.WaitOne(timeout);
    }
    catch (AbandonedMutexException)
    {
        return true;   // its holder died; the mutex is ours now
    }
}

// Makes target an exact copy of source: copies the files missing there or differing in size or time, deletes the rest.
static int Mirror(string source, string target)
{
    var comparer = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
    var files = Directory.GetFiles(source, "*", SearchOption.AllDirectories);
    var wanted = new HashSet<string>(files.Select(f => Path.GetRelativePath(source, f)), comparer);
    var copied = 0;
    Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = 8 }, file =>
    {
        var from = new FileInfo(file);
        var to = new FileInfo(Path.Combine(target, Path.GetRelativePath(source, file)));
        if (to.Exists && to.Length == from.Length && to.LastWriteTimeUtc == from.LastWriteTimeUtc)
            return;
        Directory.CreateDirectory(to.DirectoryName!);
        File.Copy(from.FullName, to.FullName, true);
        File.SetLastWriteTimeUtc(to.FullName, from.LastWriteTimeUtc);
        Interlocked.Increment(ref copied);
    });
    foreach (var file in Directory.GetFiles(target, "*", SearchOption.AllDirectories))
        if (!wanted.Contains(Path.GetRelativePath(target, file)))
            File.Delete(file);
    return copied;
}

static List<string> Lines(string? text) =>
    string.IsNullOrWhiteSpace(text) ? [] : text.Trim().Split('\n').Select(l => l.TrimEnd('\r')).ToList();

static string Span(TimeSpan t) =>
    t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} m {t.Seconds:00} s" : $"{t.TotalSeconds:0.0} s";

static string AnyOf(IEnumerable<string> classes) =>
    string.Join("|", classes.Select(c => "FullyQualifiedName~OrientPyx.Tests." + c));

static string NoneOf(IEnumerable<string> classes) =>
    string.Join("&", classes.Select(c => "FullyQualifiedName!~OrientPyx.Tests." + c));

static string FindRepo()
{
    var starts = new[] { Directory.GetCurrentDirectory(), AppContext.GetData("EntryPointFileDirectoryPath") as string };
    foreach (var start in starts)
        for (var dir = start is null ? null : new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "tests", "OrientPyx.Tests.slnx")))
                return dir.FullName;
    throw new InvalidOperationException("Run from inside the OrientPyx checkout (tests/OrientPyx.Tests.slnx not found).");
}
