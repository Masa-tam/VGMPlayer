using System.Text;

namespace VGMPlayer.Native;

/// <summary>
/// Thread-safe handle-free wrappers over libvgmplay Player PCM API 1.0 (part of Player ABI 1.2).
/// </summary>
public static unsafe class VgmPcmApi
{
    public static VgmSampleKey IdentifyCopy(VgmPcmFormat format, ReadOnlySpan<short> samples, VgmPlayLibrary? library = null)
    {
        var lib = library ?? VgmPlayLibrary.Load();
        var rawKey = new VgmPlayerSampleKey { StructSize = (uint)sizeof(VgmPlayerSampleKey) };
        fixed (short* pSamples = samples)
        {
            var status = (VgmStatus)lib.PcmApi->IdentifyCopy((uint)format, pSamples, (ulong)samples.Length, &rawKey);
            if (status != VgmStatus.Ok)
                throw new VgmPlayerException("pcm.identify_copy", status);
        }
        return ConvertSampleKey(rawKey);
    }

    public static VgmPcmDefinitionInfo Analyze(in VgmPcmVoiceStateV1 state, ReadOnlySpan<short> samples, VgmPlayLibrary? library = null)
    {
        var lib = library ?? VgmPlayLibrary.Load();
        var rawState = state;
        rawState.StructSize = (uint)sizeof(VgmPcmVoiceStateV1);
        rawState.Voice.StructSize = (uint)sizeof(VgmVoiceStateV1);

        var rawDef = new VgmPlayerPcmDefinition { StructSize = (uint)sizeof(VgmPlayerPcmDefinition) };
        fixed (short* pSamples = samples)
        {
            var status = (VgmStatus)lib.PcmApi->Analyze(&rawState, pSamples, (ulong)samples.Length, &rawDef);
            if (status != VgmStatus.Ok)
                throw new VgmPlayerException("pcm.analyze", status);
        }
        return ConvertDefinition(rawDef);
    }

    public static VgmPcmDefinitionInfo DefineReference(
        VgmSampleKey key,
        in VgmPcmVoiceStateV1 state,
        double hz,
        double samplesPerSecond,
        VgmPlayLibrary? library = null)
    {
        var lib = library ?? VgmPlayLibrary.Load();
        var rawKey = ToRawSampleKey(key);
        var rawState = state;
        rawState.StructSize = (uint)sizeof(VgmPcmVoiceStateV1);
        rawState.Voice.StructSize = (uint)sizeof(VgmVoiceStateV1);

        var rawDef = new VgmPlayerPcmDefinition { StructSize = (uint)sizeof(VgmPlayerPcmDefinition) };
        var status = (VgmStatus)lib.PcmApi->DefineReference(&rawKey, &rawState, hz, samplesPerSecond, &rawDef);
        if (status != VgmStatus.Ok)
            throw new VgmPlayerException("pcm.define_reference", status);
        return ConvertDefinition(rawDef);
    }

    public static VgmPcmDefinitionInfo DefineCycles(
        VgmSampleKey key,
        in VgmPcmVoiceStateV1 state,
        double cyclesPerSample,
        VgmPlayLibrary? library = null)
    {
        var lib = library ?? VgmPlayLibrary.Load();
        var rawKey = ToRawSampleKey(key);
        var rawState = state;
        rawState.StructSize = (uint)sizeof(VgmPcmVoiceStateV1);
        rawState.Voice.StructSize = (uint)sizeof(VgmVoiceStateV1);

        var rawDef = new VgmPlayerPcmDefinition { StructSize = (uint)sizeof(VgmPlayerPcmDefinition) };
        var status = (VgmStatus)lib.PcmApi->DefineCycles(&rawKey, &rawState, cyclesPerSample, &rawDef);
        if (status != VgmStatus.Ok)
            throw new VgmPlayerException("pcm.define_cycles", status);
        return ConvertDefinition(rawDef);
    }

    public static bool TryResolve(
        VgmSampleKey key,
        in VgmPcmVoiceStateV1 state,
        VgmPcmDefinitionInfo def,
        double a4Hz,
        out VgmPcmPitchInfo pitch,
        VgmPlayLibrary? library = null)
    {
        var lib = library ?? VgmPlayLibrary.Load();
        var rawKey = ToRawSampleKey(key);
        var rawState = state;
        rawState.StructSize = (uint)sizeof(VgmPcmVoiceStateV1);
        rawState.Voice.StructSize = (uint)sizeof(VgmVoiceStateV1);

        var rawDef = new VgmPlayerPcmDefinition
        {
            StructSize = (uint)sizeof(VgmPlayerPcmDefinition),
            Source = (uint)def.Source,
            Key = ToRawSampleKey(def.Key),
            Start = def.Start,
            Loop = def.Loop,
            HasLoop = def.HasLoop ? 1u : 0u,
            CyclesPerSample = def.CyclesPerSample,
            HasPitch = def.HasPitch ? 1u : 0u,
            AnalysisVersion = def.AnalysisVersion,
            AnalysisOffset = def.AnalysisOffset,
            AnalysisCount = def.AnalysisCount,
            HasPeriodicity = def.HasPeriodicity ? 1u : 0u,
            HasConfidence = def.HasConfidence ? 1u : 0u,
            Periodicity = def.Periodicity,
            Confidence = def.Confidence,
        };

        var rawOut = new VgmPlayerPcmPitch
        {
            StructSize = (uint)sizeof(VgmPlayerPcmPitch),
            Note = new VgmPlayerPitch { StructSize = (uint)sizeof(VgmPlayerPitch) },
        };

        var status = (VgmStatus)lib.PcmApi->Resolve(&rawKey, &rawState, &rawDef, a4Hz, &rawOut);
        if (status != VgmStatus.Ok)
        {
            pitch = new VgmPcmPitchInfo(def.Source, false, false, 0.0, null);
            return false;
        }

        pitch = new VgmPcmPitchInfo(
            (VgmPcmSource)rawOut.Source,
            rawOut.HasNote != 0,
            rawOut.HasFrequency != 0,
            rawOut.FrequencyHz,
            rawOut.HasNote != 0 ? ConvertPitch(rawOut.Note) : null);
        return true;
    }

    public static bool TryRelativeSemitones(
        VgmSampleKey current,
        double speed,
        VgmSampleKey reference,
        double referenceSpeed,
        out double semitones,
        VgmPlayLibrary? library = null)
    {
        var lib = library ?? VgmPlayLibrary.Load();
        var rawCur = ToRawSampleKey(current);
        var rawRef = ToRawSampleKey(reference);
        double result = 0.0;
        var status = (VgmStatus)lib.PcmApi->Relative(&rawCur, speed, &rawRef, referenceSpeed, &result);
        if (status != VgmStatus.Ok)
        {
            semitones = 0.0;
            return false;
        }
        semitones = result;
        return true;
    }

    public static string BuildCacheKey(VgmSampleKey key, ulong relStart, bool hasLoop, ulong relLoop)
        => $"pcm-v1|{key.Schema}|{(uint)key.Format}|{key.DecoderVersion}|{key.SampleCount}|{relStart}|{(hasLoop ? relLoop.ToString() : "-")}|{key.Sha256Hex}";

    internal static VgmPitchInfo ConvertPitch(VgmPlayerPitch raw)
    {
        byte* pName = raw.Name;
        int len = 0;
        while (len < 4 && pName[len] != 0)
            len++;
        string name = Encoding.ASCII.GetString(pName, len);
        return new VgmPitchInfo(raw.Midi, raw.Octave, name, raw.Cents);
    }

    internal static VgmSampleKey ConvertSampleKey(VgmPlayerSampleKey raw)
    {
        byte* pHash = raw.Sha256;
        string hex = Convert.ToHexString(new ReadOnlySpan<byte>(pHash, 32));
        return new VgmSampleKey(raw.Schema, (VgmPcmFormat)raw.Format, raw.DecoderVersion, raw.SampleCount, hex);
    }

    private static VgmPlayerSampleKey ToRawSampleKey(VgmSampleKey key)
    {
        var raw = new VgmPlayerSampleKey
        {
            StructSize = (uint)sizeof(VgmPlayerSampleKey),
            Schema = key.Schema,
            Format = (uint)key.Format,
            DecoderVersion = key.DecoderVersion,
            SampleCount = key.SampleCount,
        };
        if (!string.IsNullOrEmpty(key.Sha256Hex))
        {
            byte[] bytes = Convert.FromHexString(key.Sha256Hex);
            int count = Math.Min(bytes.Length, 32);
            byte* pDest = raw.Sha256;
            for (int i = 0; i < count; i++)
                pDest[i] = bytes[i];
        }
        return raw;
    }

    private static VgmPcmDefinitionInfo ConvertDefinition(VgmPlayerPcmDefinition raw) => new(
        (VgmPcmSource)raw.Source,
        ConvertSampleKey(raw.Key),
        raw.Start,
        raw.Loop,
        raw.HasLoop != 0,
        raw.CyclesPerSample,
        raw.HasPitch != 0,
        raw.AnalysisVersion,
        raw.AnalysisOffset,
        raw.AnalysisCount,
        raw.HasPeriodicity != 0,
        raw.Periodicity,
        raw.HasConfidence != 0,
        raw.Confidence);
}
