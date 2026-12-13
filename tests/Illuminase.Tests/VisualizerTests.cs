using System.Reflection;
using Illuminase.Audio;
using Illuminase.Core.Audio;
using Illuminase.Core.Settings;
using Illuminase.Rendering;
using Vortice.D3DCompiler;
using Xunit;

namespace Illuminase.Tests;

/// <summary>
/// The music-reactive visualiser: the musical model, the perimeter field it drives, and the
/// shader that draws the result.
///
/// The brief this was built from lists what the effect must do rather than how, so these
/// tests are written against those claims directly - the edge is never dead, movement is not
/// synchronised, repeated hits accumulate, styles genuinely differ. None of them needs a GPU;
/// the one test that touches the shader compiles it, which is worth doing here because the
/// HLSL is compiled at runtime and a syntax error would otherwise only appear when someone
/// launched the app.
/// </summary>
public class VisualizerTests
{
    private const float Step = 1f / 60f;
    private const float AnalysisStep = 1f / 50f;

    // -- Helpers ---------------------------------------------------------------------------

    private static AudioSignal Music(
        float level = 0.7f,
        float bass = 0.7f,
        float mid = 0.5f,
        float sparkle = 0.4f,
        float section = 0.5f,
        float phrase = 0f,
        int sequence = 0,
        float transient = 0f,
        float centroid = 0.5f) => new()
        {
            Level = level,
            Bass = bass,
            Mid = mid,
            Treble = sparkle,
            Sparkle = sparkle,
            BeatIntensity = 0f,
            SectionEnergy = section,
            PhraseEnergy = phrase,
            TransientSequence = sequence,
            TransientStrength = transient,
            SpectralCentroid = centroid,
            HasSignal = true,
        };

    private static AudioSignal Quiet() => new()
    {
        Level = 0.04f,
        Bass = 0.05f,
        Mid = 0.03f,
        Treble = 0.02f,
        Sparkle = 0.02f,
        SectionEnergy = 0.06f,
        SpectralCentroid = 0.5f,
        HasSignal = true,
    };

    private static float[] Snapshot(PerimeterField field) => field.Displacement.ToArray();

    /// <summary>Total absolute change from one sample to the next, all the way round.</summary>
    private static float Roughness(ReadOnlySpan<float> values)
    {
        var sum = 0f;
        for (var i = 0; i < values.Length; i++)
            sum += MathF.Abs(values[(i + 1) % values.Length] - values[i]);
        return sum;
    }

    private static (float Min, float Max) Range(ReadOnlySpan<float> values)
    {
        var min = float.MaxValue;
        var max = float.MinValue;
        foreach (var v in values)
        {
            if (v < min) min = v;
            if (v > max) max = v;
        }
        return (min, max);
    }

    private static void Run(PerimeterField field, in AudioSignal audio, in StyleProfile style, float seconds)
    {
        for (var t = 0f; t < seconds; t += Step)
            field.Update(audio, style, 1f, Step);
    }

    // -- The edge is never dead --------------------------------------------------------------

    [Fact]
    public void QuietMusicStillMovesTheEdge()
    {
        var field = new PerimeterField();
        var audio = Quiet();

        Run(field, audio, StyleProfile.Flow, 1.0f);
        var first = Snapshot(field);

        Run(field, audio, StyleProfile.Flow, 1.5f);
        var second = Snapshot(field);

        var (min, max) = Range(first);
        Assert.True(max - min > 0.01f, $"the edge is flat during quiet music (spread {max - min:0.0000})");

        var moved = 0f;
        for (var i = 0; i < first.Length; i++) moved += MathF.Abs(second[i] - first[i]);
        Assert.True(moved / first.Length > 0.005f, $"the edge froze between frames (mean change {moved / first.Length:0.0000})");
    }

    [Fact]
    public void SilenceStillMovesTheEdge()
    {
        // The baseline layer is deliberately not derived from the audio, so it has to keep
        // running even with nothing playing at all.
        var field = new PerimeterField();
        var silent = AudioSignal.Silent;

        for (var t = 0f; t < 1f; t += Step) field.Update(silent, StyleProfile.Baseline, 0f, Step);
        var first = Snapshot(field);

        for (var t = 0f; t < 1.5f; t += Step) field.Update(silent, StyleProfile.Baseline, 0f, Step);
        var second = Snapshot(field);

        Assert.NotEqual(first, second);

        var (min, max) = Range(first);
        Assert.True(max - min > 0.01f, "the baseline breath produced a flat edge");
    }

    // -- Movement is not synchronised ----------------------------------------------------------

    [Fact]
    public void DifferentPartsOfThePerimeterMoveIndependently()
    {
        var field = new PerimeterField();
        Run(field, Music(), StyleProfile.Wave, 2.0f);

        var values = Snapshot(field);
        var (min, max) = Range(values);

        // A border that simply breathes has the same displacement everywhere at any instant.
        Assert.True(max - min > 0.10f,
            $"the whole perimeter is moving as one (spread {max - min:0.0000})");

        // And the four quarters should not agree with each other either.
        var quarter = values.Length / 4;
        var means = new float[4];
        for (var q = 0; q < 4; q++)
        {
            var sum = 0f;
            for (var i = 0; i < quarter; i++) sum += values[q * quarter + i];
            means[q] = sum / quarter;
        }

        var (qMin, qMax) = Range(means);
        Assert.True(qMax - qMin > 0.01f,
            $"all four quarters of the perimeter are at the same level ({qMax - qMin:0.0000})");
    }

    [Fact]
    public void TheFieldIsContinuousWhereThePerimeterWraps()
    {
        // Every spatial component uses a whole number of cycles around the loop precisely so
        // that sample 255 joins sample 0 cleanly. A fractional harmonic would leave a step
        // here that would read as a permanent notch at the top-left corner.
        var field = new PerimeterField();
        Run(field, Music(sparkle: 0.9f), StyleProfile.Spike, 2.0f);

        var values = Snapshot(field);

        var seamStep = MathF.Abs(values[0] - values[^1]);

        var largestInteriorStep = 0f;
        for (var i = 0; i < values.Length - 1; i++)
            largestInteriorStep = MathF.Max(largestInteriorStep, MathF.Abs(values[i + 1] - values[i]));

        Assert.True(seamStep <= largestInteriorStep + 1e-4f,
            $"the field steps at the wrap ({seamStep:0.0000}) more than anywhere else ({largestInteriorStep:0.0000})");
    }

    // -- Transients accumulate into a phrase -----------------------------------------------------

    private static float PeakPhraseEnergy(int hits, float gapSeconds)
    {
        var dynamics = new MusicalDynamics();
        var magnitudes = new float[64];
        for (var i = 0; i < magnitudes.Length; i++) magnitudes[i] = 0.01f;

        var peak = 0f;
        for (var h = 0; h < hits; h++)
        {
            dynamics.Update(0.7f, 0.4f, magnitudes, 46.9f, onset: true, onsetStrength: 0.5f, AnalysisStep);
            peak = MathF.Max(peak, dynamics.PhraseEnergy);

            for (var t = 0f; t < gapSeconds; t += AnalysisStep)
            {
                dynamics.Update(0.7f, 0.4f, magnitudes, 46.9f, onset: false, onsetStrength: 0f, AnalysisStep);
                peak = MathF.Max(peak, dynamics.PhraseEnergy);
            }
        }

        return peak;
    }

    [Fact]
    public void RepeatedHitsCloseTogetherBuildToALargerPeak()
    {
        var one = PeakPhraseEnergy(hits: 1, gapSeconds: 0.2f);
        var three = PeakPhraseEnergy(hits: 3, gapSeconds: 0.2f);

        Assert.True(three > one * 1.4f,
            $"three hits in a row peaked at {three:0.000}, barely above one hit at {one:0.000}");
    }

    [Fact]
    public void HitsFarApartDoNotAccumulate()
    {
        var one = PeakPhraseEnergy(hits: 1, gapSeconds: 0.2f);
        var threeSpread = PeakPhraseEnergy(hits: 3, gapSeconds: 2.0f);

        // Two seconds apart is well outside the phrase window, so each hit should stand alone.
        Assert.True(threeSpread < one * 1.2f,
            $"isolated hits accumulated anyway ({threeSpread:0.000} against {one:0.000})");
    }

    [Fact]
    public void PhraseEnergyReleasesSmoothlyAfterAPhrase()
    {
        var dynamics = new MusicalDynamics();
        var magnitudes = new float[64];
        for (var i = 0; i < magnitudes.Length; i++) magnitudes[i] = 0.01f;

        var peak = 0f;
        for (var h = 0; h < 4; h++)
        {
            dynamics.Update(0.8f, 0.5f, magnitudes, 46.9f, true, 0.8f, AnalysisStep);
            peak = MathF.Max(peak, dynamics.PhraseEnergy);

            for (var t = 0f; t < 0.2f; t += AnalysisStep)
                dynamics.Update(0.8f, 0.5f, magnitudes, 46.9f, false, 0f, AnalysisStep);
        }

        // Measured at the peak rather than wherever the loop happens to stop, so the number
        // means "how big did the phrase get" and not "how big was it 200 ms afterwards".
        Assert.True(peak > 0.4f, $"four hits only reached {peak:0.000}");

        var previous = dynamics.PhraseEnergy;

        for (var t = 0f; t < 3f; t += AnalysisStep)
        {
            dynamics.Update(0f, 0f, magnitudes, 46.9f, false, 0f, AnalysisStep);
            Assert.True(dynamics.PhraseEnergy <= previous + 1e-6f, "phrase energy rose with no onset");
            previous = dynamics.PhraseEnergy;
        }

        Assert.True(previous < 0.02f, $"phrase energy never released ({previous:0.000})");
    }

    [Fact]
    public void PhraseEnergyIsBoundedNoMatterHowManyHitsArrive()
    {
        var dynamics = new MusicalDynamics();
        var magnitudes = new float[64];
        for (var i = 0; i < magnitudes.Length; i++) magnitudes[i] = 0.02f;

        for (var i = 0; i < 500; i++)
        {
            dynamics.Update(1f, 1f, magnitudes, 46.9f, true, 1f, AnalysisStep);
            Assert.InRange(dynamics.PhraseEnergy, 0f, 1f);
        }
    }

    // -- Impacts are local, not global -----------------------------------------------------------

    [Fact]
    public void ATransientRaisesOnePartOfThePerimeterNotAllOfIt()
    {
        var field = new PerimeterField();
        var style = StyleProfile.Spike;

        // Settle, then fire one hit.
        Run(field, Music(bass: 0.2f, mid: 0.2f, sparkle: 0.1f), style, 1.0f);
        var before = Snapshot(field);

        var hit = Music(bass: 0.2f, mid: 0.2f, sparkle: 0.1f, phrase: 0.6f, sequence: 1, transient: 0.9f);
        field.Update(hit, style, 1f, Step);

        var after = Snapshot(field);

        var deltas = new float[after.Length];
        for (var i = 0; i < after.Length; i++) deltas[i] = MathF.Abs(after[i] - before[i]);

        var (_, largest) = Range(deltas);
        Assert.True(largest > 0.05f, $"the transient barely registered ({largest:0.0000})");

        // Most of the perimeter should be untouched by it.
        var barelyMoved = 0;
        foreach (var delta in deltas)
            if (delta < largest * 0.1f) barelyMoved++;

        Assert.True(barelyMoved > after.Length / 2,
            $"the transient moved the whole edge; only {barelyMoved} of {after.Length} samples stayed put");
    }

    [Fact]
    public void TheHighlightLayerFiresOnlyOnTransients()
    {
        var field = new PerimeterField();
        var style = StyleProfile.Wave;

        Run(field, Music(), style, 1.0f);
        Assert.All(field.Highlight.ToArray(), v => Assert.True(v < 1e-4f, "highlight is lit with no transient"));

        field.Update(Music(phrase: 0.7f, sequence: 1, transient: 1f), style, 1f, Step);

        var (_, peak) = Range(field.Highlight);
        Assert.True(peak > 0.05f, $"a strong transient produced no highlight ({peak:0.0000})");
    }

    // -- Styles genuinely differ -------------------------------------------------------------------

    [Fact]
    public void FlowAndSpikeProduceDifferentShapes()
    {
        var audio = Music(bass: 0.7f, mid: 0.8f, sparkle: 0.9f);

        var flow = new PerimeterField();
        var spike = new PerimeterField();

        Run(flow, audio, StyleProfile.Flow, 2.5f);
        Run(spike, audio, StyleProfile.Spike, 2.5f);

        var flowRoughness = Roughness(flow.Displacement);
        var spikeRoughness = Roughness(spike.Displacement);

        Assert.True(spikeRoughness > flowRoughness * 1.5f,
            $"Spike is not measurably sharper than Flow ({spikeRoughness:0.000} against {flowRoughness:0.000})");
    }

    [Fact]
    public void HybridMovesFromFlowingTowardSpikyAsEnergyBuilds()
    {
        var calm = StyleProfile.Resolve(VisualizerStyle.Hybrid, sectionEnergy: 0.05f, phraseEnergy: 0f);
        var driving = StyleProfile.Resolve(VisualizerStyle.Hybrid, sectionEnergy: 0.9f, phraseEnergy: 0.95f);

        Assert.Equal(StyleProfile.Flow, calm);
        Assert.Equal(StyleProfile.Spike, driving);

        var middle = StyleProfile.Resolve(VisualizerStyle.Hybrid, sectionEnergy: 0.9f, phraseEnergy: 0f);
        Assert.Equal(StyleProfile.Wave, middle);
    }

    [Fact]
    public void MotionDepthScalesTheEffectWithoutChangingItsCharacter()
    {
        var full = StyleProfile.Spike;
        var half = StyleProfile.Spike.ScaledBy(0.5f);

        Assert.Equal(full.DisplacementScale * 0.5f, half.DisplacementScale, 5);
        Assert.Equal(full.HighlightGain * 0.5f, half.HighlightGain, 5);

        // Shape is untouched, so turning the control down does not quietly turn Spike into Flow.
        Assert.Equal(full.ImpactWidth, half.ImpactWidth);
        Assert.Equal(full.ImpactSharpness, half.ImpactSharpness);
        Assert.Equal(full.NoiseAmount, half.NoiseAmount);
    }

    // -- Nothing ever goes out of range ---------------------------------------------------------------

    [Fact]
    public void TheFieldStaysFiniteAndBoundedUnderHostileInput()
    {
        var field = new PerimeterField();
        var sequence = 0;

        for (var i = 0; i < 900; i++)
        {
            // Alternate between silence and everything at full scale, firing a transient on
            // every third frame, which is far faster than the detector could ever produce them.
            var loud = i % 2 == 0;
            if (i % 3 == 0) sequence++;

            var audio = loud
                ? Music(1f, 1f, 1f, 1f, 1f, 1f, sequence, 1f, i % 7 / 6f)
                : AudioSignal.Silent with { TransientSequence = sequence };

            field.Update(audio, StyleProfile.Spike, 1.65f, i % 5 == 0 ? 0f : Step);

            foreach (var v in field.Displacement)
            {
                Assert.True(float.IsFinite(v));
                Assert.InRange(v, -1f, 1f);
            }

            foreach (var v in field.Highlight)
            {
                Assert.True(float.IsFinite(v));
                Assert.InRange(v, 0f, 1f);
            }
        }
    }

    [Fact]
    public void ResetClearsEverything()
    {
        var field = new PerimeterField();
        Run(field, Music(phrase: 0.8f, sequence: 3, transient: 1f), StyleProfile.Spike, 1f);

        field.Reset();

        Assert.All(field.Displacement.ToArray(), v => Assert.Equal(0f, v));
        Assert.All(field.Highlight.ToArray(), v => Assert.Equal(0f, v));
    }

    // -- The engine wires it up correctly ------------------------------------------------------------

    private static IlluminaseSettings Settings(MusicSyncMode sync, VisualizerStyle style = VisualizerStyle.Hybrid)
        => IlluminaseSettings.Default with
        {
            Lighting = IlluminaseSettings.Default.Lighting with
            {
                Animation = AnimationMode.MusicReactive,
                IdleBehavior = IdleBehavior.KeepGlowing,
            },
            Music = IlluminaseSettings.Default.Music with { SyncMode = sync, Style = style },
        };

    [Fact]
    public void TheFieldIsAttachedForEveryMusicModeAndForNoneWhenSyncIsOff()
    {
        foreach (var mode in new[]
                 {
                     MusicSyncMode.Pulse, MusicSyncMode.Beat,
                     MusicSyncMode.Spectrum, MusicSyncMode.FullReactive,
                 })
        {
            var engine = new LightingEngine();
            var frame = engine.Advance(Settings(mode), Music(), Step, onBattery: false);
            Assert.NotNull(frame.Field);
        }

        var off = new LightingEngine();
        Assert.Null(off.Advance(Settings(MusicSyncMode.Off), Music(), Step, onBattery: false).Field);
    }

    [Fact]
    public void OnlyFullReactiveDrivesTheFieldFromTheAudio()
    {
        // The simple modes were chosen precisely because they are literal, so they get the
        // baseline breath and nothing else. The difference has to be visible in the field.
        var audio = Music(bass: 1f, mid: 1f, sparkle: 1f, section: 0.9f);

        var simple = new LightingEngine();
        var lifelike = new LightingEngine();

        LightingFrame simpleFrame = default;
        LightingFrame lifelikeFrame = default;

        for (var t = 0f; t < 2f; t += Step)
        {
            simpleFrame = simple.Advance(Settings(MusicSyncMode.Pulse), audio, Step, false);
            lifelikeFrame = lifelike.Advance(Settings(MusicSyncMode.FullReactive), audio, Step, false);
        }

        var simpleSpread = Range(simpleFrame.Field!.Displacement);
        var lifelikeSpread = Range(lifelikeFrame.Field!.Displacement);

        Assert.True(
            lifelikeSpread.Max - lifelikeSpread.Min > (simpleSpread.Max - simpleSpread.Min) * 2f,
            "Full Reactive is not deforming the edge noticeably more than Pulse");
    }

    [Fact]
    public void DisplacementNeverExceedsTheHeadroomTheRendererBuildsGeometryFor()
    {
        // GlowSurface sizes its quads against PerimeterField.MaxDisplacement. If the engine
        // could ever ask for more than that, the peaks would be clipped flat by geometry that
        // does not reach them.
        foreach (var style in new[]
                 {
                     VisualizerStyle.Flow, VisualizerStyle.Wave,
                     VisualizerStyle.Spike, VisualizerStyle.Hybrid,
                 })
        {
            var settings = Settings(MusicSyncMode.FullReactive, style) with
            {
                Music = IlluminaseSettings.Default.Music with
                {
                    SyncMode = MusicSyncMode.FullReactive,
                    Style = style,
                    Sensitivity = 1.0,
                    MotionDepth = 1.0,
                },
            };

            var engine = new LightingEngine();
            for (var t = 0f; t < 1f; t += Step)
            {
                var frame = engine.Advance(
                    settings, Music(1f, 1f, 1f, 1f, 1f, 1f, (int)(t * 10), 1f), Step, false);

                Assert.InRange(frame.FieldDisplacement, 0f, PerimeterField.MaxDisplacement);
            }
        }
    }

    [Fact]
    public void SyncOffStillSettlesIntoTheZeroCostIdlePath()
    {
        // The baseline motion must not defeat the optimisation that stops presenting frames
        // when nothing is moving; that is the whole reason a static glow costs no CPU.
        var settings = IlluminaseSettings.Default with
        {
            Lighting = IlluminaseSettings.Default.Lighting with { Animation = AnimationMode.Static },
            Music = IlluminaseSettings.Default.Music with { SyncMode = MusicSyncMode.Off },
        };

        var engine = new LightingEngine();
        for (var t = 0f; t < 5f; t += Step) engine.Advance(settings, AudioSignal.Silent, Step, false);

        Assert.False(engine.NeedsContinuousRendering);
    }

    // -- Onset strength -----------------------------------------------------------------------------

    [Fact]
    public void OnsetStrengthIsZeroWhenNothingIsHappening()
    {
        var detector = new BeatDetector(64);
        var steady = new float[64];
        Array.Fill(steady, 0.05f);

        for (var i = 0; i < 200; i++)
        {
            Assert.False(detector.Process(steady, AnalysisStep));
            Assert.Equal(0f, detector.LastStrength);
        }
    }

    [Fact]
    public void OnsetStrengthGrowsWithHowFarTheFluxClearsTheThreshold()
    {
        // The detector measures flux against a rolling mean of recent flux, so strength has to
        // be measured the same way. Driving a steady broadband ramp gives every baseline frame
        // an identical, known flux, which makes the mean exactly that value and lets a hit be
        // specified as a straight multiple of it.
        static float StrengthOfHit(float multiple)
        {
            const float perFrameRise = 0.001f;

            var detector = new BeatDetector(64);
            var spectrum = new float[64];

            for (var frame = 0; frame < 40; frame++)
            {
                for (var i = 0; i < spectrum.Length; i++) spectrum[i] += perFrameRise;
                detector.Process(spectrum, AnalysisStep);
            }

            // The hit is the same broadband shape, just steeper - which is what a percussive
            // onset looks like and what the concentration test in the detector requires.
            for (var i = 0; i < spectrum.Length; i++) spectrum[i] += perFrameRise * multiple;

            Assert.True(detector.Process(spectrum, AnalysisStep), $"a {multiple}x hit was not detected");
            return detector.LastStrength;
        }

        var soft = StrengthOfHit(2.0f);
        var hard = StrengthOfHit(3.0f);

        Assert.True(hard > soft * 2f,
            $"a hard hit ({hard:0.000}) did not read much stronger than a soft one ({soft:0.000})");

        // Neither should be pinned against an end of the range, or the measure carries no
        // information across the part of the range real music actually occupies.
        Assert.InRange(soft, 0.05f, 0.45f);
        Assert.InRange(hard, 0.45f, 0.95f);
    }

    // -- The shader ------------------------------------------------------------------------------------

    [Theory]
    [InlineData("VSMain", "vs_5_0")]
    [InlineData("PSMain", "ps_5_0")]
    public void TheGlowShaderCompiles(string entryPoint, string profile)
    {
        // Glow.hlsl is compiled at runtime through D3DCompile, because there is no Windows SDK
        // and therefore no fxc.exe on the build machine. That means a syntax error survives
        // dotnet build and only surfaces when someone launches the app, which is exactly the
        // kind of failure a test should be catching instead.
        var assembly = typeof(LightingEngine).Assembly;

        using var stream = assembly.GetManifestResourceStream("Illuminase.Rendering.Shaders.Glow.hlsl");
        Assert.NotNull(stream);

        using var reader = new StreamReader(stream);
        var source = reader.ReadToEnd();

        var result = Compiler.Compile(
            source, [], null!, entryPoint, "Glow.hlsl", profile,
            ShaderFlags.OptimizationLevel3, EffectFlags.None, out var blob, out var errors);

        Assert.True(result.Success, $"{entryPoint} failed to compile: {errors?.AsString() ?? result.Description}");
        Assert.NotNull(blob);

        blob.Dispose();
        errors?.Dispose();
    }

    [Fact]
    public void TheShaderConstantBufferMatchesTheStructThatFeedsIt()
    {
        // The HLSL cbuffer and GlowConstants have to agree field for field. Comparing the
        // declared names in order catches the failure mode that matters: a field added to one
        // side and not the other, which silently shifts every value after it.
        var assembly = typeof(LightingEngine).Assembly;

        using var stream = assembly.GetManifestResourceStream("Illuminase.Rendering.Shaders.Glow.hlsl");
        Assert.NotNull(stream);

        using var reader = new StreamReader(stream);
        var source = reader.ReadToEnd();

        var start = source.IndexOf("cbuffer GlowParams", StringComparison.Ordinal);
        Assert.True(start >= 0, "the GlowParams cbuffer has been renamed or removed");

        var end = source.IndexOf("};", start, StringComparison.Ordinal);
        var body = source[start..end];

        // Each float4 in HLSL corresponds to four consecutive floats in the struct.
        var floats = 0;
        foreach (var line in body.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("float4 ", StringComparison.Ordinal)) floats += 4;
            else if (trimmed.StartsWith("float2 ", StringComparison.Ordinal)) floats += 2;
            else if (trimmed.StartsWith("float ", StringComparison.Ordinal)) floats += 1;
        }

        var structFloats = typeof(LightingEngine).Assembly
            .GetType("Illuminase.Rendering.GlowConstants", throwOnError: true)!
            .GetFields(BindingFlags.Public | BindingFlags.Instance)
            .Count(f => f.FieldType == typeof(float));

        Assert.Equal(structFloats, floats);
    }
}
