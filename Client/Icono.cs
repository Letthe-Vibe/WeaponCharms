using System;
using System.Collections.Generic;
using System.Reflection;
using EFT.InventoryLogic;
using EFT.UI.DragAndDrop;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace WeaponCharms.Client;

// El juego guarda el icono de cada arma con un numero que depende de sus piezas. Le sumamos el sitio
// del soporte: asi, al moverlo, el arma pide un icono nuevo en lugar de reutilizar el viejo.
public class WeaponIconPatch : ModulePatch
{
    private static int _errors;

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(IconsHash), nameof(IconsHash.GetItemHash));

    [PatchPostfix]
    public static void Postfix(Item __0, ref int __result)
    {
        if (_errors >= 5) return;
        try
        {
            if (__0 == null) return;
            // El soporte y el charm sueltos: su icono tambien cambia cuando cambia el modelo
            if (Plugin.IsOurs(__0)) __result ^= Plugin.LookOf(__0);
            else if (Plugin.Spot(__0) is { } pose) __result = Places.Mix(__result, pose, Plugin.Size) ^ Hung(__0);
        }
        catch (Exception e)
        {
            _errors++;
            Plugin.L.LogError(e);
        }
    }

    // El dibujo del soporte y del charm que lleva el arma
    private static int Hung(Item weapon)
    {
        var look = 0;
        for (var item = Plugin.MountOf(weapon); item != null; item = Plugin.CharmOf(item)) look = unchecked(look * 31 + Plugin.LookOf(item));
        return look;
    }

    // Avisa a las casillas que muestran esta arma
    internal static void Refresh(string itemId)
    {
        try
        {
            var count = 0;
            foreach (var found in UnityEngine.Object.FindObjectsByType(Il2CppInterop.Runtime.Il2CppType.Of<ItemView>(), UnityEngine.FindObjectsInactive.Include))
            {
                var view = found?.TryCast<ItemView>();
                var item = view == null ? null : view.Item;
                if (item == null || item.Id.ToString() != itemId) continue;
                try
                {
                    view.RefreshIcon();
                    count++;
                }
                catch (Exception e) { Plugin.L.LogWarning("Una casilla no se pudo actualizar: " + e.Message); }
            }
            Plugin.L.LogInfo($"Icono del arma actualizado en {count} casillas");
        }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}

// Justo antes de dibujar un icono, para saber de que arma es la copia que va a usar el juego
public class DrawIconPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ItemIconCreator), nameof(ItemIconCreator.RenderModel));

    [PatchPrefix]
    public static void Prefix(Item __0)
    {
        try
        {
            if (__0 != null && Plugin.HasMount(__0)) Plugin.Copies.Drawing(__0.Id.ToString(), Plugin.Print(__0), UnityEngine.Time.realtimeSinceStartup);
        }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}

// El juego coloca el arma ante la camara de una de estas dos formas, justo antes de la foto
public class PivotPhotoPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ItemIconCreator), nameof(ItemIconCreator.PoseModelByPivot));

    [PatchPrefix]
    public static void Prefix(UnityEngine.GameObject __0) => Photo.Prepare(__0);
}

public class BoundsPhotoPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ItemIconCreator), nameof(ItemIconCreator.PoseModelByBounds));

    [PatchPrefix]
    public static void Prefix(UnityEngine.GameObject __0) => Photo.Prepare(__0);
}

internal static class Photo
{
    internal static void Prepare(UnityEngine.GameObject model)
    {
        try
        {
            if (model == null) return;
            Loose.ForPhoto(model.transform);
            Plugin.PoseForPhoto(model.transform);
        }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}
