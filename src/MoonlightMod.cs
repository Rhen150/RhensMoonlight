using StarMap.API;

namespace Moonlight;

/// <summary>
/// Moonlight: nights that are dark but not black. Three things, all in Night.cs: light from the Moon (and
/// from any other body that shines on the one the camera is at), a little light from the stars, and eyes
/// that get used to the dark. Code only; it changes no setting and no file of the game.
/// </summary>
[StarMapMod]
public sealed class MoonlightMod
{
    private HarmonyLib.Harmony? _harmony;

    /// <summary>Before the game starts: it compiles its shaders early, and ShaderFix must be in place by then.</summary>
    [StarMapBeforeMain]
    public void OnBeforeMain()
    {
        Log.Info($"Moonlight {typeof(MoonlightMod).Assembly.GetName().Version} loaded");
        try
        {
            _harmony = new HarmonyLib.Harmony("moonlight");
            ShaderFix.Hook(_harmony);
        }
        catch (Exception e)
        {
            Log.Error($"the shader hook failed: {e}");
        }
    }

    [StarMapAllModsLoaded]
    public void OnAllModsLoaded()
    {
        try
        {
            _harmony ??= new HarmonyLib.Harmony("moonlight");
            _harmony.PatchAll(typeof(MoonlightMod).Assembly);
            foreach (var m in _harmony.GetPatchedMethods())
                Log.Info($"patched {m.DeclaringType?.Name}.{m.Name}");
        }
        catch (Exception e)
        {
            Log.Error($"patching failed: {e}");
        }
    }

    [StarMapAfterGui]
    public void OnAfterGui(double dt) => Night.Tick();

    [StarMapUnload]
    public void OnUnload()
    {
        Night.Restore();
        _harmony?.UnpatchAll("moonlight");
    }
}
