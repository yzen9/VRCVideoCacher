using System.Buffers.Binary;
using Newtonsoft.Json.Linq;
using VRCVideoCacher.Services.Sabr;
namespace VRCVideoCacher.Tests;

/// <summary>A local server speaking just enough SABR/UMP to drive the real client.</summary>
internal sealed class SabrFake : IDisposable
{
    public const int Segments = 12, SegmentMs = 5000;
    public const long LiveBase = 1000;
    public volatile string Mode = "ok"; // ok | down | stall | reload-once
    public int PerResponse = 3;
    public int? StopServingAt;          // VOD: segments from here on only once Mode is ok again
    public readonly bool Live;
    private readonly Server _server;
    private readonly DateTime _start = DateTime.UtcNow;
    public int Hits => _server.Hits;
    public string Url => _server.Url;

    public SabrFake(bool live = false) { Live = live; _server = new Server(Handle); }

    public SabrSource Source(string id = "AAAAAAAAAAA") => new()
    {
        VideoId = id, AbrStreamingUrl = Url, UstreamerConfig = "AAAA", ClientInfo = new ClientInfo(),
        AudioFormat = new FormatId { Itag = 140 }, VideoFormat = new FormatId { Itag = 137 },
        SendMediaCapabilities = false, IsLive = Live, TargetDurationSec = 1,
    };

    public string YtdlpJson(string id)
    {
        JObject F(string fid, string v, string a, int itag) => new()
        {
            ["format_id"] = fid, ["protocol"] = "sabr", ["vcodec"] = v, ["acodec"] = a, ["height"] = v == "none" ? null : 720, ["tbr"] = 100,
            ["url"] = Url + "?ctier=A",
            ["_sabr_config"] = new JObject
            {
                ["client_name"] = "web", ["itag"] = itag, ["video_playback_ustreamer_config"] = "AAAA",
                ["client_info"] = new JObject { ["client_name"] = "WEB" },
                ["live_status"] = Live ? "is_live" : "not_live", ["target_duration_sec"] = 1,
            },
        };
        return new JObject { ["id"] = id, ["formats"] = new JArray(F("137", "avc1.4d", "none", 137), F("140", "none", "mp4a.40.2", 140)) }.ToString(Newtonsoft.Json.Formatting.None);
    }

    private async Task Handle(System.Net.HttpListenerContext c)
    {
        using var ms = new MemoryStream(); await c.Request.InputStream.CopyToAsync(ms);
        var (player, inits) = Parse(ms.ToArray());
        if (Mode == "down") { c.Response.StatusCode = 503; return; }
        if (Mode == "stall") { c.Response.SendChunked = true; await c.Response.OutputStream.WriteAsync(new byte[] { 0xF0, 99 }); await c.Response.OutputStream.FlushAsync(); await Task.Delay(-1); }
        var o = new MemoryStream();
        if (Mode == "reload-once") { Mode = "ok"; Part(o, 46, []); await c.Response.OutputStream.WriteAsync(o.ToArray()); return; }
        if (Live) WriteLive(o, player); else WriteVod(o, player, inits);
        await c.Response.OutputStream.WriteAsync(o.ToArray());
    }

    private void WriteVod(MemoryStream o, long player, int inits)
    {
        foreach (var itag in new[] { 140, 137 })
        {
            var w = new ProtoWriter(); w.Message(2, new FormatId { Itag = itag }); w.Varint(3, (long)Segments * SegmentMs); w.Varint(4, (long)Segments); Part(o, 42, w.ToArray());
            if (inits < 2) Media(o, itag, 0, 0, 0, Sidx(), true);
        }
        var first = (int)(player / SegmentMs);
        for (var i = first; i < Math.Min(first + PerResponse, Segments); i++)
            if (StopServingAt is not { } stop || i < stop)
                foreach (var itag in new[] { 140, 137 }) Media(o, itag, i + 1, (long)i * SegmentMs, SegmentMs, Box("moof", [1, 2, 3, 4]), false);
    }

    private void WriteLive(MemoryStream o, long player)
    {
        var head = LiveBase + 5 + (long)(DateTime.UtcNow - _start).TotalSeconds;
        var w = new ProtoWriter(); w.Varint(3, head); w.Varint(14, (head + 1) * 1000); w.Varint(15, 1000L); Part(o, 31, w.ToArray());
        var first = player > head * 1000 + 100_000 ? head - 3 : (player + 500) / 1000;
        for (var s = first; s <= head; s++)
            foreach (var itag in new[] { 140, 137 }) Media(o, itag, s, s * 1000, 1000, [.. Box("ftyp", [1, 2, 3, 4]), .. Box("moof", [1, 2, 3, 4])], false);
    }

    private static uint _id;
    private static void Media(MemoryStream o, int itag, long seq, long start, long dur, byte[] data, bool init)
    {
        var id = ++_id % 100;
        var h = new ProtoWriter(); h.Varint(1, (long)id); h.Bool(8, init); h.Varint(9, seq); h.Varint(11, start); h.Varint(12, dur);
        h.Message(13, new FormatId { Itag = itag }); h.Varint(14, (long)data.Length);
        Part(o, 20, h.ToArray()); Part(o, 21, [(byte)id, .. data]); Part(o, 22, [(byte)id]);
    }

    private static void Part(MemoryStream o, int id, byte[] data)
    {
        o.WriteByte((byte)id);
        Span<byte> n = stackalloc byte[5]; n[0] = 0xF0; BinaryPrimitives.WriteInt32LittleEndian(n[1..], data.Length); o.Write(n); o.Write(data);
    }
    private static byte[] Box(string type, byte[] body)
    {
        var b = new byte[8 + body.Length]; BinaryPrimitives.WriteInt32BigEndian(b, b.Length);
        System.Text.Encoding.ASCII.GetBytes(type).CopyTo(b, 4); body.CopyTo(b, 8); return b;
    }
    private static byte[] Sidx()
    {
        var b = new byte[24 + 12 * Segments]; BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(8), 1000);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(22), Segments);
        for (var i = 0; i < Segments; i++) BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(24 + i * 12 + 4), SegmentMs);
        return Box("sidx", b);
    }
    private static (long player, int inits) Parse(byte[] data)
    {
        long player = 0; var inits = 0; var r = new ProtoReader(data);
        while (r.Next(out var f, out var w))
            if (f == 1) { var s = new ProtoReader(r.ReadBytes()); while (s.Next(out var g, out var x)) if (g == 28) player = (long)s.ReadVarint(); else s.Skip(x); }
            else { if (f == 2) inits++; r.Skip(w); }
        return (player, inits);
    }
    public void Dispose() => _server.Dispose();
}
