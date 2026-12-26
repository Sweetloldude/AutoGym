using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime.Injection;
using EFT;
using EFT.Hideout;
using EFT.InventoryLogic;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace AutoGym;

// Ported to SPT 5.0 (IL2CPP, BepInEx 6). Original SPT 4.x plugin by Sweetloldude (MIT).
[BepInPlugin("sweet.autogym", "AutoGym", "1.0.0")]
[BepInDependency("com.sptushonka.core")]
public sealed class Plugin : BasePlugin
{
    internal static ManualLogSource LogSource;
    internal static ConfigEntry<bool> Enabled;
    internal static ConfigEntry<bool> HideWorkoutGear;
    internal static ConfigEntry<float> SuccessWindowBias;
    internal static ConfigEntry<int> ExtraDelayMs;
    internal static ConfigEntry<bool> SkipAnimation;
    internal static ConfigEntry<bool> LogQte;

    public override void Load()
    {
        LogSource = Log;

        SkipAnimation = Config.Bind("General", "Skip QTE Animation", false,
            "On: the QTE completes instantly and its UI barely shows. Off: the QTE UI stays up and AutoGym completes it at the point set by the Timing settings.");
        LogQte = Config.Bind("Advanced", "Log QTE", false,
            new ConfigDescription("Debug tool. Logs what the QTE does each frame to the BepInEx log.", null, new ConfigurationManagerAttributes { IsAdvanced = true }));

        Enabled = Config.Bind("General", "Enabled", true, "Automatically completes the hideout gym QTE without pressing the QTE key.");
        HideWorkoutGear = Config.Bind("Visuals", "Hide Workout Gear", true, "Temporarily hides backpack, rig, armor, helmet, headset, face cover, and eyewear during hideout gym workouts.");
        SuccessWindowBias = Config.Bind(
            "Timing",
            "Success Window Bias",
            0.5f,
            new ConfigDescription("Where inside the success window AutoGym completes the QTE. 0 is early, 0.5 is center, 1 is late.",
                new AcceptableValueRange<float>(0f, 1f)));
        ExtraDelayMs = Config.Bind(
            "Timing",
            "Extra Delay Ms",
            0,
            new ConfigDescription("Optional extra delay after the calculated success timing.",
                new AcceptableValueRange<int>(0, 250)));

        ClassInjector.RegisterTypeInIl2Cpp<QteRunner>();
        AddComponent<QteRunner>();

        new PrepareWorkoutPatch().Enable();
        new StopWorkoutPatch().Enable();
        new ShrinkingCircleQtePatch().Enable();
        new QteFinishLogPatch().Enable();

        LogSource.LogInfo("AutoGym loaded.");
    }
}

/// <summary>Tag read by BepInEx.ConfigurationManager (matched by field name).</summary>
internal sealed class ConfigurationManagerAttributes
{
    public bool? IsAdvanced;
}

internal class PrepareWorkoutPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(HideoutPlayerOwner).GetMethod(nameof(HideoutPlayerOwner.PrepareWorkout));
    }

    [PatchPrefix]
    private static void Prefix(HideoutPlayerOwner __instance)
    {
        if (Plugin.HideWorkoutGear != null && Plugin.HideWorkoutGear.Value)
        {
            WorkoutGearVisibility.Hide(__instance);
        }
    }
}

internal class StopWorkoutPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(HideoutPlayerOwner).GetMethod(nameof(HideoutPlayerOwner.StopWorkout));
    }

    [PatchFinalizer]
    private static void Finalizer(HideoutPlayerOwner __instance)
    {
        WorkoutGearVisibility.Restore(__instance);
    }
}

internal static class WorkoutGearVisibility
{
    private static readonly EquipmentSlot[] SlotsToHide =
    {
        EquipmentSlot.Backpack,
        EquipmentSlot.TacticalVest,
        EquipmentSlot.ArmorVest,
        EquipmentSlot.Headwear,
        EquipmentSlot.Earpiece,
        EquipmentSlot.FaceCover,
        EquipmentSlot.Eyewear
    };

    private static readonly Dictionary<HideoutPlayerOwner, List<IVisibilityState>> HiddenGear = new();

    internal static void Hide(HideoutPlayerOwner owner)
    {
        if (owner?.HideoutPlayer?.PlayerBody == null)
        {
            return;
        }

        Restore(owner);

        List<IVisibilityState> states = new();
        HashSet<int> seenObjects = new();
        HashSet<int> seenRenderers = new();
        PlayerBody playerBody = owner.HideoutPlayer.PlayerBody;

        foreach (EquipmentSlot slot in SlotsToHide)
        {
            if (!playerBody.SlotViews.ContainsKey(slot))
            {
                continue;
            }

            var slotView = playerBody.SlotViews.GetByKey(slot);
            Capture(slotView.ParentedModel?.Value, states, seenObjects);
            Capture(slotView.Model, states, seenObjects);
            Capture(slotView.MainDress?.Value?.gameObject, states, seenObjects);

            if (slotView.Dresses != null)
            {
                foreach (var dress in slotView.Dresses)
                {
                    Capture(dress?.gameObject, states, seenObjects);
                }
            }

            if (slotView.Renderers != null)
            {
                foreach (Renderer renderer in slotView.Renderers)
                {
                    Capture(renderer, states, seenRenderers);
                }
            }
        }

        if (states.Count > 0)
        {
            HiddenGear[owner] = states;
        }
    }

    internal static void Restore(HideoutPlayerOwner owner)
    {
        if (owner == null || !HiddenGear.TryGetValue(owner, out List<IVisibilityState> states))
        {
            return;
        }

        HiddenGear.Remove(owner);

        foreach (IVisibilityState state in states)
        {
            state.Restore();
        }
    }

    private static void Capture(GameObject gameObject, List<IVisibilityState> states, HashSet<int> seenObjects)
    {
        if (gameObject == null || !seenObjects.Add(gameObject.GetInstanceID()))
        {
            return;
        }

        states.Add(new GameObjectVisibilityState(gameObject, gameObject.activeSelf));
        gameObject.SetActive(false);
    }

    private static void Capture(Renderer renderer, List<IVisibilityState> states, HashSet<int> seenRenderers)
    {
        if (renderer == null || !seenRenderers.Add(renderer.GetInstanceID()))
        {
            return;
        }

        states.Add(new RendererVisibilityState(renderer, renderer.enabled));
        renderer.enabled = false;
    }

    private interface IVisibilityState
    {
        void Restore();
    }

    private sealed class GameObjectVisibilityState : IVisibilityState
    {
        private readonly GameObject _gameObject;
        private readonly bool _activeSelf;

        public GameObjectVisibilityState(GameObject gameObject, bool activeSelf)
        {
            _gameObject = gameObject;
            _activeSelf = activeSelf;
        }

        public void Restore()
        {
            if (_gameObject != null)
            {
                _gameObject.SetActive(_activeSelf);
            }
        }
    }

    private sealed class RendererVisibilityState : IVisibilityState
    {
        private readonly Renderer _renderer;
        private readonly bool _enabled;

        public RendererVisibilityState(Renderer renderer, bool enabled)
        {
            _renderer = renderer;
            _enabled = enabled;
        }

        public void Restore()
        {
            if (_renderer != null)
            {
                _renderer.enabled = _enabled;
            }
        }
    }
}

/// <summary>
/// Replaces the QTE's wait-for-input task. Either completes at once ("Skip QTE Animation"), or keeps the
/// QTE on screen and completes it after a delay computed from the success window (see QteRunner).
/// </summary>
internal class ShrinkingCircleQtePatch : ModulePatch
{
    // 5.0 has readable names: Process runs the QTE and returns Task<bool>, Finish(success, token) plays the result.
    protected override MethodBase GetTargetMethod()
    {
        var method = typeof(ShrinkingCircleQTE).GetMethod("Process", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        if (method == null)
        {
            Plugin.LogSource.LogError("[AutoGym] ShrinkingCircleQTE.Process not found.");
        }

        return method;
    }

    [PatchPrefix]
    private static bool Prefix(ShrinkingCircleQTE __instance, Il2CppSystem.Threading.CancellationToken cancellationToken, ref Il2CppSystem.Threading.Tasks.Task<bool> __result)
    {
        if (Plugin.LogQte != null && Plugin.LogQte.Value)
        {
            Plugin.LogSource.LogInfo($"[AutoGym] QTE Process started (skip={Plugin.SkipAnimation.Value}, speed={__instance._speed:F2}, successRange={__instance._successRange}, " +
                                     $"successScale={__instance._successStartScale:F3}..{__instance._successEndScale:F3}, minScale={__instance._minScale:F2}, key={__instance._targetInput})");
        }

        if (Plugin.Enabled == null || !Plugin.Enabled.Value)
        {
            return true;
        }

        try
        {
            if (Plugin.SkipAnimation.Value)
            {
                // Plays the success result at once; the returned task is not awaited.
                __instance.Finish(true, cancellationToken);
                __result = Il2CppSystem.Threading.Tasks.Task.FromResult(true);
                return false;
            }

            // Keep the QTE on screen and complete it later from QteRunner.Update (main thread).
            var tcs = new Il2CppSystem.Threading.Tasks.TaskCompletionSource<bool>();
            var delaySeconds = QteRunner.CalculateDelaySeconds(__instance);
            QteRunner.Schedule(__instance, cancellationToken, tcs, delaySeconds);
            __result = tcs.Task;
            return false;
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogWarning("[AutoGym] failed to complete QTE: " + ex);
            return true;
        }
    }
}

/// <summary>Debug only: logs when the game finishes a QTE and with what result.</summary>
internal class QteFinishLogPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(ShrinkingCircleQTE).GetMethod("Finish", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
    }

    [PatchPrefix]
    private static void Prefix(bool success)
    {
        if (Plugin.LogQte != null && Plugin.LogQte.Value)
        {
            Plugin.LogSource.LogInfo($"[AutoGym] QTE Finish called, success={success}");
        }
    }
}

/// <summary>
/// Main-thread timer. Game calls must not run on a thread pool thread under IL2CPP, so the delayed
/// completion is driven from Update instead of an async continuation.
/// </summary>
public class QteRunner : MonoBehaviour
{
    private static ShrinkingCircleQTE _qte;
    private static Il2CppSystem.Threading.CancellationToken _token;
    private static Il2CppSystem.Threading.Tasks.TaskCompletionSource<bool> _tcs;
    private static float _dueTime;

    public QteRunner(IntPtr ptr) : base(ptr)
    {
    }

    internal static void Schedule(ShrinkingCircleQTE qte, Il2CppSystem.Threading.CancellationToken token,
        Il2CppSystem.Threading.Tasks.TaskCompletionSource<bool> tcs, float delaySeconds)
    {
        _qte = qte;
        _token = token;
        _tcs = tcs;
        _dueTime = Time.unscaledTime + delaySeconds;

        if (Plugin.LogQte != null && Plugin.LogQte.Value)
        {
            Plugin.LogSource.LogInfo($"[AutoGym] QTE scheduled, completes in {delaySeconds:F2}s");
        }
    }

    // Same maths as 4.x: the circle shrinks linearly from 1 to minScale over 3 / speed seconds.
    internal static float CalculateDelaySeconds(ShrinkingCircleQTE qte)
    {
        var speed = Math.Max(0.1f, qte._speed);
        var minScale = qte._minScale;
        double start = qte._successStartScale;
        double end = qte._successEndScale;
        var bias = Mathf.Clamp01(Plugin.SuccessWindowBias.Value);

        var targetScale = start + (end - start) * bias;
        var travel = Math.Max(0.001d, 1d - minScale);
        var normalized = Math.Max(0d, Math.Min(1d, (1d - targetScale) / travel));
        var seconds = (float)(3d / speed * normalized);

        return Math.Max(0f, seconds + Plugin.ExtraDelayMs.Value / 1000f);
    }

    private void Update()
    {
        if (_qte == null || Time.unscaledTime < _dueTime)
        {
            return;
        }

        var qte = _qte;
        var tcs = _tcs;
        _qte = null;
        _tcs = null;

        try
        {
            qte.Finish(true, _token);
            tcs.TrySetResult(true);
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogWarning("[AutoGym] failed to finish QTE: " + ex);
            tcs.TrySetResult(false);
        }
    }
}
