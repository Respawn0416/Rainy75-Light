using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rainy75.App;
using Rainy75.App.Lighting;
using Rainy75.Core;

namespace Rainy75.Lighting.Tests;

[TestClass]
public sealed class LightingTests
{
    private static readonly MeterOptions Instant = new(GainDb: 0, AttackMs: 0, ReleaseMs: 0, PeakHoldMs: 0, Dynamics: 100);
    private static readonly byte[] Top = Enumerable.Range(0, 15).Select(i => (byte)i).ToArray();
    private static readonly LedPoint[] Points = [.. Top.Select(i => new LedPoint(i, i, i / 15.0, 0)), new(33, 32, 0.1, 0.5)];
    private static readonly LegacyLightingSettings Blue = new(6, 4, 2, false, false, 0, 0, 255);
    private static byte[] Frame() => new byte[LegacyKeyboardProtocol.ColorTableLength];

    [TestMethod]
    public void EveryTopKeyHasItsOwnOrderedHueAndItsPhysicalIndex()
    {
        var frame = Frame();
        var meter = new AudioMeter();
        meter.Update([1f], Instant, 20);
        var mapped = Top.Reverse().ToArray();
        meter.Paint(frame, mapped, Instant);
        var colors = mapped.Select(i => (R: frame[i * 3], G: frame[i * 3 + 1])).ToArray();
        Assert.AreEqual((0, 255), ((int)colors[0].R, (int)colors[0].G));
        Assert.AreEqual((255, 255), ((int)colors[7].R, (int)colors[7].G));
        Assert.AreEqual((255, 0), ((int)colors[14].R, (int)colors[14].G));
        Assert.AreEqual(15, colors.Distinct().Count());
        for (int i = 1; i < colors.Length; i++)
        {
            Assert.IsTrue(colors[i].R - colors[i - 1].R is >= 0 and <= 37);
            Assert.IsTrue(colors[i - 1].G - colors[i].G is >= 0 and <= 37);
        }
    }

    [TestMethod]
    public void HalfLevelLightsSevenKeysAndHalfOfTheEighth()
    {
        var meter = new AudioMeter();
        meter.Update(Math.Pow(10, -30 / 20.0), 0, Instant, 50);
        var frame = Frame();
        meter.Paint(frame, Top, Instant);
        Assert.AreEqual((byte)255, frame[19]);
        Assert.AreEqual((byte)128, frame[21]);
        Assert.AreEqual((byte)128, frame[22]);
        Assert.IsTrue(frame.Skip(24).All(v => v == 0));
    }

    [TestMethod]
    public void PlayingMeterRevealsSteadyBaseColorAsTheBarRecedes()
    {
        var meter = new AudioMeter();
        var frame = Frame();
        var background = new IdleLight(0x204080, 50);
        foreach (var db in new[] { -40, -12, -24, -30 })
        {
            meter.Update(Math.Pow(10, db / 20.0), 0, Instant, 55);
            meter.Paint(frame, Top, Instant, background);
            CollectionAssert.AreEqual(new byte[] { 16, 32, 64 }, frame[42..45]);
        }
        // At half level the eighth key blends yellow and the selected background equally.
        CollectionAssert.AreEqual(new byte[] { 0, 255, 0 }, frame[..3]);
        CollectionAssert.AreEqual(new byte[] { 136, 144, 32 }, frame[21..24]);
        for (int i = 8; i < 15; i++)
            CollectionAssert.AreEqual(new byte[] { 16, 32, 64 }, frame[(3*i)..(3*i+3)]);
        meter.Paint(frame, Top, Instant, background with { Brightness = 0 });
        Assert.IsTrue(frame[24..45].All(channel => channel == 0));
    }

    [TestMethod]
    public void DefaultLevelIsVisibleAndSilenceClosesTheGate()
    {
        var meter = new AudioMeter();
        var options = new MeterOptions();
        Assert.AreEqual(0.0, meter.Update([0.0001f], options, 100));
        var quiet = meter.Update([0.01f], options, 100) * 15;
        var voice = meter.Update([0.08f], options, 100) * 15;
        Assert.IsTrue(quiet is >= 0 and < 2 && voice > quiet + 6);
        meter.Update([0f], options, 3000);
        var frame = Frame();
        meter.Paint(frame, Top, options);
        Assert.IsTrue(frame.All(v => v == 0));
    }

    [TestMethod]
    public void SilenceLightsOnlyMappedKeysAndHonorsLiveColorAndBrightness()
    {
        var meter = new AudioMeter();
        var frame = Frame();
        meter.Update([], Instant, 500);
        meter.Paint(frame, Top, Instant, new(0x204080, 50));
        for (int i = 0; i < 15; i++) CollectionAssert.AreEqual(new byte[] {16,32,64}, frame[(3*i)..(3*i+3)]);
        Assert.IsTrue(frame.Skip(45).All(b => b == 0));
        meter.Paint(frame, Top, Instant, new(0xffffff, 0));
        Assert.IsTrue(frame.All(b => b == 0));
        meter.Update([1f], Instant, 500);
        meter.Paint(frame, Top, Instant, new(0xffffff, 100));
        CollectionAssert.AreEqual(new byte[] {255,0,0}, frame[42..45]);
    }

    [TestMethod]
    public void ThresholdChatterKeepsAllIdleKeysConstantUntilSustainedSound()
    {
        var meter = new AudioMeter();
        var frame = Frame();
        for (int i = 0; i < 120; i++)
        {
            var db = i % 2 == 0 ? -59 : -61;
            meter.Update(Math.Pow(10, db / 20.0), 0, Instant, 55);
            meter.Paint(frame, Top, Instant, new());
            Assert.IsTrue(frame.Take(45).All(value => value == 51));
        }
        Assert.AreEqual(0d, meter.Update(0.0012, 0, Instant, 55));
        Assert.IsTrue(meter.Update(0.0012, 0, Instant, 55) > 0);
    }

    [TestMethod]
    public void MissingPacketsHoldTheFrameUntilSilenceIsConfirmed()
    {
        var meter = new AudioMeter();
        var frame = Frame();
        meter.Update(0.1, 0, Instant, 55);
        meter.Paint(frame, Top, Instant, new());
        var playing = frame.ToArray();
        foreach (var elapsed in new[] { 55, 100, 144 })
        {
            meter.Update(0, 0, Instant, elapsed, hasSamples: false);
            meter.Paint(frame, Top, Instant, new());
            CollectionAssert.AreEqual(playing, frame);
        }
        meter.Update(0, 0, Instant, 1, hasSamples: false);
        meter.Paint(frame, Top, Instant, new());
        Assert.IsTrue(frame.Take(45).All(value => value == 51));
        Assert.IsTrue(meter.Update(0.1, 0, Instant, 55) > 0);
    }

    [TestMethod]
    [DataRow(-32)]
    [DataRow(-20)]
    [DataRow(-12)]
    public void WeakAndStrongBeatsUseTheFullRowAtDifferentProgrammeLevels(int baselineDb)
    {
        var meter = new AudioMeter();
        var options = new MeterOptions();
        double Step(double db) => Top.Length * meter.Update(Math.Pow(10, db / 20), 0, options, 55);
        for (int i = 0; i < 180; i++) Step(baselineDb);
        Assert.IsTrue(Step(baselineDb) is > 5 and < 9);
        Step(baselineDb - 7);
        Assert.IsTrue(Step(baselineDb - 7) is > 2 and <= 4);
        Assert.IsTrue(Step(baselineDb + 7) < 14);
        for (int i = 0; i < 8; i++) Step(baselineDb - 15);
        Assert.IsTrue(Step(baselineDb - 15) < 1);
        Assert.AreEqual(15.0, Step(baselineDb + 11));
        var frame = Frame();
        meter.Paint(frame, Top, options, new());
        CollectionAssert.AreEqual(new byte[] {255, 0, 0}, frame[42..45]);
        for (int i = 0; i < 5; i++) Step(baselineDb - 7);
        meter.Paint(frame, Top, options, new());
        CollectionAssert.AreEqual(new byte[] {51, 51, 51}, frame[42..45]);
        for (int i = 0; i < 180; i++) Step(baselineDb + 7);
        Assert.IsTrue(Step(baselineDb + 7) is > 6 and < 11);
    }

    [TestMethod]
    public void SustainedOrSlowlyRisingChorusLeavesHomeAtItsBaseColor()
    {
        var meter = new AudioMeter();
        var frame = Frame();
        var options = new MeterOptions();
        for (int i = 0; i < 200; i++)
        {
            var db = Math.Min(-7, -38 + i * 0.5);
            meter.Update(Math.Pow(10, db / 20), 0, options, 55);
            meter.Paint(frame, Top, options, new());
            CollectionAssert.AreEqual(new byte[] {51, 51, 51}, frame[42..45]);
        }
    }

    [TestMethod]
    public void GroupSliderValuesRoundTripWithoutChangingLegacyGroups()
    {
        var legacy = AudioLightingOptions.Default;
        var styles = (AudioStyle[])legacy.Styles.Clone();
        var tuning = new MeterOptions(GainDb: -24, GateDb: -90, ReleaseMs: 2000);
        styles[0] = styles[0] with { Tuning = tuning };
        var loaded = JsonSerializer.Deserialize<AudioLightingOptions>(
            JsonSerializer.Serialize(legacy with { Styles = styles }))!;
        Assert.IsTrue(loaded.IsValid());
        Assert.AreEqual(tuning, loaded.EffectiveMeter());
        Assert.AreEqual((legacy with { Group = 1 }).EffectiveMeter(), (loaded with { Group = 1 }).EffectiveMeter());
    }

    [TestMethod]
    public void TimingUsesElapsedTimeAndPeakMarkerExpires()
    {
        var one = new AudioMeter();
        var two = new AudioMeter();
        var options = new MeterOptions(AttackMs: 80, ReleaseMs: 20, PeakHoldMs: 200, Dynamics: 100);
        var step = one.Update([1f], options, 100);
        two.Update([1f], options, 40);
        Assert.AreEqual(step, two.Update([1f], options, 60), 1e-8);
        var frame = Frame();
        one.Update([], options, 120);
        one.Paint(frame, Top, options);
        Assert.IsTrue(frame[42] > 100 && frame[21] == 0);
        one.Update([], options, 1000);
        one.Paint(frame, Top, options);
        Assert.IsTrue(frame.All(v => v == 0));
    }

    [TestMethod]
    public void StaticAndDynamicModesRefreshTheCorrectRanges()
    {
        var controls = new AudioBoardControls(new(Blue, Frame()), Instant);
        var source = new AudioBoardLighting(Points, controls);
        var frame = Frame();
        Assert.AreEqual(FrameRange.Full, source.Paint(frame, 1, 1, 60));
        Assert.AreEqual((byte)255, frame[32 * 3 + 2]);
        Assert.AreEqual(new FrameRange(0, 45), source.Paint(frame, 0, 0, 60));
        Assert.IsTrue(frame.Take(45).All(b => b > 0));
        Assert.AreEqual((byte)255, frame[32 * 3 + 2]);
        controls.Board = new(Blue with { Mode = 1, Multicolor = true }, Frame());
        Assert.AreEqual(FrameRange.Full, source.Paint(frame, 0, 0, 60));
        Assert.AreEqual(FrameRange.Full, source.Paint(frame, 1, 1, 60));
        var palette = Frame();
        palette[97] = 200;
        controls.Board = new(Blue with { Mode = 19, Brightness = 2 }, palette);
        Assert.AreEqual(FrameRange.Full, source.Paint(frame, 1, 1, 60));
        Assert.AreEqual((byte)100, frame[97]);
        Assert.AreEqual((byte)255, frame[42]);
        controls.Board = new(Blue with { Mode = 20, Brightness = 0 }, palette);
        source.Paint(frame, 1, 1, 60);
        Assert.IsTrue(frame.Skip(45).All(b => b == 0));
        Assert.AreEqual((byte)255, frame[42]);
    }

    [TestMethod]
    public void NoncontiguousMapFallsBackToCompleteFrame()
    {
        LedPoint[] map = [new(0, 42, 0, 0), new(14, 2, 1, 0), new(33, 10, 0.1, 0.5)];
        var controls = new AudioBoardControls(new(Blue, Frame()), Instant);
        var source = new AudioBoardLighting(map, controls);
        var frame = Frame();
        source.Paint(frame, 1, 1, 40);
        Assert.AreEqual(FrameRange.Full, source.Paint(frame, 1, 1, 40));
        Assert.AreEqual((byte)255, frame[127]);
        Assert.AreEqual((byte)255, frame[6]);
        Assert.AreEqual((byte)255, frame[32]);
    }

    [TestMethod]
    public void OnlyBasicLowerModesAreUsedAndNativeSelectionIsPreserved()
    {
        byte[] allModes = Enumerable.Range(1, 20).Select(i => (byte)i).ToArray();
        CollectionAssert.AreEqual(new byte[] { 1, 5, 6, 12, 19, 20 }, allModes.Where(AudioBoardControls.SupportsLowerMode).ToArray());
        var controls = new AudioBoardControls(new(Blue with { Mode = 7 }, Frame()), Instant);
        var source = new AudioBoardLighting(Points, controls);
        var frame = Frame();
        source.Paint(frame, 0, 0, 55);
        Assert.IsTrue(frame[98] > 0);
        Assert.AreEqual(FrameRange.Full, source.Paint(frame, 0, 0, 55));
        Assert.IsTrue(frame.Take(45).All(b => b > 0));
        Assert.AreEqual((byte)7, controls.Board.Lighting.Mode);
    }

    [TestMethod]
    public void SpatialScreenUsesCorrectCornersAndAverageCanBeSelectedLive()
    {
        LedPoint[] corners = [new(0, 0, 0, 0), new(1, 1, 1, 0), new(2, 2, 0, 1), new(3, 3, 1, 1)];
        byte[] bgra = [255, 0, 0, 0, 0, 128, 255, 0, 0, 255, 0, 0, 0, 0, 0, 0];
        var sampler = new ScreenLighting(corners);
        var frame = Frame();
        var options = new ScreenOptions(Saturation: 100, TransitionMs: 0);
        sampler.Paint(bgra, 2, 2, frame, options, 55);
        CollectionAssert.AreEqual(new byte[] {0,0,255, 255,128,0, 0,255,0, 0,0,0}, frame[..12]);
        sampler.Paint(bgra, 2, 2, frame, options with { Spatial = false }, 55);
        CollectionAssert.AreEqual(new byte[] {64,96,64}, frame[..3]);
        CollectionAssert.AreEqual(frame[..3], frame[9..12]);
    }

    [TestMethod]
    public void ScreenTransitionAndColorControlsWorkOnUniformPixels()
    {
        var sampler = new ScreenLighting([new(0, 0, 0.5, 0.5)]);
        var options = new ScreenOptions(Saturation: 0, Brightness: 50, TransitionMs: 100);
        var frame = Frame();
        sampler.Paint([0, 0, 255, 0], 1, 1, frame, options, 10);
        CollectionAssert.AreEqual(new byte[] {27,27,27}, frame[..3]);
        sampler.Paint([0, 0, 0, 0], 1, 1, frame, options, 100 * Math.Log(2));
        Assert.IsTrue(frame[0] is 13 or 14);
        Assert.IsFalse((options with { Left = 90, Right = 10 }).IsValid());
    }

    [TestMethod]
    public void PercentageCropUsesDesktopPixelsAndClipsTheLastColumn()
    {
        var crop = new ScreenOptions(Left: 25, Top: 10, Right: 75, Bottom: 90);
        Assert.AreEqual((480, 108, 960, 864), crop.CaptureRectangle(1920, 1080));
        Assert.AreEqual((31, 17, 1, 1), (crop with { Left = 99, Top = 99, Right = 100, Bottom = 100 })
            .CaptureRectangle(32, 18));
    }

    [TestMethod]
    public void ProfilesPreserveNewOptionsAndReadOlderScreenAndAudioProfiles()
    {
        var old = new LocalKeyboardProfile(2, 0x111, new uint[128], new string('0', 78)) { RealtimeMode = 30 };
        Assert.IsFalse(old.EffectiveScreen().Spatial);
        var profile = old with { Schema = 3, Audio = AudioLightingOptions.Default with { Meter = Instant },
            Screen = new(Left: 20, Top: 30, Right: 80, Bottom: 90), RealtimeMode = 29 };
        var loaded = JsonSerializer.Deserialize<LocalKeyboardProfile>(JsonSerializer.Serialize(profile))!;
        loaded.GetSettings();
        Assert.AreEqual(Instant, loaded.Audio!.EffectiveMeter());
        Assert.AreEqual(profile.Screen, loaded.EffectiveScreen());
        var partial = JsonSerializer.Deserialize<MeterOptions>("{\"GainDb\":12}")!;
        Assert.AreEqual(new MeterOptions(GainDb: 12), partial);
        Assert.IsTrue(AudioLightingOptions.Default.EffectiveMeter().IsValid());
        Assert.ThrowsExactly<System.IO.InvalidDataException>(() =>
            (profile with { Screen = new(Left: 110) }).GetSettings());
    }
}
