using System;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;

// The way from the rest of the plugin to the draft ratings. When a client type that only the ratings use is gone, Mono refuses every method
// that names NativeDraftAssistant: that must be Connect alone, which then never runs, and nothing the Arena or the start of the game needs.
internal static class NativeDraftGate
{
    private static Action<Func<ArenaView>> update;
    private static Func<bool> revealing;
    private static Action picked;
    private static Func<PegUIElement> menuButton;

    internal static void Initialize(Harmony harmony, ManualLogSource logger, ConfigFile file)
    {
        if (ClassicCompatibility.DraftRatings) Connect(harmony, logger, file);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Connect(Harmony harmony, ManualLogSource logger, ConfigFile file)
    {
        NativeDraftAssistant.Initialize(harmony, logger, file);
        update = NativeDraftAssistant.Update;
        revealing = () => NativeDraftAssistant.Revealing;
        picked = NativeDraftAssistant.Picked;
        menuButton = () => NativeDraftAssistant.MenuButton;
    }

    internal static void Update(Func<ArenaView> view) => update?.Invoke(view);
    internal static bool Revealing => revealing != null && revealing();
    internal static void Picked() => picked?.Invoke();
    // For the test controls (NativeArenaTestUi).
    internal static PegUIElement MenuButton => menuButton?.Invoke();
}
