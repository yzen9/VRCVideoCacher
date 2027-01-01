using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Newtonsoft.Json.Linq;
using VRCVideoCacher.YTDL;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace VRCVideoCacher.Tests;

/// <summary>Everything except loopback goes to a dead proxy: tests never touch the network, and double as "offline".</summary>
internal sealed class Offline : IWebProxy
{
    public ICredentials? Credentials { get; set; }
    public Uri GetProxy(Uri destination) => new("http://127.0.0.1:1");
    public bool IsBypassed(Uri host) => host.IsLoopback;
}

internal static class Env
{
    public static readonly string Root = Directory.CreateTempSubdirectory("vvc-tests-").FullName;
    public static readonly string Cache = Path.Join(Root, "cache");
    public static readonly string Fake = Directory.CreateDirectory(Path.Join(Root, "fake")).FullName;
    public static readonly string Data = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VRCVideoCacher");

    [ModuleInitializer]
    public static void Init()
    {
        // The app keeps its data in a fixed place, so refuse to run over a real installation.
        var marker = Path.Join(Data, "vvc-tests");
        if (Directory.Exists(Data) && !File.Exists(marker))
            throw new InvalidOperationException($"{Data} belongs to a real installation");
        if (Directory.Exists(Data)) Directory.Delete(Data, true);
        Directory.CreateDirectory(Path.Join(Data, "Utils"));
        File.WriteAllText(marker, "");

        HttpClient.DefaultProxy = new Offline();
        Environment.SetEnvironmentVariable("FAKE_DIR", Fake);
        File.WriteAllText(Path.Join(Data, "Config.json"), new JObject
        {
            ["CachedAssetPath"] = Cache, ["PatchVrChat"] = false, ["PatchResonite"] = false,
            ["YtdlpUseCookies"] = false, ["CacheYouTube"] = false, ["YtdlpAllowVP9"] = true,
            ["AutoUpdateVrcVideoCacher"] = false, ["ErrorPopups"] = false,
        }.ToString());
        InstallFakeYtdlp();
    }

    public static void InstallFakeYtdlp()
    {
        var bin = Path.GetFullPath(Path.Join(AppContext.BaseDirectory, "../../../../FakeYtdlp/bin",
            AppContext.BaseDirectory.Contains("Release") ? "Release" : "Debug", "net10.0"));
        foreach (var f in Directory.GetFiles(bin, "yt-dlp*"))
            File.Copy(f, Path.Join(Data, "Utils", Path.GetFileName(f)), true);
    }

    public static void Mode(string mode) => Environment.SetEnvironmentVariable("FAKE_MODE", mode);
    public static string[] Calls() => File.Exists(Path.Join(Fake, "calls.log")) ? File.ReadAllLines(Path.Join(Fake, "calls.log")) : [];
    public static void ResetCalls() => File.Delete(Path.Join(Fake, "calls.log"));

    public static T Field<T>(Type type, string name) =>
        (T)type.GetField(name, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!.GetValue(null)!;
    public static void SetField(Type type, string name, object? value) =>
        type.GetField(name, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!.SetValue(null, value);
    public static object? Call(Type type, string name, params object?[] args)
    {
        try { return type.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!.Invoke(null, args); }
        catch (TargetInvocationException e) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException!).Throw(); throw; }
    }

    public static async Task<bool> Until(Func<bool> condition, int seconds)
    {
        for (var i = 0; i < seconds * 20; i++) { if (condition()) return true; await Task.Delay(50); }
        return condition();
    }
}

internal sealed class Server : IDisposable
{
    private readonly HttpListener _listener = new();
    public readonly string Url;
    public int Hits;
    public Server(Func<HttpListenerContext, Task> handle)
    {
        var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start(); var port = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
        Url = $"http://localhost:{port}/";
        _listener.Prefixes.Add(Url); _listener.Start();
        _ = Task.Run(async () =>
        {
            while (_listener.IsListening)
            {
                HttpListenerContext c;
                try { c = await _listener.GetContextAsync(); } catch { return; }
                Interlocked.Increment(ref Hits);
                _ = Task.Run(async () => { try { await handle(c); c.Response.Close(); } catch { try { c.Response.Abort(); } catch { } } });
            }
        });
    }
    public void Dispose() => _listener.Close();
}
