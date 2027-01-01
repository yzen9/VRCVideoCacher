using System.Diagnostics;
using Newtonsoft.Json.Linq;
using VRCVideoCacher.Models;
using VRCVideoCacher.Services;
using VRCVideoCacher.Utils;
using VRCVideoCacher.YTDL;
using VRCVideoCacher.YTDL.SiteHandlers.Sites;
using Xunit;
namespace VRCVideoCacher.Tests;
public class AppTests
{
    private static VideoInfo Info(string url, string id, UrlType t, DownloadFormat f = DownloadFormat.MP4) => new() { VideoUrl = url, VideoId = id, UrlType = t, DownloadFormat = f };
    private static Task<bool> Download(string method, VideoInfo i) => (Task<bool>)Env.Call(typeof(VideoDownloader), method, i)!;
    private static string Cached(string f) => Path.Join(CacheManager.CachePath, f);
    private static void EmptyCache() { CacheManager.ClearCache(); foreach (var f in Directory.GetFiles(CacheManager.CachePath)) File.Delete(f); }

    [Fact] public async Task ToolChecksSurviveBeingOffline()
    {
        await YtdlManager.TryDownloadYtdlp(); await YtdlManager.TryDownloadDeno(); await YtdlManager.TryDownloadFfmpeg();
    }
    [Fact] public async Task UpdateCheckSurvivesBeingOffline() => await Updater.CheckForUpdates();

    [Fact] public async Task BrokenConfigIsKept()
    {
        var path = Path.Join(Env.Data, "Config.json"); var good = File.ReadAllText(path);
        const string typo = "{ \"CacheMaxSizeInGb\": 42.0, \"CacheYouTube\": true \"CacheOnly\": false }";
        try
        {
            File.WriteAllText(path, typo);
            using var p = Process.Start(new ProcessStartInfo(Path.Join(AppContext.BaseDirectory, "../../../../Host/bin", AppContext.BaseDirectory.Contains("Release") ? "Release" : "Debug", "net10.0", "VRCVideoCacher.Host.exe")))!;
            await p.WaitForExitAsync(); Assert.Equal(0, p.ExitCode);
            Assert.NotEqual(typo, File.ReadAllText(path));
            Assert.Contains(Directory.GetFiles(Env.Data), f => File.ReadAllText(f) == typo);
        }
        finally { File.WriteAllText(path, good); }
    }

    [Fact] public async Task SlowDirectDownloadIsNotCutOff()
    {
        // The default HttpClient timeout is 100 s; 2 s here stands in for it.
        Env.Field<HttpClient>(typeof(VideoDownloader), "HttpClient").Timeout = TimeSpan.FromSeconds(2);
        using var s = new Server(async c => { c.Response.ContentLength64 = 5000; for (var i = 0; i < 5; i++) { await c.Response.OutputStream.WriteAsync(new byte[1000]); await c.Response.OutputStream.FlushAsync(); await Task.Delay(800); } });
        Assert.True(await Download("DownloadVideoWithId", Info(s.Url + "a.mp4", "slowpypy", UrlType.PyPyDance)));
        Assert.Equal(5000, new FileInfo(Cached("slowpypy.mp4")).Length);
    }

    [Fact] public void EvictionSkipsAFileThatIsBeingPlayed()
    {
        ConfigManager.Config.CacheMaxSizeInGb = 0; EmptyCache();
        foreach (var (n, age) in new[] { ("old.mp4", 3), ("mid.mp4", 2) }) { File.WriteAllBytes(Cached(n), new byte[1000]); File.SetLastWriteTimeUtc(Cached(n), DateTime.UtcNow.AddDays(-age)); CacheManager.AddToCache(n); }
        using (new FileStream(Cached("old.mp4"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) // how EmbedIO opens it
        {
            ConfigManager.Config.CacheMaxSizeInGb = 2500f / (1024 * 1024 * 1024);
            File.WriteAllBytes(Cached("new.mp4"), new byte[1000]);
            CacheManager.AddToCache("new.mp4");
        }
        Assert.False(File.Exists(Cached("mid.mp4"))); Assert.True(File.Exists(Cached("new.mp4")));
        Assert.True(CacheManager.GetCachedAssets().ContainsKey("old.mp4"));
        ConfigManager.Config.CacheMaxSizeInGb = 0;
        using (new FileStream(Cached("old.mp4"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            CacheManager.DeleteCacheItem("old.mp4"); CacheManager.ClearCache();
            Assert.Equal(["old.mp4"], CacheManager.GetCachedAssets().Keys);
        }
        ConfigManager.Config.CacheMaxSizeInGb = 10;
    }

    [Fact] public async Task FailedYtdlpUpdateKeepsTheWorkingOne()
    {
        using var s = new Server(async c => { c.Response.ContentLength64 = 100_000; await c.Response.OutputStream.WriteAsync(new byte[500]); await c.Response.OutputStream.FlushAsync(); await Task.Delay(100); c.Response.Abort(); });
        var before = File.ReadAllBytes(YtdlManager.YtdlPath);
        try
        {
            await (Task)Env.Call(typeof(YtdlManager), "DownloadYtdl", new GitHubRelease { name = "new", tag_name = "sabr", assets = [new Asset { name = "yt-dlp.exe", browser_download_url = s.Url }] })!;
            Assert.Equal(before.Length, new FileInfo(YtdlManager.YtdlPath).Length);
        }
        finally { Env.InstallFakeYtdlp(); }
    }

    [Fact] public async Task PlayingACachedVideoProtectsItFromEviction()
    {
        ConfigManager.Config.CacheMaxSizeInGb = 0; EmptyCache();
        foreach (var (n, age) in new[] { ("favourite01.mp4", 3), ("other000001.mp4", 2) }) { File.WriteAllBytes(Cached(n), new byte[1000]); File.SetLastWriteTimeUtc(Cached(n), DateTime.UtcNow.AddDays(-age)); CacheManager.AddToCache(n); }
        API.WebServer.Init(); await Task.Delay(500);
        using var http = new HttpClient();
        Assert.Contains("favourite01.mp4", await http.GetStringAsync("http://localhost:9696/api/getvideo?avpro=false&url=" + Uri.EscapeDataString("https://www.youtube.com/watch?v=favourite01")));
        ConfigManager.Config.CacheMaxSizeInGb = 2500f / (1024 * 1024 * 1024);
        File.WriteAllBytes(Cached("new.mp4"), new byte[1000]); CacheManager.AddToCache("new.mp4");
        ConfigManager.Config.CacheMaxSizeInGb = 10;
        Assert.True(File.Exists(Cached("favourite01.mp4")), "the video that was just played was evicted");
        Assert.False(File.Exists(Cached("other000001.mp4")));
    }

    [Fact] public async Task PlaybackDoesNotWaitForADownloadWithoutCookies()
    {
        Env.Mode("slow"); Env.ResetCalls();
        var dl = Download("DownloadYouTubeVideo", Info("https://www.youtube.com/watch?v=AAAAAAAAAAA", "AAAAAAAAAAA", UrlType.YouTube));
        Assert.True(await Env.Until(() => Env.Calls().Any(l => l.Contains("|start|") && l.Contains(" -o ")), 15));
        var sw = Stopwatch.StartNew();
        await VideoId.GetUrl(Info("https://www.youtube.com/watch?v=BBBBBBBBBBB", "BBBBBBBBBBB", UrlType.YouTube), true);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"waited {sw.Elapsed.TotalSeconds:0.0} s"); await dl;
    }

    [Fact] public async Task FailedDownloadLeavesNothingInTemp()
    {
        Env.Mode("fail");
        var before = Directory.GetDirectories(Path.GetTempPath(), "VRCVideoCacher-*");
        Assert.False(await Download("DownloadVRDancingVideoWithId", Info("https://na2.vrdancing.club/1/", "vrdfail", UrlType.VRDancing)));
        Assert.Empty(Directory.GetDirectories(Path.GetTempPath(), "VRCVideoCacher-*").Except(before));
    }

    [Fact] public async Task ChattyYtdlpDoesNotBlockTheQueue()
    {
        Env.Mode("spam");
        var t = Download("DownloadVRDancingVideoWithId", Info("https://na2.vrdancing.club/2/", "vrdspam", UrlType.VRDancing));
        var done = await Task.WhenAny(t, Task.Delay(15000)) == t;
        foreach (var p in Process.GetProcessesByName("yt-dlp")) if (!done) p.Kill();
        Assert.True(done, "yt-dlp is stuck on a full stderr pipe");
    }

    [Fact] public void UpdatedStubDoesNotReplaceTheOriginalBackup()
    {
        var dir = Directory.CreateDirectory(Path.Join(Env.Root, "Tools")).FullName; var exe = Path.Join(dir, "yt-dlp.exe"); var bak = exe + ".bkp";
        File.WriteAllText(exe, "VRChat's yt-dlp");
        Assert.True((bool)Env.Call(typeof(FileTools), "BackupAndReplaceYtdl", exe, bak, false)!);
        // The app was killed before it could restore, then updated to a version with a different stub.
        File.SetAttributes(exe, FileAttributes.Normal); File.WriteAllText(exe, "previous stub"); File.SetAttributes(exe, FileAttributes.ReadOnly);
        Assert.True((bool)Env.Call(typeof(FileTools), "BackupAndReplaceYtdl", exe, bak, false)!);
        Env.Call(typeof(FileTools), "RestoreYtdl", exe, bak);
        Assert.Equal("VRChat's yt-dlp", File.ReadAllText(exe));
    }

    [Fact] public async Task PyPyDanceErrorIsNotAVideoId()
    {
        using var s = new Server(c => { c.Response.StatusCode = 503; return Task.CompletedTask; });
        var url = s.Url + "video?id=5";
        var info = await new PyPyDanceHandler().GetVideoInfo(url, new Uri(url), true);
        Assert.Null(info);
    }

    [Fact] public async Task UnreachableRedirectCheckKeepsTheUrl()
    {
        const string url = "https://cdn.example/v.mp4";
        Assert.Equal(url, await new ThirdPartyYTResolver(new HttpClient(new Broken())).RewriteUrl(url, new Uri(url)));
    }

    [Fact] public async Task FailedFallbackIsNotAnsweredAsAUrl()
    {
        using var s = new Server(c => { c.Response.StatusCode = 403; return Task.CompletedTask; });
        Env.Mode("fallback"); Environment.SetEnvironmentVariable("FAKE_URL", s.Url + "v.mp4");
        VvcConfigService.CurrentConfig.RetryCount = 1; ConfigManager.Config.SabrPreferStreaming = false;
        API.WebServer.Init(); await Task.Delay(500);
        using var http = new HttpClient();
        var r = await http.GetAsync("http://localhost:9696/api/getvideo?avpro=true&url=" + Uri.EscapeDataString("https://www.youtube.com/watch?v=CCCCCCCCCCC"));
        var body = await r.Content.ReadAsStringAsync();
        Assert.False(r.IsSuccessStatusCode && body.Contains("ERROR"), $"{(int)r.StatusCode}: {body}");
    }

    [Fact] public void InterruptedCacheWriteIsCleanedUp()
    {
        File.WriteAllText(Cached("x.mp4.part"), "partial");
        Env.Call(typeof(CacheManager), "BuildCache");
        Assert.False(CacheManager.GetCachedAssets().ContainsKey("x.mp4.part")); Assert.False(File.Exists(Cached("x.mp4.part")));
    }

    [Fact] public async Task OneBadPreCacheListDoesNotStopStartup()
    {
        using var s = new Server(async c =>
        {
            if (c.Request.Url!.AbsolutePath == "/gone") { c.Response.StatusCode = 404; return; }
            var body = c.Request.Url.AbsolutePath == "/list" ? System.Text.Encoding.UTF8.GetBytes(new JArray(new JObject { ["fileName"] = "pre.mp4", ["url"] = $"http://{c.Request.UserHostName}/pre.mp4" }).ToString()) : new byte[10];
            await c.Response.OutputStream.WriteAsync(body);
        });
        ConfigManager.Config.PreCacheUrls = ["http://offline.example/list", s.Url + "gone", s.Url + "list"];
        await BulkPreCache.DownloadFileList();
        Assert.True(File.Exists(Cached("pre.mp4")));
    }

    private sealed class Broken : HttpMessageHandler { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c) => throw new HttpRequestException("reset"); }

    [Fact] public async Task CachedVideoIsNotDownloadedAgain()
    {
        Env.Mode(""); Env.ResetCalls();
        File.WriteAllText(Cached("AAAAAAAAAAA.mkv"), "x");
        VideoDownloader.QueueDownload(Info("https://www.youtube.com/watch?v=AAAAAAAAAAA", "AAAAAAAAAAA", UrlType.YouTube, DownloadFormat.MKV));
        await Task.Delay(3000);
        File.Delete(Cached("AAAAAAAAAAA.mkv"));
        Assert.Equal(0, VideoDownloader.GetQueueCount());
        Assert.Empty(Env.Calls());
    }

    [Fact] public async Task YtdlpRunsWithCookiesStillTakeTurns()
    {
        Env.Mode("slow"); Env.ResetCalls(); ConfigManager.Config.YtdlpUseCookies = true;
        File.WriteAllText(YtdlManager.CookiesPath, "youtube.com LOGIN_INFO");
        try
        {
            var dl = Download("DownloadYouTubeVideo", Info("https://www.youtube.com/watch?v=AAAAAAAAAAA", "AAAAAAAAAAA", UrlType.YouTube));
            Assert.True(await Env.Until(() => Env.Calls().Any(l => l.Contains("|start|") && l.Contains(" -o ")), 15));
            await VideoId.GetUrl(Info("https://www.youtube.com/watch?v=BBBBBBBBBBB", "BBBBBBBBBBB", UrlType.YouTube), true);
            await dl;
            var order = Env.Calls().Select(l => l.Split('|')[2]).ToArray();
            Assert.Equal(order.Select((_, i) => i % 2 == 0 ? "start" : "end"), order);
        }
        finally { ConfigManager.Config.YtdlpUseCookies = false; File.Delete(YtdlManager.CookiesPath); }
    }
}
