using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.InputSystem;
using EFT.InventoryLogic;
using SPTushonka.Reflection.Il2Cpp;
using UnityEngine;
using UnityEngine.AI;

namespace LastShift.Robot;

/// <summary>Moves the character through the game's own commands, as the keys would.</summary>
internal static class Body
{
    private static float _nextTrigger;
    private static float _nextReload;
    private static float _nextAim;
    private static bool _pressed;

    public static Player Me => Singleton<GameWorld>.Instance?.MainPlayer;

    public static Player.FirearmController Gun => Me?.HandsController?.TryCast<Player.FirearmController>();

    public static bool IsAiming => Gun?.IsAiming == true;

    /// <summary>What a player holds. Empty hands hold a nameless item.</summary>
    public static string Hands(Player player)
    {
        var hands = player?.HandsController;
        return hands == null || hands.TryCast<Player.EmptyHandsController>() != null ? "" : hands.Item?.StringTemplateId ?? "";
    }

    public static void Command(ECommand command)
    {
        Me.GetComponent<GamePlayerOwner>()?.TranslateCommand(command);
    }

    public static void Fight(bool mayAim)
    {
        var me = Me;
        var gun = Gun;
        if (gun?.Item == null)
        {
            return;
        }

        if (gun.Item.GetCurrentMagazineCount() + gun.Item.ChamberAmmoCount == 0 && Time.time >= _nextReload)
        {
            Release();
            _nextReload = Time.time + 4;
            Command(ECommand.ReloadWeapon);
            return;
        }

        var target = Visible(me);
        if (target == null)
        {
            Release();
            return;
        }

        if (mayAim)
        {
            Aim();
        }

        var way = target.Position + Vector3.up * 1.2f - (me.Position + Vector3.up * 1.5f);
        me.Rotation = new Vector2(Mathf.Atan2(way.x, way.z) * Mathf.Rad2Deg, -Mathf.Asin(way.normalized.y) * Mathf.Rad2Deg);
        if (Time.time >= _nextTrigger)
        {
            _nextTrigger = Time.time + 0.15f;
            _pressed = !_pressed;
            Command(_pressed ? ECommand.ToggleShooting : ECommand.EndShooting);
        }
    }

    /// <summary>The key switches, and the gun may be busy, so not in every frame.</summary>
    public static bool Aim()
    {
        if (!IsAiming && Time.time >= _nextAim)
        {
            _nextAim = Time.time + 2;
            Command(ECommand.ToggleAlternativeShooting);
        }

        return IsAiming;
    }

    public static void FaceFreeSpace()
    {
        var solid = LayerMask.GetMask("HighPolyCollider", "LowPolyCollider", "Terrain");
        var eyes = Me.Position + Vector3.up * 1.4f;
        float Free(int degrees) => Physics.Raycast(eyes, Quaternion.Euler(0, degrees, 0) * Vector3.forward, out var hit, 50, solid, QueryTriggerInteraction.Ignore) ? hit.distance : 50;
        Me.Rotation = new Vector2(Enumerable.Range(0, 24).Select(step => step * 15).OrderByDescending(Free).First(), 0);
    }

    /// <summary>To a place on the ground that is about that far.</summary>
    public static void GoAway(float metres)
    {
        for (var degrees = 0; degrees < 360; degrees += 15)
        {
            var place = Me.Position + Quaternion.Euler(0, degrees, 0) * Vector3.forward * metres;
            if (NavMesh.SamplePosition(place, out var ground, 2, NavMesh.AllAreas) && Vector3.Distance(ground.position, Me.Position) > metres * 0.7f)
            {
                Me.Teleport(ground.position);
                return;
            }
        }
    }

    public static void Release()
    {
        if (_pressed)
        {
            _pressed = false;
            Command(ECommand.EndShooting);
        }
    }

    public static List<string> Gear(Player player)
    {
        return player.Equipment.GetAllItems().ToManagedList()
            .Where(item => item != null)
            .Select(item => $"{item.Id} {item.StringTemplateId} x{item.StackObjectsCount} in {item.CurrentAddress?.Container?.ParentItem?.StringTemplateId} {item.CurrentAddress?.Container?.ID}")
            .OrderBy(text => text).ToList();
    }

    public static float Health(Player player)
    {
        return player.HealthController.GetBodyPartHealth(EBodyPart.Common).Current;
    }

    private static Player Visible(Player me)
    {
        var solid = LayerMask.GetMask("HighPolyCollider", "LowPolyCollider", "Terrain");
        return Mod.Hostile
            .Where(enemy => !Physics.Linecast(me.Position + Vector3.up * 1.5f, enemy.Position + Vector3.up * 1.2f, solid))
            .OrderBy(enemy => Vector3.Distance(enemy.Position, me.Position)).FirstOrDefault();
    }
}
