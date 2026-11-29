using System.Drawing;
using System.Drawing.Imaging;
using CtrlDeck.Agent.State;
using CtrlDeck.Agent.Util;
using CtrlDeck.Protocol;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace CtrlDeck.Agent.Tests;

public class StateAggregatorTests
{
    private readonly FakeTimeProvider _time = new();
    private readonly List<StatePatch> _sent = [];

    private StateAggregator Synced()
    {
        var a = new StateAggregator(_time);
        a.BeginSync(_sent.Add);
        _sent.Clear();
        return a;
    }

    private static MediaState Track(string title, bool playing = true, string? art = "data:image/jpeg;base64,AAAA") =>
        new(true, playing, "Spotify.exe", title, "Artist", null, art, true, true);

    [Fact]
    public void Changes_within_the_window_go_out_as_one_patch()
    {
        using var a = Synced();
        a.Update(new StatePatch { Mic = new MicState(true, true) });
        _time.Advance(TimeSpan.FromMilliseconds(20));
        a.Update(new StatePatch { Volume = new VolumeState(new MasterVolume(0.5, false), []) });
        a.Update(new StatePatch { Mic = new MicState(true, false) });
        _time.Advance(TimeSpan.FromMilliseconds(29));
        Assert.Empty(_sent);

        _time.Advance(TimeSpan.FromMilliseconds(1));
        var p = Assert.Single(_sent);
        Assert.False(p.Mic!.Muted); // latest value wins
        Assert.Equal(0.5, p.Volume!.Master.Level);
        Assert.Null(p.Stats);
    }

    [Fact]
    public void Continuous_updates_still_flush_every_window()
    {
        using var a = Synced();
        for (var i = 0; i < 10; i++)
        {
            a.Update(new StatePatch { Volume = new VolumeState(new MasterVolume(i / 10d, false), []) });
            _time.Advance(TimeSpan.FromMilliseconds(25));
        }
        Assert.Equal(5, _sent.Count);
    }

    [Fact]
    public void Unchanged_domains_are_dropped()
    {
        using var a = Synced();
        var devices = new AudioDevicesState([new AudioDevice("a", "Speakers", true)], []);
        a.Update(new StatePatch { AudioDevices = devices });
        _time.Advance(StateAggregator.Window);
        a.Update(new StatePatch { AudioDevices = new AudioDevicesState([new AudioDevice("a", "Speakers", true)], []) });
        _time.Advance(StateAggregator.Window);
        Assert.Single(_sent);
    }

    [Fact]
    public void Begin_sync_sends_everything_including_art_then_patches()
    {
        using var a = new StateAggregator(_time);
        a.Update(new StatePatch { Mic = new MicState(true, false), Media = Track("One") });
        _time.Advance(StateAggregator.Window); // nothing connected: dropped, but remembered
        a.BeginSync(_sent.Add);
        var full = Assert.Single(_sent);
        Assert.NotNull(full.Mic);
        Assert.NotNull(full.Media!.ArtDataUrl);

        a.Update(new StatePatch { Media = Track("One", playing: false) });
        _time.Advance(StateAggregator.Window);
        Assert.Equal(2, _sent.Count);
        Assert.Null(_sent[1].Media!.ArtDataUrl); // same track: art not resent
        Assert.False(_sent[1].Media!.Playing);
    }

    [Fact]
    public void Art_is_sent_when_the_track_or_art_changes()
    {
        using var a = Synced();
        a.Update(new StatePatch { Media = Track("One", art: null) });
        _time.Advance(StateAggregator.Window);
        a.Update(new StatePatch { Media = Track("One", art: "data:image/jpeg;base64,BBBB") }); // late thumbnail
        _time.Advance(StateAggregator.Window);
        a.Update(new StatePatch { Media = Track("One", playing: false, art: "data:image/jpeg;base64,BBBB") });
        _time.Advance(StateAggregator.Window);
        a.Update(new StatePatch { Media = Track("Two", art: "data:image/jpeg;base64,BBBB") }); // same art, new track
        _time.Advance(StateAggregator.Window);

        Assert.Equal(4, _sent.Count);
        Assert.Null(_sent[0].Media!.ArtDataUrl);
        Assert.Equal("data:image/jpeg;base64,BBBB", _sent[1].Media!.ArtDataUrl);
        Assert.Null(_sent[2].Media!.ArtDataUrl);
        Assert.Equal("data:image/jpeg;base64,BBBB", _sent[3].Media!.ArtDataUrl);
    }

    [Fact]
    public void After_end_sync_nothing_is_sent_and_current_keeps_tracking()
    {
        using var a = Synced();
        a.EndSync();
        a.Update(new StatePatch { Foreground = new ForegroundState("Code.exe") });
        _time.Advance(StateAggregator.Window);
        Assert.Empty(_sent);
        Assert.Equal("Code.exe", a.Current.Foreground!.Process);
    }

    [Fact]
    public void Patch_serializes_like_the_protocol_fixture_shape()
    {
        using var a = Synced();
        a.Update(new StatePatch { Stats = new StatsState(0.12, 9.1, 15.7) });
        _time.Advance(StateAggregator.Window);
        var json = Envelope.Serialize(MessageTypes.StatePatch, new StatePatchPayload(_sent[0]));
        Assert.Contains("\"patch\":{\"stats\":{\"cpuLoad\":0.12,\"ramUsedGb\":9.1,\"ramTotalGb\":15.7}}", json, StringComparison.Ordinal);
    }
}

public class ImageDataTests
{
    private static byte[] Png(int w, int h)
    {
        using var bmp = new Bitmap(w, h);
        using (var g = Graphics.FromImage(bmp)) g.Clear(Color.OrangeRed);
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    private static Size Decode(string dataUrl)
    {
        using var ms = new MemoryStream(ImageData.DecodeDataUrl(dataUrl));
        using var img = Image.FromStream(ms);
        Assert.Equal(ImageFormat.Jpeg.Guid, img.RawFormat.Guid);
        return img.Size;
    }

    [Fact]
    public void Large_image_is_scaled_to_fit_256_keeping_aspect()
    {
        var url = ImageData.ToJpegDataUrl(Png(1200, 600))!;
        Assert.StartsWith("data:image/jpeg;base64,", url, StringComparison.Ordinal);
        Assert.Equal(new Size(256, 128), Decode(url));
    }

    [Fact]
    public void Tall_image_fits_by_height()
    {
        Assert.Equal(new Size(128, 256), Decode(ImageData.ToJpegDataUrl(Png(300, 600))!));
    }

    [Fact]
    public void Small_image_is_not_upscaled()
    {
        Assert.Equal(new Size(100, 80), Decode(ImageData.ToJpegDataUrl(Png(100, 80))!));
    }

    [Fact]
    public void Garbage_and_empty_give_null()
    {
        Assert.Null(ImageData.ToJpegDataUrl([1, 2, 3, 4, 5]));
        Assert.Null(ImageData.ToJpegDataUrl([]));
    }

    [Theory]
    [InlineData(512, 512, 256, 256, 256)]
    [InlineData(1000, 10, 256, 256, 3)]
    [InlineData(10, 1000, 256, 3, 256)]
    [InlineData(200, 100, 256, 200, 100)]
    public void Fit_computes_the_target_size(int w, int h, int max, int ew, int eh) =>
        Assert.Equal((ew, eh), ImageData.Fit(w, h, max));
}
