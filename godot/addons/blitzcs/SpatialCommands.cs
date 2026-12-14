using Blitz3DCS.Audio;
using Blitz3DCS.Engine;
using Vec = System.Numerics.Vector3;

namespace BlitzCS.GodotHost;

public static partial class Commands
{
    private static readonly SceneAudio Spatial = new();

    public static int Load3DSound(string file) => LoadSound(file);
    public static int CreateListener(int parent, float rolloff = 1, float doppler = 1, float distance = 1) =>
        Spatial.Create(CreatePivot, parent, rolloff, doppler, distance);

    public static int EmitSound(int sound, int entity)
    {
        var p = Spatial.Source(entity);
        int id = PlaySound(sound);
        if (id > 0)
        {
            Spatial.Track(id, entity, p);
            Run(() => ApplyEmitter(id, p, Vec.Zero, Scene.GetWorldTransform(Spatial.Listener), Vec.Zero));
        }
        return id;
    }

    private static void UpdateSpatialMain()
    {
        _AudioPruneChannels();
        SceneTransform world = default;
        Vec velocity = default;
        Spatial.Update((t, v) => { world = t; velocity = v; },
            (id, p, v) => ApplyEmitter(id, p, v, world, velocity));
    }

    private static bool ApplyEmitter(int id, Vec p, Vec v, SceneTransform t, Vec velocity)
    {
        if (!_audioChannels.TryGetValue(id, out var channel)) return false;
        var listener = new AudioListenerState(SceneAudio.Vector(t.Position), velocity,
            SceneAudio.Vector(t.BasisZ), SceneAudio.Vector(t.BasisY));
        var right = Vec.Cross(listener.Up, listener.Forward);
        if (right.LengthSquared() < 1e-12f) return true;
        var settings = new AudioSpatialSettings(Spatial.Rolloff, Spatial.Doppler, Spatial.Distance, 343.3f);
        var mix = AudioMixer.SpatialMix(listener, Vec.Normalize(right), settings, new AudioEmitterState(p, v));
        channel.Player.VolumeDb = _AudioVolumeToDb(mix.Volume * channel.BaseVolume);
        channel.Player.PitchScale = Math.Clamp((float)mix.Pitch * channel.BasePitch, _AudioMinPitchScale, _AudioMaxPitchScale);
        _AudioApplyPan(channel, mix.Pan);
        return true;
    }
}
