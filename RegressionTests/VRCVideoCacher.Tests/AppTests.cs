using System.Diagnostics;
using VRCVideoCacher.Models;
using VRCVideoCacher.Services;
using VRCVideoCacher.Utils;
using VRCVideoCacher.YTDL;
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

}
