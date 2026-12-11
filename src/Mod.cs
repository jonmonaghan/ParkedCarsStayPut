using CitiesHarmony.API;
using ICities;

namespace ParkedCarsStayPut
{
    // No Harmony types in this file: they must not load before Harmony is ready.
    public class Mod : IUserMod
    {
        public string Name => "Parked Cars Stay Put";
        public string Description => "Stops parked cars reshuffling when Move It moves only props, trees or decals.";

        public void OnEnabled() => HarmonyHelper.EnsureHarmonyInstalled();

        public void OnDisabled()
        {
            if (HarmonyHelper.IsHarmonyInstalled) Patcher.Remove();
        }
    }

    public class Loading : LoadingExtensionBase
    {
        // Patch once a game/editor session starts, so Move It is guaranteed to be loaded.
        public override void OnCreated(ILoading loading)
        {
            if (HarmonyHelper.IsHarmonyInstalled) Patcher.Apply();
        }

        public override void OnReleased()
        {
            if (HarmonyHelper.IsHarmonyInstalled) Patcher.Remove();
        }
    }
}
