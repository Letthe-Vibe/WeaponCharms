using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.Communications;
using EFT.InventoryLogic;
using UnityEngine;

namespace WeaponCharms.Client;

// Al quitar la pieza donde estaba pegado, el soporte se va con su llavero al alijo o a lo que llevas encima.
// Se mueve como si lo arrastraras tu: el juego comprueba que se puede y el servidor lo apunta.
internal static class Stow
{
    private sealed class Seen
    {
        internal Item Weapon;
        internal readonly Watch Watch = new();
        internal bool InStash;
    }

    private const float Every = 0.2f;
    private static readonly Dictionary<string, Seen> Weapons = new();
    private static float _next;
    private static int _errors;
    private static ModTemplate _freed;
    private static float _freedUntil;

    // Un arma del jugador con soporte. Las copias que hace el juego no cuentan
    internal static void Add(Item weapon)
    {
        var id = weapon.Id.ToString();
        if (Weapons.TryGetValue(id, out var seen) && seen.Weapon.Pointer == weapon.Pointer || Mine(weapon) == null) return;
        Plugin.Own(id);
        if (seen == null) Weapons[id] = new Seen { Weapon = weapon };
        else seen.Weapon = weapon;
    }

    internal static bool IsMine(Item weapon) => Mine(weapon) != null;

    // Quien la lleva encima, el jugador o un PMC
    internal static Player Carrier(Item weapon) => weapon?.Owner?.TryCast<Player.PlayerInventoryController>()?.Player;

    internal static bool IsGuest(Item weapon) =>
        weapon.Owner?.TryCast<Player.PlayerInventoryController>()?.Player is { } player && !player.IsYourPlayer;

    internal static bool IsLoose(string id) => Weapons.TryGetValue(id, out var seen) && seen.Watch.Loose;

    internal static void Update()
    {
        if (_errors >= 5 || Time.unscaledTime < _next) return;
        _next = Time.unscaledTime + Every;
        if (_freed != null && Time.unscaledTime > _freedUntil) Fix();
        // Al montar, el juego quita y pone piezas de una en una: se mira al terminar
        if (Builds.Open) return;
        // Una copia: al mover algo, el juego puede ensenarnos otra arma en ese mismo momento
        foreach (var (id, seen) in Weapons.ToArray())
        {
            try
            {
                var controller = Mine(seen.Weapon);
                if (controller == null) continue;
                var mount = Plugin.MountOf(seen.Weapon);
                var place = Plugin.PlaceOf(id);
                switch (seen.Watch.Step(Every, mount != null, place != null, place != null && Plugin.Holds(seen.Weapon, place)))
                {
                    case Todo.Stow:
                        Move(seen, mount, controller);
                        break;
                    case Todo.Stowed:
                        Fix();
                        Plugin.Forget(id);
                        Plugin.L.LogInfo("Soporte guardado en " + (seen.InStash ? "el alijo" : "el inventario"));
                        Tell(seen.InStash
                            ? Lang.T("Quitaste la pieza que sujetaba la base adhesiva. Está en tu alijo, con su charm", "You removed the part holding the adhesive mount. It is in your stash, with its charm")
                            : Lang.T("Quitaste la pieza que sujetaba la base adhesiva. Está en tu inventario, con su charm", "You removed the part holding the adhesive mount. It is in your inventory, with its charm"));
                        break;
                    case Todo.GiveUp:
                        Fix();
                        Plugin.L.LogWarning("No se pudo guardar el soporte: sigue en el arma");
                        Tell(Lang.T("No se pudo guardar la base adhesiva. Sigue en el arma: haz sitio o colócala de nuevo", "The adhesive mount could not be stored. It is still on the weapon: make room or place it again"));
                        break;
                }
            }
            catch (Exception e)
            {
                Plugin.L.LogError(e);
                if (++_errors == 5) Plugin.L.LogWarning("Guardado automatico del soporte desactivado por errores repetidos");
            }
        }
    }

    // En una incursion la base no se puede quitar a mano. Aqui se cae sola porque falta la pieza que la sujetaba:
    // se levanta la prohibicion solo mientras el juego la mueve
    private static void Free(Item mount)
    {
        if (!InGameStatus.InRaid) return;
        var template = mount.Template?.TryCast<ModTemplate>();
        if (template == null || template.RaidModdable && _freed == null) return;
        _freed = template;
        _freedUntil = Time.unscaledTime + 1;
        template.RaidModdable = true;
    }

    private static void Fix()
    {
        if (_freed == null) return;
        _freed.RaidModdable = false;
        _freed = null;
    }

    private static void Move(Seen seen, Item mount, InventoryController controller)
    {
        Free(mount);
        ItemAddress to = null;
        // En una incursion el alijo no existe: solo vale lo que llevas encima
        if (controller.TryCast<Player.PlayerInventoryController>() == null)
        {
            to = controller.Inventory?.Stash?.Grid?.FindLocationForItem(mount);
            seen.InStash = true;
        }
        if (to == null)
        {
            to = InventoryExtension.FindGridToPickUp(controller, mount);
            seen.InStash = false;
        }
        if (to == null)
        {
            Plugin.L.LogInfo("No hay hueco para el soporte");
            Fix();
            return;
        }
        // Solo simula; quien lo mueve de verdad es la operacion de despues
        var result = ItemManipulator.Move(mount, to, controller, true);
        if (result.Failed)
        {
            Plugin.L.LogInfo("El juego no deja mover el soporte: " + result.Error?.ToString());
            Fix();
            return;
        }
        var operation = result.Value.Cast<IOperationResult>();
        if (!controller.CanExecute(operation))
        {
            Plugin.L.LogInfo("Ahora mismo no se puede mover el soporte");
            Fix();
            return;
        }
        controller.RunNetworkTransaction(operation, null);
    }

    // El inventario del jugador, si el arma es suya
    private static InventoryController Mine(Item weapon)
    {
        var owner = weapon.Owner;
        // Los PMC de la incursion usan el mismo tipo de inventario que el jugador
        if (owner == null || owner.OwnerType != EOwnerType.Profile || IsGuest(weapon)) return null;
        return owner.TryCast<BackEndInventoryController>() ?? owner.TryCast<Player.PlayerOwnerInventoryController>()?.TryCast<InventoryController>();
    }

    private static void Tell(string text)
    {
        try { NotificationManager.DisplayWarningNotification(text, ENotificationDurationType.Long); }
        catch (Exception e) { Plugin.L.LogWarning(e.Message); }
    }
}
