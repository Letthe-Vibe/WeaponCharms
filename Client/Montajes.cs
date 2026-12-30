using System;
using System.Reflection;
using EFT.InventoryLogic;
using EFT.UI;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace WeaponCharms.Client;

// La pantalla de montajes trabaja con una copia del arma. Se apunta de cual viene,
// para que el charm siga en su sitio aunque la copia vaya cambiando de piezas
internal static class Builds
{
    internal static EditBuildScreen Screen;

    internal static bool Open => Screen != null && Screen.gameObject.activeInHierarchy;

    internal static void Link(Item copy, Item real)
    {
        if (copy == null || real == null || copy.TemplateId.ToString() != real.TemplateId.ToString()) return;
        string from = copy.Id.ToString(), to = real.Id.ToString();
        to = Plugin.Copies.From(to) ?? to;
        // Solo si de esa arma se sabe el sitio; y uno elegido vale mas que uno automatico
        if (!Plugin.Chosen.TryGet(to, out _) && (Plugin.Copies.From(from) != null || !Plugin.Found.TryGet(to, out _))) return;
        if (Plugin.Copies.Link(from, to)) Plugin.L.LogInfo($"Montaje {from} del arma {to}");
    }

    // Se esta creando el modelo de un arma: si es la del montaje, que nazca ya con el charm en su sitio
    internal static void Adopt(Item weapon)
    {
        if (Open && !Stow.IsMine(weapon)) Link(weapon, Screen._itemBody);
    }

    // El arma de la pantalla puede cambiar mientras esta abierta
    internal static void Look()
    {
        if (Open) Link(Screen.Item, Screen._itemBody);
    }
}

public class BuildScreenPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.GetDeclaredMethods(typeof(EditBuildScreen))
        .Find(m => m.Name == nameof(EditBuildScreen.Show) && m.GetParameters().Length == 4);

    [PatchPrefix]
    public static void Prefix(EditBuildScreen __instance, Item __0, Item __1)
    {
        try
        {
            Builds.Screen = __instance;
            Builds.Link(__1, __0);
        }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}
