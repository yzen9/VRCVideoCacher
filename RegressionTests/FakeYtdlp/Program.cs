// Stand-in for yt-dlp. Behaviour comes from FAKE_MODE, inherited from the test process.
using System.Text.RegularExpressions;
var mode = Environment.GetEnvironmentVariable("FAKE_MODE") ?? "";
var dir = Environment.GetEnvironmentVariable("FAKE_DIR")!;
var line = Environment.CommandLine;
void Log(string what)
{
    for (var i = 0; i < 50; i++)
        try { File.AppendAllText(Path.Join(dir, "calls.log"), $"{DateTime.UtcNow.Ticks}|{Environment.ProcessId}|{what}|{line}\n"); return; }
        catch (IOException) { Thread.Sleep(10); }
}
var idx = Array.IndexOf(args, "-o");
var output = idx >= 0 ? args[idx + 1] : null;
Log("start");
try
{
    if (args.Contains("--version")) { Console.WriteLine("1"); return 0; }
    if (args.Contains("-j")) { Console.WriteLine("""{"id":"AAAAAAAAAAA","duration":60,"title":"t"}"""); return 0; }
    if (args.Contains("-J"))
    {
        foreach (var f in Directory.GetFiles(dir, "*.json"))
            if (line.Contains(Path.GetFileNameWithoutExtension(f))) { Console.WriteLine(File.ReadAllText(f)); return 0; }
        Console.Error.WriteLine("ERROR: no fixture"); return 1;
    }
    if (args.Contains("--get-url") && mode == "fallback")
    {
        if (line.Contains("web_embedded")) { Console.WriteLine(Environment.GetEnvironmentVariable("FAKE_URL")); return 0; }
        Console.Error.WriteLine("ERROR: [youtube] Requested format is not available"); return 1;
    }
    if (args.Contains("--get-url")) { Console.WriteLine("http://localhost/direct.mp4"); return 0; }
    if (output != null)
    {
        if (mode == "hang") { File.WriteAllText(output + ".part", "partial"); Thread.Sleep(60_000); }
        if (mode == "fail") { File.WriteAllText(output + ".part", "partial"); Console.Error.WriteLine("ERROR: network"); return 1; }
        if (mode == "slow") Thread.Sleep(6000);
        if (mode == "spam") for (var i = 0; i < 2000; i++) Console.Error.WriteLine("WARNING: [generic] fragment retry, some warning text that fills the pipe " + i);
        File.WriteAllText(output, "video");
    }
    return 0;
}
finally { Log("end"); }
