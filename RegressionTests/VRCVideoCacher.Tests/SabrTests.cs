using VRCVideoCacher.Models;
using VRCVideoCacher.Services;
using VRCVideoCacher.Services.Sabr;
using Xunit;
namespace VRCVideoCacher.Tests;
public class SabrTests
{
    private static readonly Serilog.ILogger Log = new Serilog.LoggerConfiguration().CreateLogger();
    private static string Hls => SabrRestreamService.HlsRootPath;
    private static VideoInfo Info(string url, string id) => new() { VideoUrl = url, VideoId = id, UrlType = UrlType.YouTube, DownloadFormat = DownloadFormat.MKV };
    private static string Raw(string id, int n) => Path.Join(Hls, id, "raw_v", $"{n:D5}.bin");

    private static async Task<SabrHlsSession> Vod(SabrFake fake, string id)
    {
        SetPremium();
        File.WriteAllText(Path.Join(Env.Fake, id + ".json"), fake.YtdlpJson(id));
        return await SabrHlsSession.StartAsync(id, $"https://www.youtube.com/watch?v={id}", 1080, Hls, YTDL.YtdlManager.YtdlPath, "ffmpeg", null, Log, fake.Source(id));
    }
    private static void SetPremium() => Env.SetField(typeof(SabrExtractor), "_accountIsPremium", true);

    [Fact] public async Task VodFetchRestartsAfterItDied()
    {
        using var fake = new SabrFake { StopServingAt = 5 };
        using var s = await Vod(fake, "recover0001");
        // Nothing after segment 4 comes, so the client gives up with "stream stalled".
        Assert.True(await Env.Until(() => !s.IsFetching, 20), "the fetch should have given up");
        fake.StopServingAt = null; // the server is fine again
        try { await s.EnsureAsync("seg_00005.m4s"); } catch { /* fake media cannot be muxed; only the fetch matters */ }
        Assert.True(File.Exists(Raw("recover0001", 5)), "segment 5 was never fetched");
    }

    [Fact] public async Task VodFetchSurvivesASilentConnection()
    {
        using var fake = new SabrFake { PerResponse = 1, StopServingAt = 3 };
        using var s = await Vod(fake, "stall000001");
        fake.Mode = "stall"; fake.StopServingAt = null;
        await Task.Delay(8000);
        fake.Mode = "ok";
        Assert.True(await Env.Until(() => File.Exists(Raw("stall000001", 11)), 60), "the fetch never came back");
    }

    [Fact] public async Task LiveSurvivesAPlayerReload()
    {
        using var fake = new SabrFake(live: true);
        SetPremium();
        File.WriteAllText(Path.Join(Env.Fake, "livereload1.json"), fake.YtdlpJson("livereload1"));
        var url = await SabrRestreamService.TryGetRestreamUrlAsync(Info("https://www.youtube.com/watch?v=livereload1", "livereload1"));
        Assert.NotNull(url);
        fake.Mode = "reload-once";
        await Task.Delay(3000);
        var hits = fake.Hits; await Task.Delay(5000);
        Assert.True(fake.Hits > hits, "the live fetch stopped after the reload request");
    }

    [Fact] public async Task DeadLiveSessionIsReplacedOnTheNextRequest()
    {
        using var fake = new SabrFake(live: true);
        SetPremium();
        const string id = "livedead001"; var file = Path.Join(Env.Fake, id + ".json");
        File.WriteAllText(file, fake.YtdlpJson(id));
        var info = Info($"https://www.youtube.com/watch?v={id}", id);
        Assert.NotNull(await SabrRestreamService.TryGetRestreamUrlAsync(info));
        fake.Mode = "down";
        // 10 retries take about 40 s; the player keeps polling the playlist meanwhile.
        for (var i = 0; i < 48; i++) { await SabrRestreamService.TryGetLivePlaylistAsync($"/{id}/index.m3u8"); await Task.Delay(1000); }
        fake.Mode = "ok"; var hits = fake.Hits; await Task.Delay(3000);
        Assert.Equal(hits, fake.Hits); // the fetch is dead
        Assert.NotNull(await SabrRestreamService.TryGetRestreamUrlAsync(info));
        Assert.True(await Env.Until(() => fake.Hits > hits, 5), "asking for the stream again reused the dead session");
    }

    [Fact] public async Task ChannelLivePagesDoNotShareASession()
    {
        using var a = new SabrFake(live: true); using var b = new SabrFake(live: true);
        SetPremium();
        File.WriteAllText(Path.Join(Env.Fake, "@chanA.json"), a.YtdlpJson("liveidAAAAA"));
        File.WriteAllText(Path.Join(Env.Fake, "@chanB.json"), b.YtdlpJson("liveidBBBBB"));
        var infoA = await YTDL.VideoId.GetVideoId("https://www.youtube.com/@chanA/live", true);
        var infoB = await YTDL.VideoId.GetVideoId("https://www.youtube.com/@chanB/live", true);
        var urlA = await SabrRestreamService.TryGetRestreamUrlAsync(infoA!);
        var urlB = await SabrRestreamService.TryGetRestreamUrlAsync(infoB!);
        Assert.NotNull(urlA); Assert.NotNull(urlB);
        Assert.NotEqual(urlA, urlB);
        Assert.True(b.Hits > 0, "channel B was never contacted");
    }
}
