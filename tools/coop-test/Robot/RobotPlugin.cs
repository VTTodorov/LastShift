using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using EFT;
using EFT.Ballistics;
using EFT.HealthSystem;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace LastShift.Robot;

/// <summary>Plays co-op runs by itself, to test Last Shift. Only does something when the runner started the game.</summary>
[BepInPlugin("com.local.lastshift.robot", "Last Shift Robot", "1.0.0")]
[BepInDependency("com.vttodorov.lastshift")]
[BepInDependency("com.fika.core")]
public class RobotPlugin : BasePlugin
{
    internal static ManualLogSource LogSource { get; private set; }

    public override void Load()
    {
        LogSource = Log;
        var role = Environment.GetEnvironmentVariable("LASTSHIFT_ROBOT");
        var folder = Environment.GetEnvironmentVariable("LASTSHIFT_ROBOT_FOLDER");
        if (string.IsNullOrEmpty(role) || string.IsNullOrEmpty(folder))
        {
            return;
        }

        Report.Start(role, folder);
        BepInEx.Logging.Logger.Listeners.Add(new ErrorCounter());
        new TickPatch().Enable();
        new KeyPatch().Enable();
        new ToughPatch().Enable();
        Director.Start(role == "host");
        Log.LogInfo($"The robot plays the {role}.");
    }
}

public class TickPatch : ModulePatch
{
    private static int _lastFrame = -1;

    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(Canvas), nameof(Canvas.SendWillRenderCanvases));
    }

    [PatchPrefix]
    public static void PatchPrefix()
    {
        if (_lastFrame != Time.frameCount)
        {
            _lastFrame = Time.frameCount;
            Director.Tick();
        }
    }
}

/// <summary>Holds keys down for the mod.</summary>
public class KeyPatch : ModulePatch
{
    public static KeyCode? Held { get; set; }

    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(Input), nameof(Input.GetKey), new[] { typeof(KeyCode) });
    }

    [PatchPrefix]
    public static bool PatchPrefix(KeyCode key, ref bool __result)
    {
        __result = Held == key;
        return false;
    }
}

/// <summary>A robot is a bad shot, so it takes less damage. Otherwise it would go down when nobody planned it.</summary>
public class ToughPatch : ModulePatch
{
    public static bool IsOff { get; set; }

    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(ActiveHealthController), nameof(ActiveHealthController.ApplyDamage), new[] { typeof(EBodyPart), typeof(float), typeof(DamageInfo) });
    }

    [PatchPrefix]
    public static void PatchPrefix(ActiveHealthController __instance, ref float damage)
    {
        if (!IsOff && __instance?.Player?.IsYourPlayer == true)
        {
            damage *= 0.03f;
        }
    }
}

/// <summary>Counts what goes wrong in the log, so that one error in every frame is one line.</summary>
public sealed class ErrorCounter : ILogListener
{
    public LogLevel LogLevelFilter => LogLevel.Error | LogLevel.Fatal;

    public void LogEvent(object sender, LogEventArgs eventArgs)
    {
        if ((eventArgs.Level & LogLevelFilter) != 0)
        {
            Report.Error($"[{eventArgs.Source.SourceName}] {eventArgs.Data}");
        }
    }

    public void Dispose()
    {
    }
}
