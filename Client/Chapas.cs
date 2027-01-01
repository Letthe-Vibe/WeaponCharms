using System;
using System.Collections.Generic;
using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.AssetsManager;
using EFT.InventoryLogic;
using EFT.InventoryLogic.Operations;
using EFT.UI.DragAndDrop;
using EFT.UI.WeaponModding;
using HarmonyLib;
using SPTushonka.Reflection.Il2Cpp;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace WeaponCharms.Client;

// Hasta tres dogtags en la misma base. Por dentro son tres ranuras normales, asi cada uno sigue siendo un objeto
// con su nombre y su nivel. A la vista hay una sola casilla: ensena el ultimo y, al arrastrar otro, la siguiente libre.
internal static class Tags
{
    internal static readonly string[] Slots = { AttachPatch.CharmSlot, "mod_keychain_2", "mod_keychain_3" };

    internal static int IndexOf(string slot) => Array.IndexOf(Slots, slot);

    internal static bool IsTag(Item item) => item?.TryCast<Dogtag>() != null;

    // Que casilla se ve. Full: que ranuras estan ocupadas. Charm: en la primera hay un charm, no un dogtag.
    // Adding: se esta arrastrando un dogtag que no es de esta base
    internal static int Shown(bool[] full, bool charm, bool adding)
    {
        if (charm) return 0;
        var free = Array.IndexOf(full, false);
        if (adding && free >= 0) return free;
        return Math.Max(0, Array.LastIndexOf(full, true));
    }

    // En la pantalla de modificar el arma no se arrastra: se ven los puestos y la siguiente libre
    internal static bool Listed(bool[] full, bool charm, int index) =>
        index == 0 || !charm && (full[index] || Array.IndexOf(full, false) == index && Array.IndexOf(full, true) >= 0);

    // Las ranuras de una base, en orden. Nada si no es una base
    internal static Slot[] Of(Slot slot)
    {
        if (slot == null || IndexOf(slot.ID) < 0) return null;
        var all = slot.ParentItem?.TryCast<CompoundItem>()?.Slots;
        if (all == null) return null;
        var found = new Slot[Slots.Length];
        foreach (var one in all)
            if (IndexOf(one.ID) is >= 0 and var i) found[i] = one;
        return Array.IndexOf(found, null) < 0 ? found : null;
    }

    internal static (bool[] Full, bool Charm) State(Slot[] slots)
    {
        var first = slots[0].ContainedItem;
        return (Array.ConvertAll(slots, s => s.ContainedItem != null), first != null && !IsTag(first));
    }

    // El juego busca en el modelo un hijo con el nombre de cada ranura: los dos nuevos van donde el primero
    internal static void AddHooks(GameObject mount)
    {
        foreach (var hook in mount.GetComponentsInChildren<Transform>(true))
        {
            if (hook.name != Slots[0] || hook.parent == null) continue;
            for (var i = 1; i < Slots.Length; i++)
            {
                if (hook.parent.Find(Slots[i]) != null) continue;
                var bone = new GameObject(Slots[i]) { layer = hook.gameObject.layer }.transform;
                bone.SetParent(hook.parent, false);
                bone.localPosition = hook.localPosition;
                bone.localRotation = hook.localRotation;
                bone.localScale = hook.localScale;
            }
        }
    }

    // Que modelos de los que cuelgan de una base son dogtags
    private static readonly Dictionary<IntPtr, (Transform Model, string Name)> Hung = new();

    private sealed class Group
    {
        internal readonly Transform[] Models = new Transform[Slots.Length];
        internal readonly string[] Names = new string[Slots.Length];
    }

    // Lo mismo, ordenado por base. Se mira una vez por fotograma y no en cada arma
    private static readonly Dictionary<IntPtr, Group> Groups = new();
    private static readonly List<IntPtr> Gone = new();

    private static Group Of(Transform first)
    {
        if (Groups.Count == 0 || first == null) return null;
        var mount = first.parent;
        return mount != null && Groups.TryGetValue(mount.Pointer, out var group) ? group : null;
    }

    // first: el primer puesto de la base
    internal static Transform ModelAt(Transform first, int index, out string name)
    {
        var group = Of(first);
        name = group?.Names[index];
        return group?.Models[index];
    }

    internal static bool Any(Transform first) => Of(first) != null;

    // Los que ya no estan en una base dejan de contar
    internal static void Look()
    {
        Groups.Clear();
        if (Hung.Count == 0) return;
        Gone.Clear();
        foreach (var (key, (model, name)) in Hung)
        {
            var bone = model == null ? null : model.parent;
            var index = bone == null ? -1 : IndexOf(bone.name);
            if (index < 0 || bone.parent == null)
            {
                Gone.Add(key);
                continue;
            }
            var mount = bone.parent.Pointer;
            if (!Groups.TryGetValue(mount, out var group)) Groups[mount] = group = new Group();
            group.Models[index] = model;
            group.Names[index] = name;
        }
        foreach (var key in Gone) Hung.Remove(key);
    }

    // La chapa del juego tal cual, colgada de la argolla, hasta que empiece a moverse. Se mueve el objeto entero
    // y no su malla: el juego lo reutiliza despues en el suelo
    internal static void Hang(Transform model, Item item, int index)
    {
        var mesh = model.GetComponentInChildren<MeshFilter>(true);
        var path = item.Prefab?.path ?? "";
        var name = path[(path.LastIndexOf('/') + 1)..];
        if (mesh == null || !Shapes.TryGetValue(name, out var want)) return;
        Hung[model.Pointer] = (model, name);
        Look();
        // Se ensena cuando ya cuelga con su cadena: la del modelo no se llega a ver
        if (DressedTag.Veil(model, name)) return;
        // Abiertas como un abanico y una delante de otra, para que se vean las tres
        var fan = Quaternion.AngleAxis(index switch { 1 => 14, 2 => -14, _ => 0 }, Vector3.right);
        var hole = new Vector3(Holder.HoleAt.X - index * 0.0015f, Holder.HoleAt.Y, Holder.HoleAt.Z);
        var turn = fan * want.Turn;
        var at = hole + fan * want.Shift;
        var part = mesh.transform;
        var root = turn * Quaternion.Inverse(Quaternion.Inverse(model.rotation) * part.rotation);
        model.localRotation = root;
        model.localPosition = at - root * model.InverseTransformPoint(part.position);
    }

    // Los modelos de dogtag del juego
    internal static readonly Dictionary<string, TagShape> Shapes = new()
    {
        ["item_barter_dogtags_bear_eod.bundle"] = new(new(0.456187f, -0.498072f, -0.498101f, 0.543796f), new(0.00324468f, -0.00357093f, -0.0119432f), 332, -1, -0.00635f, 0f, (0, 24), (160, 248)),
        ["item_barter_dogtags_bear_tue.bundle"] = new(new(0.456187f, -0.498072f, -0.498101f, 0.543796f), new(0.00324468f, -0.00357093f, -0.0119432f), 332, -1, -0.00635f, 0f, (0, 24), (160, 248)),
        ["item_barter_dogtags_blackdivision_ferrum.bundle"] = new(new(0.5f, 0.5f, 0.5f, 0.5f), new(0.00270933f, 0f, 0.0115903f), 3902, 684, -0.00425f, 0f, (48, 300), (4440, 300)),
        ["item_barter_dogtags_blackdivision_green.bundle"] = new(new(0.5f, 0.5f, 0.5f, 0.5f), new(0.00270933f, 0f, 0.0115903f), 3902, 684, -0.00425f, 0f, (48, 300), (4440, 300)),
        ["item_barter_dogtags_blackdivision_old.bundle"] = new(new(0.5f, 0.5f, 0.5f, 0.5f), new(0.00146056f, -1.29449e-05f, 0.0115903f), 4296, 384, -0.00425f, 0f, (3360, 968), (5108, 36)),
        ["item_barter_dogtags_blackdivision_red.bundle"] = new(new(0.5f, 0.5f, 0.5f, 0.5f), new(0.00270933f, 0f, 0.0115903f), 3902, 684, -0.00425f, 0f, (48, 300), (4440, 300)),
        ["item_barter_dogtags_double.bundle"] = new(new(0.5f, 0.5f, 0.5f, 0.5f), new(6.61891e-06f, 0f, 0.00696682f), 4342, 2240, -0.00888f, 0.0148f, (0, 608)),
        ["item_barter_dogtags_melted.bundle"] = new(new(0.5f, -0.5f, -0.5f, 0.5f), new(-0.000351807f, 9.31323e-10f, 0.0109921f), 1454, -1, -0.00381f, 0f, (932, 1042)),
        ["item_barter_dogtags_preorder_01.bundle"] = new(new(0.5f, 0.5f, 0.5f, 0.5f), new(-5.59085e-08f, 0f, 0.00866537f), 3321, 2632, -0.0037f, 0f, (0, 232)),
        ["item_barter_dogtags_preorder_02.bundle"] = new(new(0.5f, -0.5f, -0.5f, 0.5f), new(-2.91038e-11f, 9.31323e-10f, 0.00633574f), 3417, 2400, -0.00589f, 0f, (3900, 300)),
        ["item_barter_dogtags_prestige_01.bundle"] = new(new(0.5f, 0.5f, 0.5f, 0.5f), new(0.00270933f, 0f, 0.0115903f), 3902, 684, -0.00425f, 0f, (48, 300), (4440, 300)),
        ["item_barter_dogtags_prestige_02.bundle"] = new(new(0.5f, 0.5f, 0.5f, 0.5f), new(0.00280028f, 0f, 0.00879633f), 3341, 2400, -0.00455f, 0f, (3120, 256)),
        ["item_barter_dogtags_prestige_03.bundle"] = new(new(0.5f, -0.5f, -0.5f, 0.5f), new(-0.00280027f, 0f, 0.00879634f), 3345, 2656, -0.00455f, 0f, (0, 256)),
        ["item_barter_dogtags_prestige_04.bundle"] = new(new(0.5f, -0.5f, -0.5f, 0.5f), new(-0.00280027f, 0f, 0.00831865f), 3453, 2756, -0.00477f, 0f, (0, 356)),
        ["item_barter_dogtags_prestige_05.bundle"] = new(new(0.5f, -0.5f, -0.5f, 0.5f), new(-0.00280027f, 0f, 0.00800855f), 3281, 2400, -0.00452f, 0f, (3900, 136)),
        ["item_barter_dogtags_prestige_06.bundle"] = new(new(0.5f, -0.5f, -0.5f, 0.5f), new(9.31323e-10f, 4.65661e-10f, 0.00816454f), 3409, 2708, -0.00382f, 0f, (0, 308)),
        ["item_barter_dogtags_prestigepve_01.bundle"] = new(new(0.5f, 0.5f, 0.5f, 0.5f), new(0.00270933f, 0f, 0.0115903f), 3902, 684, -0.00425f, 0f, (48, 300), (4440, 300)),
        ["item_barter_dogtags_prestigepve_02.bundle"] = new(new(0.5f, 0.5f, 0.5f, 0.5f), new(0.00280028f, 0f, 0.00879633f), 3341, 2400, -0.00455f, 0f, (3120, 256)),
        ["item_barter_dogtags_prestigepve_03.bundle"] = new(new(0.5f, -0.5f, -0.5f, 0.5f), new(-0.00280027f, 0f, 0.00879634f), 3345, 2656, -0.00455f, 0f, (0, 256)),
        ["item_barter_dogtags_prestigepve_04.bundle"] = new(new(0.5f, -0.5f, -0.5f, 0.5f), new(-0.00280027f, 0f, 0.00831865f), 3453, 2756, -0.00477f, 0f, (0, 356)),
        ["item_barter_dogtags_prestigepve_05.bundle"] = new(new(0.5f, -0.5f, -0.5f, 0.5f), new(-0.00280027f, 0f, 0.00800855f), 3281, 2400, -0.00452f, 0f, (3900, 136)),
        ["item_barter_dogtags_prestigepve_06.bundle"] = new(new(0.5f, -0.5f, -0.5f, 0.5f), new(9.31323e-10f, 4.65661e-10f, 0.00816454f), 3409, 2708, -0.00382f, 0f, (0, 308)),
        ["item_barter_dogtags_square.bundle"] = new(new(0.5f, 0.5f, 0.5f, 0.5f), new(0.00367153f, 9.95211e-06f, 0.00251865f), 1046, -1, -0.00905f, 0.0061f, (0, 232), (1072, 302)),
        ["item_barter_dogtags_story_01_and_survived.bundle"] = new(new(0.5f, 0.5f, 0.5f, 0.5f), new(0f, 0f, 0.00832897f), 3465, 2760, -0.00403f, 0f, (0, 360)),
        ["item_barter_dogtags_story_02_in_the_darkness.bundle"] = new(new(0.5f, 0.5f, 0.5f, 0.5f), new(5.82077e-11f, -9.31323e-10f, 0.00497699f), 3561, 2720, -0.00759f, 0f, (0, 320), (4220, 136)),
        ["item_barter_dogtags_story_03_didnt_escape_from_yourself.bundle"] = new(new(0.5f, 0.5f, 0.5f, 0.5f), new(-0.00112132f, 0f, 0.00880022f), 3576, 2848, -0.00358f, 0f, (0, 448), (4348, 106)),
        ["item_barter_dogtags_story_04_for_humanity.bundle"] = new(new(0.5f, 0.5f, 0.5f, 0.5f), new(2.91038e-11f, -9.31323e-10f, 0.00656031f), 3305, 2616, -0.00578f, 0f, (0, 216)),
        ["item_barter_dogtags_usec_eod.bundle"] = new(new(0.449879f, -0.500334f, -0.496541f, 0.548381f), new(0.00570177f, -0.00370471f, -0.0105141f), 344, -1, -0.00455f, 0f, (0, 24), (172, 248)),
        ["item_barter_dogtags_usec_tue.bundle"] = new(new(0.449879f, -0.500334f, -0.496541f, 0.548381f), new(0.00570177f, -0.00370471f, -0.0105141f), 344, -1, -0.00455f, 0f, (0, 24), (172, 248)),
        ["item_dog_tags.bundle"] = new(new(0.456187f, -0.498072f, -0.498101f, 0.543796f), new(0.00575142f, -0.00357102f, -0.0121637f), 464, -1, -0.00635f, 0f, (0, 24), (372, 248)),
        ["item_dogtag_t2.bundle"] = new(new(0.449879f, -0.500334f, -0.496541f, 0.548381f), new(0.00570177f, -0.00370471f, -0.0105141f), 344, -1, -0.00455f, 0f, (0, 24), (172, 248)),
        ["item_dogtags_bear.bundle"] = new(new(0.456187f, -0.498072f, -0.498101f, 0.543796f), new(0.00324468f, -0.00357093f, -0.0119432f), 332, -1, -0.00635f, 0f, (0, 24), (160, 248)),
        ["item_dogtags_usec.bundle"] = new(new(0.449879f, -0.500334f, -0.496541f, 0.548381f), new(0.00570177f, -0.00370471f, -0.0105141f), 344, -1, -0.00455f, 0f, (0, 24), (172, 248))
    };
}

// Al poner o quitar una pieza del arma que llevas en las manos, el juego hace la animacion y cambia el modelo a mitad.
// Solo lo hace con accesorios de arma, y un dogtag no lo es: aqui se le pide lo mismo para los de la base
public class TagAnimationPatch : ModulePatch
{
    private static int _errors;

    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(Player.FirearmController.Idling), nameof(Player.FirearmController.Idling.Execute));

    [PatchPrefix]
    public static bool Prefix(Player.FirearmController.Idling __instance, IInventoryOperation __0, Callback __1)
    {
        if (_errors >= 5) return true;
        try
        {
            // Mover, intercambiar, tirar al suelo... todas dicen que objeto es, de donde sale y a donde va
            var operation = __0?.TryCast<IOneItemOperation>();
            var item = operation?.Item1;
            if (!Tags.IsTag(item)) return true;
            var add = TagSlot(operation.To1);
            var remove = TagSlot(operation.From1);
            var slot = remove ?? add;
            if (slot == null) return true;
            var hands = __instance.Controller;
            var mount = hands?.Item == null ? null : Plugin.MountOf(hands.Item);
            // Una base que no esta en el arma de las manos
            if (mount == null || slot.ParentItem == null || slot.ParentItem.Pointer != mount.Pointer) return true;
            // Sin modelo que quitar, la animacion no sabria que hacer
            if (remove != null && hands.CCV?.GetViewForSlot(slot.Cast<IContainer>())?.ItemView == null) return true;
            // Igual que hace el juego con un accesorio
            __instance.State = Player.EOperationState.Finished;
            if (remove == null) hands.InitiateOperation<Player.FirearmController.AddModOperation>().Start(item, slot, __1);
            else hands.InitiateOperation<Player.FirearmController.RemoveModOperation>().Start(item, slot, __1);
            return false;
        }
        catch (Exception e)
        {
            _errors++;
            Plugin.L.LogError(e);
            return true;
        }
    }

    internal static Slot TagSlot(ItemAddress address) =>
        address?.Container?.TryCast<Slot>() is { } slot && Tags.IndexOf(slot.ID) >= 0 ? slot : null;
}

// Por si algo cambia los dogtags del arma de las manos sin pasar por la animacion:
// se igualan los modelos a lo que lleva de verdad
internal static class TagsInHands
{
    private const float Every = 0.15f;
    private static readonly HashSet<string> Failed = new();
    private static float _next;
    private static int _errors;
    private static string _pending;
    private static float _since;

    internal static void Update()
    {
        if (_errors >= 5 || Time.unscaledTime < _next) return;
        _next = Time.unscaledTime + Every;
        try
        {
            var hands = Singleton<GameWorld>.Instance?.MainPlayer?.HandsController?.TryCast<Player.FirearmController>();
            var weapon = hands?.Item;
            var mount = weapon == null ? null : Plugin.MountOf(weapon);
            var all = mount?.TryCast<CompoundItem>()?.Slots;
            var views = hands?.CCV;
            // Durante la animacion los modelos los cambia el juego
            if (all == null || views == null || hands.CurrentOperation?.TryCast<Player.FirearmController.Idling>() == null)
            {
                _pending = null;
                return;
            }
            foreach (var slot in all)
            {
                if (Tags.IndexOf(slot.ID) < 0) continue;
                var view = views.GetViewForSlot(slot.Cast<IContainer>());
                if (view == null || view.Bone == null) continue;
                var item = slot.ContainedItem;
                var shown = view.ItemView != null ? view.Item : null;
                // Los charms los pone y los quita el juego
                var remove = Tags.IsTag(shown) && shown.Pointer != (item?.Pointer ?? IntPtr.Zero);
                var add = Tags.IsTag(item) && (shown == null || remove) && !Failed.Contains(item.Id.ToString());
                if (!remove && !add) continue;
                // Un rato igual: que el juego no este a medias de cambiarlo
                var change = $"{weapon.Id} {slot.ID} {item?.Id.ToString()} {shown?.Id.ToString()}";
                if (_pending != change)
                {
                    _pending = change;
                    _since = Time.unscaledTime;
                    return;
                }
                if (Time.unscaledTime - _since < 0.6f) return;
                _pending = null;
                if (remove) Remove(view);
                if (add) Add(view, item, slot.ID);
                // De una en una
                return;
            }
            _pending = null;
        }
        catch (Exception e)
        {
            Plugin.L.LogError(e);
            if (++_errors == 5) Plugin.L.LogWarning("Dogtags en las manos desactivado por errores repetidos");
        }
    }

    private static void Remove(ContainerCollectionView.SlotView view)
    {
        var model = view.ItemView.gameObject;
        view.RemoveItem();
        AssetPoolObject.ReturnToPool(model, true);
    }

    private static void Add(ContainerCollectionView.SlotView view, Item item, string slot)
    {
        // Si algo falla no se repite sin parar: se vera al sacar el arma de nuevo
        Failed.Add(item.Id.ToString());
        var model = Singleton<ObjectsFactory>.Instance?.CreateItem(item, true);
        if (model == null)
        {
            Plugin.L.LogWarning($"El juego no tiene cargado el modelo de este dogtag: {item.Prefab?.path}");
            return;
        }
        view.InsertItem(item, model);
        TransformTools.SetLayersRecursively(model, LayerMask.NameToLayer("Player"));
        model.SetActive(true);
        Failed.Remove(item.Id.ToString());
    }
}

// Las casillas de la base que hay abiertas
internal static class TagViews
{
    private static readonly List<SlotView> Open = new();
    private static int _errors;

    internal static void Add(SlotView view)
    {
        Open.RemoveAll(v => v == null || v.Pointer == view.Pointer);
        Open.Add(view);
        Refresh(view, null);
    }

    // Todas las bases que se ven
    internal static void RefreshAll(Item dragged)
    {
        Open.RemoveAll(v => v == null);
        foreach (var view in Open.ToArray())
            if (view.Slot != null && Tags.IndexOf(view.Slot.ID) == 0) Refresh(view, dragged);
    }

    // Dragged: lo que se esta arrastrando, o nada
    internal static void Refresh(SlotView view, Item dragged)
    {
        if (_errors >= 5) return;
        try
        {
            if (view == null || Tags.Of(view.Slot) is not { } slots) return;
            var (full, charm) = Tags.State(slots);
            var adding = Tags.IsTag(dragged) && !Array.Exists(slots, s => s.ContainedItem?.Pointer == dragged.Pointer);
            var shown = Tags.Shown(full, charm, adding);
            var count = Array.FindAll(full, f => f).Length;
            foreach (var other in Open)
            {
                if (other == null || other.transform.parent != view.transform.parent) continue;
                var index = Array.FindIndex(slots, s => s.Pointer == other.Slot?.Pointer);
                if (index < 0) continue;
                other.gameObject.SetActive(index == shown);
                var label = other.TryCast<ModSlotView>()?._slotName;
                if (label != null && !charm && count > 0) label.text = $"DOGTAGS {count}/{slots.Length}";
            }
        }
        catch (Exception e)
        {
            _errors++;
            Plugin.L.LogError(e);
        }
    }
}

// Casilla de una pieza en la ventana de inspeccionar
public class TagSlotPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ModSlotView), nameof(ModSlotView.Show),
        new[] { typeof(Slot), typeof(ItemContext), typeof(ItemController), typeof(EFT.UI.ItemUiContext) });

    [PatchPostfix]
    public static void Postfix(ModSlotView __instance, Slot __0)
    {
        try
        {
            if (__0 != null && Tags.IndexOf(__0.ID) >= 0) TagViews.Add(__instance);
        }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}

// Al empezar a arrastrar. El juego solo avisa a las casillas de la ventana de la que sale el objeto: desde la mochila
// no llegaba a la ficha del arma. El dibujo que va con el raton es el mismo para todas
public class TagDragPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(DraggedItemView), nameof(DraggedItemView.Construct));

    [PatchPostfix]
    public static void Postfix(DraggedItemView __instance)
    {
        try
        {
            var item = __instance.ItemContext?.Item;
            if (Tags.IsTag(item)) TagViews.RefreshAll(item);
        }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}

// Al soltarlo, un poco despues: la casilla de debajo del raton aun tiene que recogerlo
public class TagDropPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(DraggedItemView), nameof(DraggedItemView.Kill));

    [PatchPostfix]
    public static void Postfix() => MainThread.Post(() => TagViews.RefreshAll(null));
}

// Al soltar algo encima de un arma, el juego lo mete en la primera ranura libre que lo admita. Un dogtag de la base cabia en
// la siguiente de la misma base y se volvia a montar. Esta es la comprobacion de que nada se meta dentro de si mismo
public class TagAgainPatch : ModulePatch
{
    private static int _errors;

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ItemExtensions), nameof(ItemExtensions.ParentRecursiveCheck));

    [PatchPostfix]
    public static void Postfix(Item __0, Item __1, ref bool __result)
    {
        if (!__result || _errors >= 5) return;
        try
        {
            if (__1 == null || !Tags.IsTag(__0) || TagAnimationPatch.TagSlot(__0.CurrentAddress) is not { } slot) return;
            // Mientras se mueve ya no esta en su ranura: el juego tiene que poder devolverlo
            if (slot.ContainedItem?.Pointer != __0.Pointer || slot.ParentItem is not { } mount) return;
            if (mount.Pointer == __1.Pointer || Plugin.MountOf(__1)?.Pointer == mount.Pointer) __result = false;
        }
        catch (Exception e)
        {
            _errors++;
            Plugin.L.LogError(e);
        }
    }
}

// Pantalla de modificar el arma
public class TagModdingPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ModdingScreenSlotView), nameof(ModdingScreenSlotView.UpdateInfo));

    [PatchPostfix]
    public static void Postfix(ModdingScreenSlotView __instance) => Hide(__instance);

    internal static void Hide(ModdingScreenSlotView view)
    {
        try
        {
            var slot = view._slot;
            if (slot == null || Tags.IndexOf(slot.ID) <= 0 || Tags.Of(slot) is not { } slots) return;
            var (full, charm) = Tags.State(slots);
            if (!Tags.Listed(full, charm, Tags.IndexOf(slot.ID))) view.gameObject.SetActive(false);
        }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}

public class TagVisibilityPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ModdingScreenSlotView), nameof(ModdingScreenSlotView.CheckVisibility));

    [PatchPostfix]
    public static void Postfix(ModdingScreenSlotView __instance) => TagModdingPatch.Hide(__instance);
}
