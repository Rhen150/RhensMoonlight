using System.Reflection;
using System.Text;
using Brutal.ShaderCApi;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using HarmonyLib;
using RenderCore;

namespace Moonlight;

/// <summary>
/// One changed line in the game's shader that lights meshes from lamps (Lighting/LightPrePass.comp).
///
/// Why: that shader skips a light when "how it faces the surface, over the distance squared" is under
/// 1e-7, before the light's strength is looked at. For a cabin lamp that is a fair shortcut. For the Moon's
/// light it means no mesh more than about three kilometres from the light is ever lit, however strong the
/// light is, so the ground (lit by another shader with no such test) showed in moonlight while the runway,
/// the buildings and the craft on it stayed black (seen 2026-12-04). The changed line makes the same test
/// on the light that would actually arrive, strength included. A weak far lamp is still skipped.
///
/// How: KSA compiles its shaders from source when it starts (ShaderModuleUtils.FromFile). A prefix on that
/// reads the one file, changes the line in memory and compiles the text under the file's own name, so its
/// #includes are found where they always are. No file of the game is touched. It runs after other mods'
/// prefixes (OblateEarth points the compile at a patched copy of the shaders), so it changes whichever
/// file is about to be compiled. If the line is not there exactly once, the game's own file is compiled
/// and Night.cs reports that meshes are not lit by the far lights.
/// </summary>
internal static class ShaderFix
{
    private const string File = "LightPrePass.comp";
    private const string Find = "if (subgroupAll(dotNL * rangeAtt < ATT_EPSILON))";
    private const string Replace = "if (subgroupAll(dotNL * rangeAtt * lightData[lightIdx].intensity < ATT_EPSILON))";

    /// <summary>"" until the shader has been compiled; then what happened.</summary>
    public static string State { get; private set; } = "the game has not compiled its mesh light shader yet";
    public static bool Applied { get; private set; }

    public static void Hook(Harmony harmony)
    {
        MethodInfo? m = typeof(ShaderModuleUtils).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .FirstOrDefault(x => x.Name == nameof(ShaderModuleUtils.FromFile) && x.GetParameters().Length == 4);
        if (m is null) throw new MissingMethodException("ShaderModuleUtils.FromFile(device, filePath, out stage, options) not found");
        harmony.Patch(m, prefix: new HarmonyMethod(typeof(ShaderFix), nameof(Prefix)) { priority = Priority.Last });
    }

    private static bool Prefix(Device device, string filePath, ref VkShaderStageFlags shaderStage, CompileOptions? options, ref VkShaderModule __result)
    {
        if (!filePath.EndsWith(File, StringComparison.OrdinalIgnoreCase)) return true;
        try
        {
            string text = System.IO.File.ReadAllText(filePath);
            int at = text.IndexOf(Find, StringComparison.Ordinal);
            if (at < 0 || text.IndexOf(Find, at + Find.Length, StringComparison.Ordinal) >= 0)
            {
                Applied = false;
                State = "the game's mesh light shader has changed; the line to change was not found";
                Log.Warn($"{State} ({filePath}). Meshes are not lit by moonlight or starlight.");
                return true;
            }
            text = text.Remove(at, Find.Length).Insert(at, Replace);
            VkShaderStageFlags stage = ShaderModuleUtils.ShaderStageFromFileExtension(filePath);
            __result = ShaderModuleUtils.FromString(device, Encoding.UTF8.GetBytes(text), stage, options, Encoding.UTF8.GetBytes(filePath));
            shaderStage = stage;
            Applied = true;
            State = "changed";
            Log.Info($"mesh light shader compiled with the far-light line changed ({filePath})");
            return false;
        }
        catch (Exception e)
        {
            Applied = false;
            State = "failed, see the log";
            Log.Error($"changing the mesh light shader failed; the game's own is used: {e}");
            return true;
        }
    }
}
