#nullable enable

using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using Godot;

namespace BlitzCS.GodotHost;

public static partial class Commands
{
    private const float _AudioMinDb = -100.0f;
    private const float _AudioMinLinear = 0.00001f;
    private const float _AudioMinPitchScale = 0.01f;
    private const float _AudioMaxPitchScale = 32.0f;
    private const int _AudioDefaultSampleRate = 44100;

    private static StringName? _audioMasterBus;
    private static readonly Dictionary<int, _AudioSound> _audioSounds = new();
    // ChannelPlaying can reject retired handles on the BASIC thread. Player access stays on the main thread.
    private static readonly ConcurrentDictionary<int, _AudioChannel> _audioChannels = new();
    private static readonly Stack<_AudioPanBus> _audioPanBusPool = new();
    private static readonly List<_AudioPanBus> _audioAllPanBuses = new();

    private static int _audioNextSoundId = 1;
    private static int _audioNextChannelId = 1;
    private static int _audioNextBusId = 1;

    private sealed class _AudioSound
    {
        public _AudioSound(int id, AudioStream stream, int nativeSampleRate, int wavFrameCount)
        {
            Id = id;
            Stream = stream;
            NativeSampleRate = nativeSampleRate;
            WavFrameCount = wavFrameCount;
        }

        public int Id { get; }
        public AudioStream Stream { get; set; }
        public int NativeSampleRate { get; }
        public int WavFrameCount { get; }
        public bool Loop { get; set; }
        public float Volume { get; set; } = 1.0f;
        public float Pan { get; set; }
        public int Pitch { get; set; }
    }

    private sealed class _AudioChannel
    {
        public _AudioChannel(int id, int soundId, AudioStreamPlayer player, int nativeSampleRate, _AudioPanBus? panBus)
        {
            Id = id;
            SoundId = soundId;
            Player = player;
            NativeSampleRate = nativeSampleRate;
            PanBus = panBus;
            Poll = PollMain;
        }

        // Only one BASIC request can be in flight. Reuse the callback,
        // but always read the player's current state on the main thread.
        public Action Poll { get; }
        public int Playing { get; private set; }

        private void PollMain()
        {
            Playing = 0;
            if (!_audioChannels.TryGetValue(Id, out var current) || !ReferenceEquals(current, this)) return;
            if (_AudioChannelAlive(this)) Playing = 1;
            else _AudioReleaseChannel(Id);
        }

        public int Id { get; }
        public int SoundId { get; }
        public float BaseVolume = 1, BasePitch = 1;
        public AudioStreamPlayer Player { get; }
        public int NativeSampleRate { get; }
        public _AudioPanBus? PanBus { get; set; }
        public bool Paused { get; set; }
    }

    private sealed class _AudioPanBus
    {
        public _AudioPanBus(StringName name, AudioEffectPanner panner)
        {
            Name = name;
            Panner = panner;
        }

        public StringName Name { get; }
        public AudioEffectPanner Panner { get; }
    }

    public static int LoadSound(string filename)
    {
        if (string.IsNullOrWhiteSpace(filename))
        {
            return 0;
        }

        // Build a private stream on the BASIC worker. Only publish the completed
        // resource and interact with scene-tree audio players on the main thread.
        if (!_AudioLoadStream(PathFor(filename), out var stream, out var sampleRate, out var wavFrameCount)
            || stream is null) return 0;

        return Call(() =>
        {
            _AudioPruneChannels();
            var id = _audioNextSoundId++;
            _audioSounds[id] = new _AudioSound(id, stream, sampleRate, wavFrameCount);
            return id;
        });
    }

    public static void FreeSound(int sound)
    {
        if (sound <= 0)
        {
            return;
        }

        Run(() =>
        {
            _AudioPruneChannels();

            if (!_audioSounds.Remove(sound))
            {
                return;
            }

            List<int>? channelsToStop = null;
            foreach (var kv in _audioChannels)
            {
                if (kv.Value.SoundId == sound)
                {
                    channelsToStop ??= new List<int>();
                    channelsToStop.Add(kv.Key);
                }
            }

            if (channelsToStop is not null)
            {
                foreach (var channelId in channelsToStop)
                {
                    _AudioReleaseChannel(channelId);
                }
            }
        });
    }

    public static void LoopSound(int sound)
    {
        if (sound <= 0)
        {
            return;
        }

        Run(() =>
        {
            _AudioPruneChannels();

            if (!_audioSounds.TryGetValue(sound, out var entry) || entry.Loop)
            {
                return;
            }

            entry.Loop = true;

            // Avoid retroactively turning an already-playing non-looping channel into a loop.
            var hasActiveChannel = false;
            foreach (var ch in _audioChannels.Values)
            {
                if (ch.SoundId == sound)
                {
                    hasActiveChannel = true;
                    break;
                }
            }

            if (hasActiveChannel && entry.Stream.Duplicate() is AudioStream duplicated)
            {
                entry.Stream = duplicated;
            }

            _AudioApplyLoop(entry.Stream, true, entry.WavFrameCount);
        });
    }

    public static void SoundPitch(int sound, int pitch)
    {
        if (sound <= 0 || pitch <= 0)
        {
            return;
        }

        Run(() =>
        {
            if (_audioSounds.TryGetValue(sound, out var entry))
            {
                entry.Pitch = pitch;
            }
        });
    }

    public static void SoundVolume(int sound, float volume)
    {
        if (sound <= 0 || !float.IsFinite(volume))
        {
            return;
        }

        var clamped = Math.Clamp(volume, 0.0f, 1.0f);
        Run(() =>
        {
            if (_audioSounds.TryGetValue(sound, out var entry))
            {
                entry.Volume = clamped;
            }
        });
    }

    public static void SoundPan(int sound, float pan)
    {
        if (sound <= 0 || !float.IsFinite(pan))
        {
            return;
        }

        var clamped = Math.Clamp(pan, -1.0f, 1.0f);
        Run(() =>
        {
            if (_audioSounds.TryGetValue(sound, out var entry))
            {
                entry.Pan = clamped;
            }
        });
    }

    public static int PlaySound(int sound)
    {
        if (sound <= 0)
        {
            return 0;
        }

        return Call(() =>
        {
            _AudioPruneChannels();

            if (!_audioSounds.TryGetValue(sound, out var entry))
            {
                return 0;
            }

            return _AudioStartPlayback(entry.Id, entry.Stream, entry.NativeSampleRate, entry.Volume, entry.Pan, entry.Pitch);
        });
    }

    public static int PlayMusic(string midifile)
    {
        if (string.IsNullOrWhiteSpace(midifile))
        {
            return 0;
        }

        return Call(() =>
        {
            _AudioPruneChannels();

            var resolvedPath = PathFor(midifile);
            if (!_AudioLoadStream(resolvedPath, out var stream, out var sampleRate, out _) || stream is null)
            {
                return 0;
            }

            return _AudioStartPlayback(0, stream, sampleRate, 1.0f, 0.0f, 0);
        });
    }

    public static void StopChannel(int channel)
    {
        if (channel <= 0)
        {
            return;
        }

        Run(() =>
        {
            _AudioPruneChannels();
            _AudioReleaseChannel(channel);
        });
    }

    public static void PauseChannel(int channel)
    {
        if (channel <= 0)
        {
            return;
        }

        Run(() =>
        {
            _AudioPruneChannels();

            if (_audioChannels.TryGetValue(channel, out var ch) && GodotObject.IsInstanceValid(ch.Player))
            {
                ch.Paused = true;
                ch.Player.StreamPaused = true;
            }
        });
    }

    public static void ResumeChannel(int channel)
    {
        if (channel <= 0)
        {
            return;
        }

        Run(() =>
        {
            _AudioPruneChannels();

            if (_audioChannels.TryGetValue(channel, out var ch) && GodotObject.IsInstanceValid(ch.Player) && ch.Paused)
            {
                ch.Paused = false;
                ch.Player.StreamPaused = false;
            }
        });
    }

    public static void ChannelPitch(int channel, int pitch)
    {
        if (channel <= 0 || pitch <= 0)
        {
            return;
        }

        Run(() =>
        {
            _AudioPruneChannels();

            if (_audioChannels.TryGetValue(channel, out var ch) && GodotObject.IsInstanceValid(ch.Player))
            {
                ch.Player.PitchScale = ch.BasePitch = _AudioComputePitchScale(pitch, ch.NativeSampleRate);
            }
        });
    }

    public static void ChannelVolume(int channel, float volume)
    {
        if (channel <= 0 || !float.IsFinite(volume))
        {
            return;
        }

        var clamped = Math.Clamp(volume, 0.0f, 1.0f);
        Run(() =>
        {
            _AudioPruneChannels();

            if (_audioChannels.TryGetValue(channel, out var ch) && GodotObject.IsInstanceValid(ch.Player))
            {
                ch.BaseVolume = clamped;
                ch.Player.VolumeDb = _AudioVolumeToDb(clamped);
            }
        });
    }

    public static void ChannelPan(int channel, float pan)
    {
        if (channel <= 0 || !float.IsFinite(pan))
        {
            return;
        }

        var clamped = Math.Clamp(pan, -1.0f, 1.0f);
        Run(() =>
        {
            _AudioPruneChannels();

            if (_audioChannels.TryGetValue(channel, out var ch) && GodotObject.IsInstanceValid(ch.Player))
            {
                _AudioApplyPan(ch, clamped);
            }
        });
    }

    public static int ChannelPlaying(int channel)
    {
        if (!_audioChannels.TryGetValue(channel, out var ch)) return 0;
        Run(ch.Poll);
        return ch.Playing;
    }

    internal static bool PrepareAudioShutdown()
    {
        if (_audioNextChannelId == 1) return false;
        ResetAudio();
        return true;
    }

    internal static void ResetAudio()
    {
        foreach (int channel in _audioChannels.Keys.ToArray()) _AudioReleaseChannel(channel);
        _audioSounds.Clear();
        _audioPanBusPool.Clear();

        for (var i = _audioAllPanBuses.Count - 1; i >= 0; i--)
        {
            var idx = AudioServer.GetBusIndex(_audioAllPanBuses[i].Name);
            if (idx > 0)
            {
                AudioServer.RemoveBus(idx);
            }
        }

        foreach (var bus in _audioAllPanBuses)
        {
            bus.Name.Dispose();
            bus.Panner.Dispose();
        }
        _audioAllPanBuses.Clear();
        _audioMasterBus?.Dispose();
        _audioMasterBus = null;
        _audioNextSoundId = 1;
        _audioNextChannelId = 1;
        _audioNextBusId = 1;
    }

    private static StringName _AudioMasterBus() => _audioMasterBus ??= new StringName("Master");

    private static int _AudioStartPlayback(int soundId, AudioStream stream, int nativeSampleRate, float volume, float pan, int pitch)
    {
        if (Host is null || !GodotObject.IsInstanceValid(Host))
        {
            return 0;
        }

        var channelId = _audioNextChannelId++;
        var player = new AudioStreamPlayer
        {
            Stream = stream,
            VolumeDb = _AudioVolumeToDb(volume),
            PitchScale = _AudioComputePitchScale(pitch, nativeSampleRate),
            Bus = _AudioMasterBus()
        };

        _AudioPanBus? panBus = null;
        if (MathF.Abs(pan) > 0.0001f)
        {
            panBus = _AudioAcquirePanBus();
            panBus.Panner.Pan = Math.Clamp(pan, -1.0f, 1.0f);
            player.Bus = panBus.Name;
        }

        var channel = new _AudioChannel(channelId, soundId, player, nativeSampleRate, panBus)
        { BaseVolume = volume, BasePitch = player.PitchScale };
        _audioChannels[channelId] = channel;

        player.Finished += () => _AudioOnPlayerFinished(channelId, player);
        Host.AddChild(player);
        player.Play();

        return channelId;
    }

    private static void _AudioOnPlayerFinished(int channelId, AudioStreamPlayer player)
    {
        if (_audioChannels.TryGetValue(channelId, out var ch) && ReferenceEquals(ch.Player, player) && !ch.Paused)
        {
            _AudioReleaseChannel(channelId);
        }
    }

    private static bool _AudioChannelAlive(_AudioChannel ch) =>
        GodotObject.IsInstanceValid(ch.Player) && (ch.Paused || ch.Player.Playing);

    private static void _AudioPruneChannels()
    {
        if (_audioChannels.Count == 0)
        {
            return;
        }

        List<int>? stale = null;
        foreach (var kv in _audioChannels)
        {
            var ch = kv.Value;
            if (!_AudioChannelAlive(ch))
            {
                stale ??= new List<int>();
                stale.Add(kv.Key);
            }
        }

        if (stale is not null)
        {
            foreach (var id in stale)
            {
                _AudioReleaseChannel(id);
            }
        }
    }

    private static void _AudioReleaseChannel(int channelId)
    {
        if (!_audioChannels.TryRemove(channelId, out var ch))
        {
            return;
        }

        if (GodotObject.IsInstanceValid(ch.Player))
        {
            ch.Player.Stop();
            ch.Player.Stream = null;
            ch.Player.QueueFree();
        }

        if (ch.PanBus is not null)
        {
            _AudioReturnPanBus(ch.PanBus);
            ch.PanBus = null;
        }
    }

    private static void _AudioApplyPan(_AudioChannel ch, float pan)
    {
        if (MathF.Abs(pan) <= 0.0001f)
        {
            ch.Player.Bus = _AudioMasterBus();
            if (ch.PanBus is not null)
            {
                _AudioReturnPanBus(ch.PanBus);
                ch.PanBus = null;
            }
            return;
        }

        ch.PanBus ??= _AudioAcquirePanBus();
        ch.PanBus.Panner.Pan = pan;
        ch.Player.Bus = ch.PanBus.Name;
    }

    private static _AudioPanBus _AudioAcquirePanBus()
    {
        while (_audioPanBusPool.Count > 0)
        {
            var pooled = _audioPanBusPool.Pop();
            if (AudioServer.GetBusIndex(pooled.Name) > 0)
            {
                pooled.Panner.Pan = 0.0f;
                return pooled;
            }
        }

        var rawName = $"BlitzCS_AudioPan_{_audioNextBusId++}";
        var busName = new StringName(rawName);
        AudioServer.AddBus();
        var busIdx = AudioServer.BusCount - 1;
        AudioServer.SetBusName(busIdx, rawName);
        AudioServer.SetBusSend(busIdx, _AudioMasterBus());

        var panner = new AudioEffectPanner { Pan = 0.0f };
        AudioServer.AddBusEffect(busIdx, panner);

        var bus = new _AudioPanBus(busName, panner);
        _audioAllPanBuses.Add(bus);
        return bus;
    }

    private static void _AudioReturnPanBus(_AudioPanBus bus)
    {
        if (AudioServer.GetBusIndex(bus.Name) > 0)
        {
            bus.Panner.Pan = 0.0f;
            _audioPanBusPool.Push(bus);
        }
    }

    private static void _AudioApplyLoop(AudioStream stream, bool loop, int wavFrameCount)
    {
        switch (stream)
        {
            case AudioStreamWav wav:
                wav.LoopBegin = 0;
                if (wavFrameCount > 0)
                {
                    wav.LoopEnd = wavFrameCount;
                }
                wav.LoopMode = loop ? AudioStreamWav.LoopModeEnum.Forward : AudioStreamWav.LoopModeEnum.Disabled;
                break;

            case AudioStreamOggVorbis ogg:
                ogg.Loop = loop;
                break;

            case AudioStreamMP3 mp3:
                mp3.Loop = loop;
                break;
        }
    }

    private static float _AudioVolumeToDb(float volume)
    {
        if (volume <= _AudioMinLinear)
        {
            return _AudioMinDb;
        }

        return 20.0f * MathF.Log10(volume);
    }

    private static float _AudioComputePitchScale(int pitchHz, int nativeSampleRate)
    {
        if (pitchHz <= 0)
        {
            return 1.0f;
        }

        var baseRate = nativeSampleRate > 0 ? nativeSampleRate : _AudioDefaultSampleRate;
        var scale = (float)pitchHz / baseRate;
        return Math.Clamp(scale, _AudioMinPitchScale, _AudioMaxPitchScale);
    }

    private static bool _AudioLoadStream(string resolvedPath, out AudioStream? stream, out int sampleRate, out int wavFrameCount)
    {
        stream = null;
        sampleRate = _AudioDefaultSampleRate;
        wavFrameCount = 0;

        if (string.IsNullOrWhiteSpace(resolvedPath))
        {
            return false;
        }

        var bytes = _AudioReadBytes(resolvedPath);
        if (bytes is not null && bytes.Length > 0)
        {
            var ext = System.IO.Path.GetExtension(resolvedPath);
            if (ext.Equals(".wav", StringComparison.OrdinalIgnoreCase) || _AudioLooksLikeWav(bytes))
            {
                var wav = _AudioLoadWav(bytes, out sampleRate, out wavFrameCount);
                if (wav is not null)
                {
                    stream = wav;
                    return true;
                }
                return false;
            }

            if (ext.Equals(".ogg", StringComparison.OrdinalIgnoreCase) || _AudioLooksLikeOgg(bytes))
            {
                var ogg = AudioStreamOggVorbis.LoadFromBuffer(bytes);
                if (ogg is not null)
                {
                    ogg.Loop = false;
                    sampleRate = _AudioReadOggSampleRate(bytes);
                    stream = ogg;
                    return true;
                }
                return false;
            }

            if (ext.Equals(".mp3", StringComparison.OrdinalIgnoreCase) || _AudioLooksLikeMp3(bytes))
            {
                if (!_AudioTryReadMp3SampleRate(bytes, out sampleRate))
                {
                    return false;
                }

                var mp3 = new AudioStreamMP3
                {
                    Data = bytes,
                    Loop = false
                };
                stream = mp3;
                return true;
            }

            return false;
        }

        if (ResourceLoader.Exists(resolvedPath))
        {
            var loaded = ResourceLoader.Load<AudioStream>(resolvedPath);
            if (loaded is not null)
            {
                if (loaded.Duplicate() is AudioStream copy)
                {
                    loaded = copy;
                }

                stream = loaded;
                if (loaded is AudioStreamWav wav)
                {
                    sampleRate = wav.MixRate > 0 ? wav.MixRate : _AudioDefaultSampleRate;
                    var bytesPerSample = wav.Format == AudioStreamWav.FormatEnum.Format8Bits ? 1 : 2;
                    var frameBytes = bytesPerSample * (wav.Stereo ? 2 : 1);
                    if (frameBytes > 0 && wav.Data is not null)
                    {
                        wavFrameCount = wav.Data.Length / frameBytes;
                    }
                }
                _AudioApplyLoop(loaded, false, wavFrameCount);
                return true;
            }
        }

        return false;
    }

    private static byte[]? _AudioReadBytes(string path)
    {
        try
        {
            if (Godot.FileAccess.FileExists(path))
            {
                var data = Godot.FileAccess.GetFileAsBytes(path);
                if (data is { Length: > 0 })
                {
                    return data;
                }
            }

            var diskPath = path.StartsWith("res://", StringComparison.OrdinalIgnoreCase) ||
                           path.StartsWith("user://", StringComparison.OrdinalIgnoreCase)
                ? ProjectSettings.GlobalizePath(path)
                : path;

            if (!string.IsNullOrWhiteSpace(diskPath) && File.Exists(diskPath))
            {
                return File.ReadAllBytes(diskPath);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return null;
    }

    private static bool _AudioLooksLikeWav(byte[] bytes)
    {
        return bytes.Length >= 12 &&
               bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F' &&
               bytes[8] == (byte)'W' && bytes[9] == (byte)'A' && bytes[10] == (byte)'V' && bytes[11] == (byte)'E';
    }

    private static bool _AudioLooksLikeOgg(byte[] bytes)
    {
        return bytes.Length >= 4 &&
               bytes[0] == (byte)'O' && bytes[1] == (byte)'g' && bytes[2] == (byte)'g' && bytes[3] == (byte)'S';
    }

    private static bool _AudioLooksLikeMp3(byte[] bytes)
    {
        return (bytes.Length >= 3 && bytes[0] == (byte)'I' && bytes[1] == (byte)'D' && bytes[2] == (byte)'3') ||
               (bytes.Length >= 2 && bytes[0] == 0xFF && (bytes[1] & 0xE0) == 0xE0);
    }

    private static AudioStreamWav? _AudioLoadWav(byte[] bytes, out int sampleRate, out int frameCount)
    {
        sampleRate = _AudioDefaultSampleRate;
        frameCount = 0;

        if (!_AudioLooksLikeWav(bytes))
        {
            return null;
        }

        var hasFmt = false;
        var hasData = false;
        ushort formatTag = 0;
        ushort channels = 0;
        int rate = 0;
        ushort bitsPerSample = 0;
        int pcmOffset = 0;
        int pcmLength = 0;

        var offset = 12;
        while (offset + 8 <= bytes.Length)
        {
            var chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 4, 4));
            var dataOffset = offset + 8;
            var available = bytes.Length - dataOffset;

            if (bytes[offset] == (byte)'f' && bytes[offset + 1] == (byte)'m' &&
                bytes[offset + 2] == (byte)'t' && bytes[offset + 3] == (byte)' ')
            {
                if (chunkSize < 16 || available < 16)
                {
                    return null;
                }

                var fmt = bytes.AsSpan(dataOffset);
                formatTag = BinaryPrimitives.ReadUInt16LittleEndian(fmt.Slice(0, 2));
                channels = BinaryPrimitives.ReadUInt16LittleEndian(fmt.Slice(2, 2));
                rate = BinaryPrimitives.ReadInt32LittleEndian(fmt.Slice(4, 4));
                bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(fmt.Slice(14, 2));

                if (formatTag == 0xFFFE && chunkSize >= 40 && available >= 40)
                {
                    formatTag = BinaryPrimitives.ReadUInt16LittleEndian(fmt.Slice(24, 2));
                }

                hasFmt = true;
            }
            else if (bytes[offset] == (byte)'d' && bytes[offset + 1] == (byte)'a' &&
                     bytes[offset + 2] == (byte)'t' && bytes[offset + 3] == (byte)'a')
            {
                pcmOffset = dataOffset;
                pcmLength = (int)Math.Min(chunkSize, (uint)Math.Max(0, available));
                hasData = true;
            }

            if (hasFmt && hasData)
            {
                break;
            }

            var paddedSize = (long)chunkSize + (chunkSize & 1u);
            var nextOffset = dataOffset + paddedSize;
            if (nextOffset <= offset || nextOffset > bytes.Length)
            {
                break;
            }

            offset = (int)nextOffset;
        }

        if (!hasFmt || !hasData || rate <= 0 || channels == 0 || pcmLength <= 0)
        {
            return null;
        }

        var stereo = channels >= 2;
        var outChannels = stereo ? 2 : 1;
        AudioStreamWav.FormatEnum wavFormat;
        byte[] outData;

        if (formatTag == 1 && bitsPerSample == 8)
        {
            var srcFrameBytes = channels;
            frameCount = pcmLength / srcFrameBytes;
            if (frameCount <= 0)
            {
                return null;
            }

            wavFormat = AudioStreamWav.FormatEnum.Format8Bits;
            outData = new byte[frameCount * outChannels];
            for (var f = 0; f < frameCount; f++)
            {
                var srcBase = pcmOffset + f * srcFrameBytes;
                var dstBase = f * outChannels;
                for (var c = 0; c < outChannels; c++)
                {
                    // WAV 8-bit PCM is unsigned [0..255]; Godot Format8Bits expects signed [-128..127].
                    outData[dstBase + c] = (byte)(bytes[srcBase + c] ^ 0x80);
                }
            }
        }
        else if (formatTag == 1 && bitsPerSample == 16)
        {
            var srcFrameBytes = channels * 2;
            frameCount = pcmLength / srcFrameBytes;
            if (frameCount <= 0)
            {
                return null;
            }

            wavFormat = AudioStreamWav.FormatEnum.Format16Bits;
            if (channels == outChannels)
            {
                var byteLen = frameCount * srcFrameBytes;
                outData = new byte[byteLen];
                Buffer.BlockCopy(bytes, pcmOffset, outData, 0, byteLen);
            }
            else
            {
                outData = new byte[frameCount * outChannels * 2];
                for (var f = 0; f < frameCount; f++)
                {
                    var srcBase = pcmOffset + f * srcFrameBytes;
                    var dstBase = f * outChannels * 2;
                    for (var c = 0; c < outChannels; c++)
                    {
                        outData[dstBase + c * 2] = bytes[srcBase + c * 2];
                        outData[dstBase + c * 2 + 1] = bytes[srcBase + c * 2 + 1];
                    }
                }
            }
        }
        else if (formatTag == 1 && bitsPerSample == 24)
        {
            var srcFrameBytes = channels * 3;
            frameCount = pcmLength / srcFrameBytes;
            if (frameCount <= 0)
            {
                return null;
            }

            wavFormat = AudioStreamWav.FormatEnum.Format16Bits;
            outData = new byte[frameCount * outChannels * 2];
            for (var f = 0; f < frameCount; f++)
            {
                var srcBase = pcmOffset + f * srcFrameBytes;
                var dstBase = f * outChannels * 2;
                for (var c = 0; c < outChannels; c++)
                {
                    outData[dstBase + c * 2] = bytes[srcBase + c * 3 + 1];
                    outData[dstBase + c * 2 + 1] = bytes[srcBase + c * 3 + 2];
                }
            }
        }
        else if (formatTag == 1 && bitsPerSample == 32)
        {
            var srcFrameBytes = channels * 4;
            frameCount = pcmLength / srcFrameBytes;
            if (frameCount <= 0)
            {
                return null;
            }

            wavFormat = AudioStreamWav.FormatEnum.Format16Bits;
            outData = new byte[frameCount * outChannels * 2];
            for (var f = 0; f < frameCount; f++)
            {
                var srcBase = pcmOffset + f * srcFrameBytes;
                var dstBase = f * outChannels * 2;
                for (var c = 0; c < outChannels; c++)
                {
                    outData[dstBase + c * 2] = bytes[srcBase + c * 4 + 2];
                    outData[dstBase + c * 2 + 1] = bytes[srcBase + c * 4 + 3];
                }
            }
        }
        else if (formatTag == 3 && bitsPerSample == 32)
        {
            var srcFrameBytes = channels * 4;
            frameCount = pcmLength / srcFrameBytes;
            if (frameCount <= 0)
            {
                return null;
            }

            wavFormat = AudioStreamWav.FormatEnum.Format16Bits;
            outData = new byte[frameCount * outChannels * 2];
            for (var f = 0; f < frameCount; f++)
            {
                var srcBase = pcmOffset + f * srcFrameBytes;
                var dstBase = f * outChannels * 2;
                for (var c = 0; c < outChannels; c++)
                {
                    var sample = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(srcBase + c * 4, 4));
                    var clamped = float.IsFinite(sample) ? Math.Clamp(sample, -1.0f, 1.0f) : 0.0f;
                    var pcm16 = (short)MathF.Round(clamped * 32767.0f);
                    BinaryPrimitives.WriteInt16LittleEndian(outData.AsSpan(dstBase + c * 2, 2), pcm16);
                }
            }
        }
        else
        {
            return null;
        }

        sampleRate = rate;
        return new AudioStreamWav
        {
            Format = wavFormat,
            MixRate = rate,
            Stereo = stereo,
            Data = outData,
            LoopMode = AudioStreamWav.LoopModeEnum.Disabled,
            LoopBegin = 0,
            LoopEnd = frameCount
        };
    }

    private static int _AudioReadOggSampleRate(byte[] bytes)
    {
        var limit = Math.Min(bytes.Length - 16, 256);
        for (var i = 0; i <= limit; i++)
        {
            if (bytes[i] == 0x01 &&
                bytes[i + 1] == (byte)'v' && bytes[i + 2] == (byte)'o' &&
                bytes[i + 3] == (byte)'r' && bytes[i + 4] == (byte)'b' &&
                bytes[i + 5] == (byte)'i' && bytes[i + 6] == (byte)'s')
            {
                var rate = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(i + 12, 4));
                if (rate > 0)
                {
                    return rate;
                }
            }
        }

        return _AudioDefaultSampleRate;
    }

    private static bool _AudioTryReadMp3SampleRate(byte[] bytes, out int sampleRate)
    {
        sampleRate = _AudioDefaultSampleRate;
        if (bytes.Length < 4)
        {
            return false;
        }

        var start = 0;
        if (bytes.Length >= 10 && bytes[0] == (byte)'I' && bytes[1] == (byte)'D' && bytes[2] == (byte)'3')
        {
            var tagSize = ((bytes[6] & 0x7F) << 21) |
                          ((bytes[7] & 0x7F) << 14) |
                          ((bytes[8] & 0x7F) << 7) |
                          (bytes[9] & 0x7F);
            var footerSize = (bytes[5] & 0x10) != 0 ? 10 : 0;
            start = 10 + tagSize + footerSize;
        }

        if (start < 0 || start + 4 > bytes.Length)
        {
            return false;
        }

        var end = Math.Min(bytes.Length - 4, start + 65536);
        for (var i = start; i <= end; i++)
        {
            if (bytes[i] == 0xFF && (bytes[i + 1] & 0xE0) == 0xE0)
            {
                var versionBits = (bytes[i + 1] >> 3) & 0x03;
                var layerBits = (bytes[i + 1] >> 1) & 0x03;
                var bitrateIdx = (bytes[i + 2] >> 4) & 0x0F;
                var srIdx = (bytes[i + 2] >> 2) & 0x03;

                if (versionBits == 1 || layerBits == 0 || bitrateIdx == 15 || srIdx == 3)
                {
                    continue;
                }

                sampleRate = (versionBits, srIdx) switch
                {
                    (3, 0) => 44100,
                    (3, 1) => 48000,
                    (3, 2) => 32000,
                    (2, 0) => 22050,
                    (2, 1) => 24000,
                    (2, 2) => 16000,
                    (0, 0) => 11025,
                    (0, 1) => 12000,
                    (0, 2) => 8000,
                    _ => _AudioDefaultSampleRate
                };
                return true;
            }
        }

        return false;
    }
}
