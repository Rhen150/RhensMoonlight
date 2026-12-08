using System.Diagnostics;
using System.Reflection;
using System.Text.Json.Nodes;
using Brutal.Collections;
using Brutal.Numerics;
using HarmonyLib;
using KSA;
using KSA.Rendering.Lighting;

namespace Moonlight;

/// <summary>
/// Nights that are dark but not black.
///
/// Why: KSA lights a surface with the Sun, with the sky's glow (which comes from the Sun through the
/// atmosphere), with the planet's own shine on a craft, and with lamps. Once the Sun is well down none of
/// those is left, so the ground and the craft are pure black. The shaders have no smallest light to raise
/// (checked in Common/Lighting.glsl, 2026-12-04), so the light has to be put in as lights.
///
/// Three things, each with a strength in Tune:
///
///   Moonlight   One game light at the place of whichever other body shines most on the camera's spot:
///               on Earth the Moon, on the Moon the Earth. Its strength follows the real rule for a lit
///               ball: how big it looks, how much of its lit side faces the camera (its phase), and how
///               much sunlight it gets. So a new Moon gives nothing and a full one the most. The light has
///               no shadows, so it is faded out as the body sets behind the horizon; without that it would
///               light a craft through the ground.
///   Starlight   A weak light from straight overhead, on whenever the Sun is hidden by the body the camera
///               is at. Three weaker ones from low in the sky reach walls and the craft's sides. Those
///               three go only to the game's list for meshes, not to the ground's: the ground takes just
///               its eight strongest lights and a site's own lamps need those places.
///   Night eyes  The picture's exposure goes up as the Sun goes down, like eyes getting used to the dark.
///               The game's own exposure setting is read each frame and never changed; the mod multiplies
///               the copy the game hands to its last drawing step.
///
/// The lights are given to the game each time it prepares a view (a postfix on Universe.UpdateRenderData,
/// after the game has emptied its light list and before it packs it), through the game's own
/// LightSystem.CreateLightInstance, in the camera's own frame ("ego": metres from the camera, ecliptic axes).
///
/// A game light fades with distance (1/d^2, and to nothing at its range). To light everything in view
/// evenly, the lights stand very far off and are made strong by the square of that distance.
///
/// The numbers in Tune were set by eye. The KsaBridge command "night" reads and sets them in a running game.
/// </summary>
internal static class Night
{
    /// <summary>Everything set by eye. Public fields so the "night" command can set them by name.</summary>
    public static class Tune
    {
        public static float On = 1f;                 // 0 switches the whole mod off
        public static float Force = -1f;             // -1: night by the Sun; 0..1: that much night, for tests
        public static float FromDeg = -1f;           // the Sun's height at which night begins (starlight, eyes)
        public static float FullDeg = -9f;           // and at which it is full night
        public static float Eyes = 3f;               // how many times brighter the picture is at full night
        public static float EyesSeconds = 1.5f;      // how fast the eyes follow, seconds
        public static float EyesLowKm = 30f;         // night eyes are whole below this height
        public static float EyesHighKm = 150f;       // and at EyesInSpace of their strength above this one
        public static float EyesInSpace = 0f;        //   (from orbit the lit edge of the planet is in view)
        public static float Moon = 0.02f;            // a full Moon overhead on Earth, as a part of sunlight
        public static float ShineMax = 0.08f;        // the most any body's shine may be (Earth seen from the Moon)
        public static float MoonTint = 1f;           // 0 white light, 1 the pale blue
        public static float Star = 0.004f;           // starlight on level ground, as a part of sunlight
        public static float StarFill = 0.35f;        // each of the three low lights against the one overhead
        public static float FillDeg = 20f;           // how high the three low lights stand
    }

    /// <summary>A full Moon overhead on Earth by the rule below with the Moon's real size and distance: the
    /// unit Tune.Moon is given in.</summary>
    private const double FullMoon = Albedo * (2.0 / 3.0) * (1737.4e3 / 384400e3) * (1737.4e3 / 384400e3);
    private const double Albedo = 0.12;              // the game gives its bodies none; the Moon's for all
    private const double StarDistance = 1.0e8;       // metres from the camera to the starlight's lights
    private const double FarLimit = 1.0e9;           // the farthest a light is put; farther bodies are brought in
    private static readonly float3 MoonBlue = new(0.72f, 0.83f, 1.0f);
    private static readonly float3 StarBlue = new(0.80f, 0.86f, 1.0f);

    // what the "night" command reports, from the main view
    private static double _night, _sunDeg, _eyes = 1.0, _shine, _shineDeg, _phase, _altKm;
    private static string _body = "";
    private static int _lights;
    private static bool _failed, _bridgeDone;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static double _lastEyes, _bridgeNext;

    private static readonly AccessTools.FieldRef<Program, CompositeData>? Composite = Ref<Program, CompositeData>("_compositePushConstantData");
    private static readonly AccessTools.FieldRef<ClusteredLightSystem, int>? PointCount = Ref<ClusteredLightSystem, int>("_pointLightCount");
    private static readonly FieldInfo? MeshLights = AccessTools.Field(typeof(ClusteredLightSystem), "_lightCollection");

    private static AccessTools.FieldRef<T, F>? Ref<T, F>(string name) where T : class
    {
        try
        {
            return AccessTools.FieldRefAccess<T, F>(name);
        }
        catch (Exception e)
        {
            Log.Warn($"{typeof(T).Name}.{name} was not found ({e.Message}); the part that needs it is off");
            return null;
        }
    }

    private static double Smooth(double a, double b, double x)
    {
        double t = Math.Clamp((x - a) / (b - a), 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
    }

    private const double Deg = 180.0 / Math.PI;

    [HarmonyPatch(typeof(Universe), nameof(Universe.UpdateRenderData))]
    private static class EachView
    {
        [HarmonyPostfix]
        private static void Postfix(IViewport viewport)
        {
            if (_failed) return;
            try
            {
                Frame(viewport, ReferenceEquals(viewport, Program.MainViewport));
            }
            catch (Exception e)
            {
                _failed = true;
                Log.Error($"switched off: {e}");
                Restore();
            }
        }
    }

    private static void Frame(IViewport viewport, bool main)
    {
        Camera? camera = viewport.GetCamera();
        StellarBody? sun = Universe.WorldSun;
        CelestialSystem? system = Universe.CurrentSystem;
        if (camera is null || sun is null || system is null || Tune.On <= 0f)
        {
            if (main) { _night = 0; _lights = 0; _shine = 0; _body = ""; Eyes(0, 0); }
            return;
        }
        double3 camEcl = camera.PositionEcl;
        double3 toSun = sun.GetPositionEcl() - camEcl;
        double sunDist = toSun.Length();
        if (sunDist < 1.0) return;
        double3 sunDir = toSun / sunDist;

        // The body the camera is at: which way is up, how far the horizon dips below level from this height,
        // and whether the Sun is behind it.
        Celestial? near = camera.NearbyCelestial;
        double3 up = double3.UnitZ;
        double dip = 0.0, altKm = 0.0, night = 0.0, sunDeg = 90.0;
        if (near is not null)
        {
            double3 rel = camEcl - near.GetPositionEcl();
            double r = rel.Length(), radius = near.MeanRadius;
            if (r > 1.0)
            {
                up = rel / r;
                dip = r > radius ? Math.Acos(radius / r) : 0.0;
                altKm = (r - radius) * 0.001;
                sunDeg = (Math.Asin(Math.Clamp(double3.Dot(up, sunDir), -1.0, 1.0)) + dip) * Deg;
                night = 1.0 - Smooth(Tune.FullDeg, Tune.FromDeg, sunDeg);
            }
        }
        if (Tune.Force >= 0f) night = Math.Clamp(Tune.Force, 0f, 1f);

        float sunE = MathF.Max(Universe.SunlightColor.X, MathF.Max(Universe.SunlightColor.Y, Universe.SunlightColor.Z));
        ILightSystem lights = Program.LightSystem;
        int count = 0;

        // ---- moonlight: the body that shines most on this spot
        Celestial? best = null;
        double bestE = 0.0, bestDeg = 0.0, bestPhase = 0.0, bestDist = 1.0;
        double3 bestDir = default;
        for (int i = 0; i < system.Count; i++)
        {
            if (system.GetIndex(i) is not Celestial body || ReferenceEquals(body, near)) continue;
            double3 bodyEcl = body.GetPositionEcl();
            double3 toBody = bodyEcl - camEcl;
            double d = toBody.Length(), radius = body.MeanRadius;
            if (d < radius * 1.5) continue;
            double3 dir = toBody / d;
            double3 bodyToSun = sun.GetPositionEcl() - bodyEcl;
            double bodySun = bodyToSun.Length();
            if (bodySun < 1.0) continue;
            // phase angle: at the body, between the Sun and the camera. 0 is full, 180 degrees is new.
            double a = Math.Acos(Math.Clamp(double3.Dot(bodyToSun / bodySun, -dir), -1.0, 1.0));
            double phase = (Math.Sin(a) + (Math.PI - a) * Math.Cos(a)) / Math.PI;      // a matte ball's light, 1 when full
            double e = Albedo * (2.0 / 3.0) * phase * (radius / d) * (radius / d) * (sunDist / bodySun) * (sunDist / bodySun);
            double deg = 90.0;
            if (near is not null)
            {
                deg = (Math.Asin(Math.Clamp(double3.Dot(up, dir), -1.0, 1.0)) + dip) * Deg;
                e *= Smooth(-1.0, 4.0, deg);                                            // set behind the horizon
            }
            if (e <= bestE) continue;
            best = body; bestE = e; bestDeg = deg; bestPhase = phase; bestDist = d; bestDir = dir;
        }
        double shine = Math.Min(bestE / FullMoon * Tune.Moon, Tune.ShineMax);
        if (best is not null && shine > 1e-5)
        {
            double d = Math.Min(bestDist, FarLimit);
            float3 c = float3.Lerp(float3.One, MoonBlue, Math.Clamp(Tune.MoonTint, 0f, 1f));
            lights.CreateLightInstance(Light.CreatePointLight(bestDir * d, (float)(d * 3.0), c, (float)(shine * sunE * d * d)), viewport);
            count++;
        }

        // ---- starlight
        double star = Tune.Star * night;
        if (star > 1e-6)
        {
            float strength = (float)(star * sunE * StarDistance * StarDistance);
            float range = (float)(StarDistance * 3.0);
            lights.CreateLightInstance(Light.CreatePointLight(up * StarDistance, range, StarBlue, strength), viewport);
            count++;
            if (main && Tune.StarFill > 0f) count += Fill(lights, viewport, up, strength * Tune.StarFill, range);
        }

        if (!main) return;
        _night = night; _sunDeg = sunDeg; _altKm = altKm; _lights = count;
        _shine = best is null ? 0.0 : shine; _shineDeg = bestDeg; _phase = bestPhase; _body = best?.Id ?? "";
        Eyes(night, altKm);
    }

    /// <summary>
    /// Three lights low in the sky, a third of a turn apart, for the game's mesh lighting only (its
    /// clustered list). CreateLightInstance would put them on the ground's short list as well, so they are
    /// added to the mesh list directly, as that method does it. If the game's fields have moved they are left out.
    /// </summary>
    private static int Fill(ILightSystem lights, IViewport viewport, double3 up, float strength, float range)
    {
        if (lights is not ClusteredLightSystem clustered || MeshLights is null || PointCount is null) return 0;
        if (viewport.LightMode != ViewportLightMode.Clustered) return 0;
        if (MeshLights.GetValue(clustered) is not NativeList<Light> list) return 0;
        double3 side = double3.Cross(up, Math.Abs(up.Z) < 0.9 ? double3.UnitZ : double3.UnitX).Normalized();
        double3 fore = double3.Cross(side, up);
        double el = Tune.FillDeg / Deg, ce = Math.Cos(el), se = Math.Sin(el);
        int n = 0;
        for (int k = 0; k < 3; k++)
        {
            if (list.Count >= clustered.MaxLights) break;
            double az = k * (2.0 * Math.PI / 3.0);
            double3 dir = up * se + (side * Math.Cos(az) + fore * Math.Sin(az)) * ce;
            Light l = Light.CreatePointLight(dir * StarDistance, range, StarBlue, strength);
            list.Add(in l);
            PointCount(clustered)++;
            n++;
        }
        return n;
    }

    /// <summary>The picture's exposure: the game's own setting, times what the night asks for, eased in.</summary>
    private static void Eyes(double night, double altKm)
    {
        if (Composite is null || Program.Instance is null) return;
        double high = Tune.EyesHighKm > Tune.EyesLowKm ? Smooth(Tune.EyesLowKm, Tune.EyesHighKm, altKm) : 0.0;
        double part = night * (1.0 + (Tune.EyesInSpace - 1.0) * high);
        double want = 1.0 + (Math.Max(Tune.Eyes, 1f) - 1.0) * Math.Clamp(part, 0.0, 1.0);
        double now = Clock.Elapsed.TotalSeconds, dt = Math.Clamp(now - _lastEyes, 0.0, 0.25);
        _lastEyes = now;
        _eyes += (want - _eyes) * (Tune.EyesSeconds > 0.01f ? 1.0 - Math.Exp(-dt / Tune.EyesSeconds) : 1.0);
        Composite(Program.Instance).TonemapExposure = GameSettings.Current.Graphics.TonemapExposure * (float)_eyes;
    }

    /// <summary>Hands the picture's exposure back as the game set it.</summary>
    public static void Restore()
    {
        try
        {
            _eyes = 1.0;
            if (Composite is not null && Program.Instance is not null)
                Composite(Program.Instance).TonemapExposure = GameSettings.Current.Graphics.TonemapExposure;
        }
        catch
        {
            // on the way out; nothing more to do
        }
    }

    // ------------------------------------------------------------------ the KsaBridge command
    /// <summary>Each frame: registers "night" with KsaBridge once it is loaded, looked for once a second for a while.</summary>
    public static void Tick()
    {
        if (_bridgeDone) return;
        double now = Clock.Elapsed.TotalSeconds;
        if (now < _bridgeNext) return;
        _bridgeNext = now + 1.0;
        if (now > 120.0) { _bridgeDone = true; return; }
        Type? bridge = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "KsaBridge")?.GetType("KsaBridge.Bridge");
        if (bridge is null) return;
        _bridgeDone = true;
        try
        {
            MethodInfo? reg = bridge.GetMethod("Register", new[] { typeof(string), typeof(Func<JsonObject, JsonObject>), typeof(string) });
            if (reg is null) { Log.Warn("KsaBridge has no Register(string, Func, string): the night command is not offered"); return; }
            reg.Invoke(null, new object[] { "night", (Func<JsonObject, JsonObject>)Command,
                "Moonlight mod: with no args reads the night's state; any Tune name sets it, e.g. On, Force (0..1 that much night, -1 by the Sun), " +
                "Eyes, Moon, MoonTint, ShineMax, Star, StarFill, FillDeg, FromDeg, FullDeg" });
            Log.Info("KsaBridge found: night registered");
        }
        catch (Exception e)
        {
            Log.Error($"KsaBridge registration failed: {(e.InnerException ?? e).Message}");
        }
    }

    private static JsonObject Command(JsonObject args)
    {
        var unknown = new JsonArray();
        FieldInfo[] fields = typeof(Tune).GetFields(BindingFlags.Public | BindingFlags.Static);
        foreach (var (name, value) in args)
        {
            FieldInfo? f = fields.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (f is null || value is null) { unknown.Add(name); continue; }
            try
            {
                f.SetValue(null, (float)value.GetValue<double>());
            }
            catch (Exception)
            {
                unknown.Add(name);
            }
        }
        var tune = new JsonObject();
        foreach (FieldInfo f in fields) tune[f.Name] = Math.Round((float)f.GetValue(null)!, 5);
        var o = new JsonObject
        {
            ["state"] = _failed ? "failed, see the log" : "running",
            ["mesh_light_shader"] = ShaderFix.State,
            ["night"] = Math.Round(_night, 3),
            ["sun_over_horizon_deg"] = Math.Round(_sunDeg, 1),
            ["height_km"] = Math.Round(_altKm, 2),
            ["exposure_times"] = Math.Round(_eyes, 3),
            ["shining_body"] = _body,
            ["its_light_part_of_sun"] = Math.Round(_shine, 5),
            ["its_height_deg"] = Math.Round(_shineDeg, 1),
            ["its_phase"] = Math.Round(_phase, 3),
            ["lights_added"] = _lights,
            ["tune"] = tune,
        };
        if (unknown.Count > 0) o["unknown"] = unknown;
        return o;
    }
}
