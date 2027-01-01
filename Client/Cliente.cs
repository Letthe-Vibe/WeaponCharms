using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.UI.DragAndDrop;
using EFT.Utilities;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using SPTushonka.Reflection.Il2Cpp;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace WeaponCharms.Client;

// Las armas del juego no traen un punto donde pegar el soporte. Este plugin lo crea justo antes
// de que el juego coloque los accesorios. El llavero cuelga del punto que ya trae el soporte.
[BepInPlugin("com.letthezoka.weaponcharms", "lettheZoka-WeaponCharms", "1.1.0")]
[BepInDependency("com.sptushonka.core")]
public class Plugin : BasePlugin
{
    internal static ManualLogSource L;
    private static ConfigEntry<float> _side, _length, _height;
    internal static ConfigEntry<float> Force, Weight, Brake, Figure;
    internal static ConfigEntry<bool> Swing, Collide;
    // Puntos donde cuelga un llavero (dentro de cada soporte)
    internal static readonly List<Transform> Bones = new();
    // Puntos del arma donde se pega el soporte
    internal static readonly List<Mount> Mounts = new();
    // Sitio de cada arma concreta: el elegido en el menu (se guarda) o el que encontro el buscador
    internal static Places Chosen, Found;
    internal static readonly Copies Copies = new();
    // El tamano lo decide el modelo
    internal const float Size = 1;
    // En el suelo, algo mas grande que en el arma para que se vea
    internal const float Ground = 1.5f;
    internal static string Folder;

    public override void Load()
    {
        L = Log;
        Folder = System.IO.Path.GetDirectoryName(typeof(Plugin).Assembly.Location);
        Chosen = Open("WeaponCharms.sitios.txt");
        Found = Open("WeaponCharms.automaticos.txt");
        _side = Bind("Soporte - lado", -0.0142f, -0.06f, 0.06f, "Base: lado", "Mount: side", "Metros. Negativo = lado izquierdo del arma.", "Meters. Negative = left side of the weapon.");
        _length = Bind("Soporte - largo", -0.3804f, -0.8f, 0.2f, "Base: largo", "Mount: length", "Metros. Más negativo = más hacia el cañón.", "Meters. More negative = closer to the muzzle.");
        _height = Bind("Soporte - alto", 0.0097f, -0.15f, 0.12f, "Base: alto", "Mount: height", "Metros. Más negativo = más abajo.", "Meters. More negative = lower.");
        Swing = Config.Bind("Balanceo", "Activado", true, Help(null, "Balanceo", "Swing", "Activado", "Enabled", "El charm se balancea al mover el arma.", "The charm swings when the weapon moves."));
        Collide = Config.Bind("Balanceo", "Colision con el arma", true, Help(null, "Balanceo", "Swing", "Colisión con el arma", "Weapon collision", "El charm no atraviesa el arma.", "The charm does not pass through the weapon."));
        Force = Slider("Inercia", 0.73f, 0f, 3f, "Inercia", "Inertia", "Cuánto le afectan tus movimientos. 0 = nada, 1 = normal.", "How much your movements affect it. 0 = not at all, 1 = normal.");
        Weight = Slider("Gravedad", 2f, 0.5f, 20f, "Gravedad", "Gravity", "Más baja = movimiento más lento. La real es 9.8.", "Lower = slower movement. Real gravity is 9.8.");
        Brake = Slider("Amortiguacion", 8f, 0f, 15f, "Amortiguación", "Damping", "Más baja = tarda más en pararse.", "Lower = takes longer to stop.");
        Figure = Slider("Peso de la figura", 4.3f, 0.5f, 10f, "Peso de la figura", "Figure weight", "Más bajo = la cadena serpentea más. Más alto = va más tensa.", "Lower = the chain snakes more. Higher = the chain stays tighter.");
        // Por separado: si una falla, la otra sigue funcionando
        Enable(() => new AttachPatch());
        Enable(() => new InsertPatch());
        Enable(() => new IconPatch());
        Enable(() => new WeaponIconPatch());
        Enable(() => new TagSlotPatch());
        Enable(() => new TagDragPatch());
        Enable(() => new TagDropPatch());
        Enable(() => new TagAgainPatch());
        Enable(() => new TagModdingPatch());
        Enable(() => new TagVisibilityPatch());
        Enable(() => new TagAnimationPatch());
        Enable(() => new DrawIconPatch());
        Enable(() => new BuildScreenPatch());
        Enable(() => new LootPatch());
        Enable(() => new SpawnPatch());
        Enable(() => new PivotPhotoPatch());
        Enable(() => new BoundsPhotoPatch());
        Enable(() => new ScreenPatch());
        Enable(() => new EscapePatch());
        Enable(() => new ZoomPatch());
        Enable(() => new HandsPatch());
        Enable(() => new ShotPatch());
        try
        {
            AddComponent<MenuDriver>();
            L.LogInfo("Menu de colocacion activo");
        }
        catch (Exception e) { L.LogError(e); }
        try
        {
            AddComponent<SwingDriver>();
            L.LogInfo("Balanceo activo");
            HangingTags.Warm();
        }
        catch (Exception e) { L.LogError(e); }
    }

    private static Places Open(string name)
    {
        var places = new Places(System.IO.Path.Combine(BepInEx.Paths.ConfigPath, name));
        try
        {
            places.Load();
            L.LogInfo($"{name}: {places.Count} armas");
            if (places.Skipped > 0) L.LogWarning($"{places.Skipped} sitios de {name} no se entienden; hay copia en {name}.danado");
        }
        catch (Exception e) { L.LogError(e); }
        return places;
    }

    private static void Enable(Func<ModulePatch> create)
    {
        try
        {
            var patch = create();
            patch.Enable();
            L.LogInfo(patch.GetType().Name + " activo");
        }
        catch (Exception e) { L.LogError(e); }
    }

    // Los nombres con los que se guarda no cambian; solo se traduce lo que ensena F12
    private static ConfigDescription Help(AcceptableValueBase range, string group, string groupEn, string name, string nameEn, string help, string helpEn)
    {
        var shown = new ConfigurationManagerAttributes();
        Lang.OnChange(() => (shown.Category, shown.DispName, shown.Description) = (Lang.T(group, groupEn), Lang.T(name, nameEn), Lang.T(help, helpEn)));
        return new ConfigDescription(help, range, shown);
    }

    private ConfigEntry<float> Bind(string key, float value, float min, float max, string name, string nameEn, string help, string helpEn)
    {
        var entry = Config.Bind("M4A1", key, value, Help(new AcceptableValueRange<float>(min, max), "M4A1", "M4A1", name, nameEn, help, helpEn));
        entry.SettingChanged += (_, _) =>
        {
            foreach (var mount in Mounts) Place(mount);
        };
        return entry;
    }

    // Con limites, F12 muestra una barra y no se puede escribir un numero mal formado
    private ConfigEntry<float> Slider(string key, float value, float min, float max, string name, string nameEn, string help, string helpEn) =>
        Config.Bind("Balanceo", key, value, Help(new AcceptableValueRange<float>(min, max), "Balanceo", "Swing", name, nameEn, help, helpEn));

    // Un llavero colgado: hay que balancearlo
    internal static void Track(Transform bone)
    {
        Bones.RemoveAll(b => b == null);
        if (!Bones.Contains(bone)) Bones.Add(bone);
    }

    internal static void AddMount(Mount mount)
    {
        Mounts.RemoveAll(m => m.Bone == null || m.Bone == mount.Bone);
        Mounts.Add(mount);
        Watch(mount);
        Place(mount);
    }

    // El juego puede mover el punto al colocar la pieza: lo devolvemos a su sitio
    internal static void PlaceAgain(Transform bone)
    {
        foreach (var mount in Mounts)
            if (mount.Bone == bone) Place(mount);
    }

    // Es un llavero de una copia para iconos?
    internal static bool IsPhoto(Transform bone) => PhotoOf(bone) != null;

    // El arma la lleva otro: un PMC de la incursion
    internal static Mount GuestOf(Transform bone)
    {
        foreach (var mount in Mounts)
            if (mount.Guest && mount.Bone != null && bone.IsChildOf(mount.Bone)) return mount;
        return null;
    }

    internal static Mount MountAt(Transform bone)
    {
        foreach (var mount in Mounts)
            if (!mount.Photo && mount.Bone != null && bone.IsChildOf(mount.Bone)) return mount;
        return null;
    }

    // Un llavero ajeno a esta distancia no se distingue: ni se busca su sitio ni se balancea
    private const float FarAway = 30;

    internal static void Own(string id)
    {
        try { Found.Own(id); }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { L.LogWarning("No se pudo guardar el sitio: " + e.Message); }
    }

    // Armas que han sido de un PMC desde que se abrio el juego
    private static readonly HashSet<string> Strangers = new();

    // De un PMC, o aparecida en la incursion sin saberse aun de quien es
    internal static bool IsForeign(Mount mount)
    {
        if (!Strangers.Contains(mount.ItemId) && (!EFT.InGameStatus.InRaid || Stow.IsMine(mount.Item))) return false;
        Strangers.Add(mount.ItemId);
        Watch(mount);
        return true;
    }

    internal static void Watch(Mount mount)
    {
        if (mount.Photo || mount.Bone == null) return;
        if (Stow.IsGuest(mount.Item)) Strangers.Add(mount.ItemId);
        // Sigue siendo ajena en el suelo o en su cadaver, hasta que la coge el jugador
        if (Strangers.Contains(mount.ItemId) && !Stow.IsMine(mount.Item)) mount.Guest = true;
        else if (mount.Guest && Stow.IsMine(mount.Item))
        {
            mount.Guest = false;
            Own(mount.ItemId);
        }
        var camera = mount.Guest ? Camera.main : null;
        mount.Far = camera != null && (camera.transform.position - mount.Bone.position).sqrMagnitude > FarAway * FarAway;
    }

    private static Mount PhotoOf(Transform bone)
    {
        foreach (var mount in Mounts)
            if (mount.Photo && mount.Bone != null && (bone == mount.Bone || bone.IsChildOf(mount.Bone))) return mount;
        return null;
    }

    // En las copias para iconos, el llavero se deja ya colgando
    internal static void Pose(Transform bone)
    {
        if (PhotoOf(bone) is { } mount) Pose(mount, false);
    }

    // El juego va a hacer la foto de este modelo, ya con todas sus piezas
    internal static void PoseForPhoto(Transform model)
    {
        // La base suelta, sin arma, tambien puede llevar dogtags
        foreach (var bone in Bones)
            if (bone != null && bone.IsChildOf(model) && Tags.Any(bone) && PhotoOf(bone) == null) SwingDriver.Settle(bone, true);
        foreach (var mount in Mounts)
            if (mount.Photo && mount.Bone != null && mount.Bone.childCount > 0 && mount.Bone.IsChildOf(model)) Pose(mount, true);
    }

    private static void Pose(Mount mount, bool now)
    {
        foreach (var part in mount.Bone.GetComponentsInChildren<Transform>(true))
            if (part.name == AttachPatch.CharmSlot && (part.childCount > 0 || Tags.Any(part))) SwingDriver.Settle(part, now);
    }

    internal static void PlaceAll(string itemId)
    {
        foreach (var mount in Mounts)
            if (mount.ItemId == itemId) Place(mount);
    }

    // Un sitio solo vale mientras siga puesta la pieza donde se pego
    internal static MountState Check(Mount mount) => Check(mount.Item, mount.ItemId, mount.IsM4, out _);

    private static MountState Check(Item weapon, string id, bool isM4, out Place place)
    {
        // La de un PMC no hereda el sitio de una del jugador ni los ajustes de la M4A1: tiene el suyo
        var stranger = Strangers.Contains(id) || Stow.IsGuest(weapon);
        var fell = false;
        if (Chosen.TryGet(id, out place))
        {
            if (Holds(weapon, place)) return MountState.Chosen;
            fell = true;
        }
        // Una copia lleva el soporte donde lo lleva su arma, mientras conserve la pieza de debajo
        if (!stranger && Copies.From(id) is { } real)
        {
            if (Chosen.TryGet(real, out place) && Holds(weapon, place)) return MountState.Chosen;
            if (Found.TryGet(real, out place) && Holds(weapon, place)) return MountState.Found;
        }
        if (Found.TryGet(id, out place) && Holds(weapon, place)) return MountState.Found;
        if (!fell && !stranger && Copies.Twin(id, Print(weapon), other => Chosen.TryGet(other, out _)) is { } twin && Chosen.TryGet(twin, out place) && Holds(weapon, place))
        {
            // Las armas del jugador van por libre; una copia ya no se separa de la suya
            if (!Stow.IsMine(weapon)) Copies.Link(id, twin);
            return MountState.Found;
        }
        // En la M4A1 mandan los ajustes de F12, salvo que ya tenga sitio
        if (isM4 && !fell && !stranger)
        {
            place = null;
            return MountState.Fixed;
        }
        place = null;
        return MountState.None;
    }

    // Donde lleva el soporte un arma, o nada si no lleva o aun no se sabe
    internal static Pose? Spot(Item item)
    {
        if (!HasMount(item)) return null;
        var isM4 = Template(item) == AttachPatch.M4A1;
        var id = item.Id.ToString();
        Copies.Seen(id, Print(item));
        Stow.Add(item);
        var state = Check(item, id, isM4, out var place);
        if (state == MountState.Fixed) return new Pose { Position = Fixed, Rotation = System.Numerics.Quaternion.Identity };
        return place?.Pose;
    }

    // Tiene una culata que se pliega?
    internal static bool Folds(Item item) => item.TryCast<Weapon>()?.GetFoldable() != null;

    internal static Item MountOf(Item weapon) => InSlot(weapon, AttachPatch.MountSlot);

    internal static Item CharmOf(Item mount) => InSlot(mount, AttachPatch.CharmSlot);

    internal static bool HasMount(Item item) => MountOf(item) != null;

    // El soporte o un charm del mod, por su numero
    internal static bool IsOurs(Item item) => Template(item).StartsWith("67a0c011eeee3333", StringComparison.OrdinalIgnoreCase);

    // Los de charms.json empiezan por c; los de prueba, por 0000000a
    internal static bool IsCharm(Item item) => Template(item) is var id && (id.StartsWith("67a0c011eeee3333c") || id.StartsWith("67a0c011eeee3333000000a"));

    // Cambia cuando cambia el dibujo de un charm: el nombre de su archivo lleva un numero que sale del modelo
    internal static int LookOf(Item item)
    {
        var hash = unchecked((int)2166136261);
        foreach (var letter in item.Prefab?.path ?? "") hash = unchecked((hash ^ letter) * 16777619);
        return hash;
    }

    // Sitio donde esta pegado, elegido o automatico
    internal static Place PlaceOf(string id) => Chosen.TryGet(id, out var place) || Found.TryGet(id, out place) ? place : null;

    // El soporte ya no esta en el arma: el sitio de antes deja de valer
    internal static void Forget(string id)
    {
        try
        {
            Chosen.Remove(id);
            Found.Remove(id);
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { L.LogWarning("No se pudo actualizar el archivo de sitios: " + e.Message); }
    }

    // Apunta el sitio y lo guarda en disco
    internal static string[] Keep(Places places, Mount mount, Spot spot)
    {
        var holders = Places.Holders(mount.Item, spot.Path ?? "", InSlot, Template);
        try { places.Set(mount.ItemId, new Place { Pose = spot.Pose, Base = holders }, !mount.Guest); }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { L.LogWarning("Sitio colocado, pero no se pudo guardar en disco: " + e.Message); }
        return holders;
    }

    private static System.Numerics.Vector3 Fixed => new(_side.Value, _length.Value, _height.Value);

    // Se quito la pieza donde el jugador lo habia pegado
    internal static bool Fell(Mount mount) => mount.State != MountState.Chosen && Chosen.TryGet(mount.ItemId, out _);

    internal static bool Holds(Item weapon, Place place) => Places.Holds(weapon, place.Base, InSlot, Template);

    internal static string Print(Item item) => Copies.Print(item, Pieces, Template);

    // De que arma cuelga este llavero, dicho por sus piezas y no por lo que se ve en este momento.
    // Magazine es el cargador puesto, o nada
    internal static (string Gun, string Magazine) Outline(Transform bone, Transform weapon)
    {
        foreach (var mount in Mounts)
        {
            // El fantasma del menu no cuelga del soporte, pero si de la misma arma
            if (mount.Bone == null || !bone.IsChildOf(mount.Bone) && mount.Frame != weapon) continue;
            var fold = mount.Item.TryCast<Weapon>()?.GetFoldable();
            var clip = InSlot(mount.Item, "mod_magazine");
            return (Copies.Outline(mount.Item, Pieces, Template, AttachPatch.MountSlot) + (fold != null && fold.Folded ? " plegada" : ""), clip == null ? null : Template(clip));
        }
        return ("?" + weapon.Pointer, null);
    }

    private static IEnumerable<(string Name, Item Piece)> Pieces(Item owner)
    {
        var slots = owner.TryCast<CompoundItem>()?.Slots;
        if (slots == null) yield break;
        foreach (var slot in slots) yield return (slot.ID, slot.ContainedItem);
    }

    private static Item InSlot(Item owner, string name)
    {
        var slots = owner.TryCast<CompoundItem>()?.Slots;
        if (slots == null) return null;
        foreach (var slot in slots)
            if (slot.ID == name) return slot.ContainedItem;
        return null;
    }

    private static string Template(Item item) => item.TemplateId.ToString();

    // Manda lo que eligio el jugador; despues, los ajustes de la M4A1 o el sitio encontrado en las demas
    internal static void Place(Mount mount)
    {
        if (mount.Bone == null) return;
        mount.State = Check(mount.Item, mount.ItemId, mount.IsM4, out var place);
        if (mount.State is MountState.Chosen or MountState.Found) Put(mount.Bone, place.Pose);
        else Put(mount.Bone, new Pose { Position = mount.IsM4 ? Fixed : mount.Guess, Rotation = System.Numerics.Quaternion.Identity });
        // El arma de un PMC sin ningun sitio valido: mejor no verlo que verlo flotando
        if (mount is { Guest: true, Hopeless: true, State: MountState.None }) mount.Bone.localScale = Vector3.zero;
    }

    // El modelo ya viene en las coordenadas del arma, con el origen en la cara del soporte que la toca
    internal static void Put(Transform bone, Pose pose)
    {
        bone.localPosition = new Vector3(pose.Position.X, pose.Position.Y, pose.Position.Z);
        bone.localRotation = new Quaternion(pose.Rotation.X, pose.Rotation.Y, pose.Rotation.Z, pose.Rotation.W);
        bone.localScale = Vector3.one * Size;
    }
}

// Punto donde se pega el soporte en un arma visible
internal enum MountState { None, Fixed, Found, Chosen }

internal sealed class Mount
{
    internal Item Item;
    internal MountState State;
    internal bool Searched;              // ya se busco un sitio plano para este modelo
    internal bool Hopeless;              // y no lo tiene
    internal Transform Bone, Frame;
    internal string ItemId;
    internal bool IsM4;
    internal bool Guest, Far;            // la lleva otro; y ademas esta lejos
    internal bool Photo;                 // copia que el juego usa para dibujar el icono
    // Solo hace falta si aun no tiene sitio, y mirarlo cuesta
    internal System.Numerics.Vector3 Guess => _guess ??= AttachPatch.Guess(Frame);
    private System.Numerics.Vector3? _guess;
}

// Cuando el juego coloca el soporte fijamos su sitio, y cuando cuelga el llavero lo balanceamos
public class InsertPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(ContainerCollectionView.SlotView), nameof(ContainerCollectionView.SlotView.InsertItem));

    [PatchPostfix]
    public static void Postfix(ContainerCollectionView.SlotView __instance)
    {
        try
        {
            var bone = __instance.Bone;
            if (bone == null) return;
            var name = bone.name;
            if (name != AttachPatch.MountSlot && Tags.IndexOf(name) < 0) return;
            if (Tags.IsTag(__instance.Item))
            {
                HangTag(__instance, name);
                return;
            }
            Handle(bone, name);
            // El juego puede retocar la pieza justo despues: repasamos en el siguiente fotograma
            MainThread.Post(() =>
            {
                try
                {
                    if (bone == null) return;
                    Handle(bone, name);
                }
                catch (Exception e) { Plugin.L.LogError(e); }
            });
        }
        catch (Exception e) { Plugin.L.LogError(e); }
    }

    private static void HangTag(ContainerCollectionView.SlotView view, string name)
    {
        var (model, item, index) = (view.ItemView, view.Item, Tags.IndexOf(name));
        if (model == null) return;
        Tags.Hang(model, item, index);
        var first = view.Bone.parent == null ? null : view.Bone.parent.Find(AttachPatch.CharmSlot);
        if (first != null)
        {
            Plugin.Track(first);
            Plugin.Pose(first);
        }
        MainThread.Post(() =>
        {
            try
            {
                // Puede que en ese fotograma ya lo hayan quitado
                if (model != null && model.parent != null && model.parent.name == name)
                {
                    Tags.Hang(model, item, index);
                    if (first != null) Plugin.Pose(first);
                }
            }
            catch (Exception e) { Plugin.L.LogError(e); }
        });
    }

    private static void Handle(Transform bone, string name)
    {
        if (name == AttachPatch.CharmSlot) Plugin.Track(bone);
        else Plugin.PlaceAgain(bone);
        Plugin.Pose(bone);
    }
}

// El juego busca en el modelo un hijo con el nombre de cada ranura.
// Lo creamos en el marco del arma, que se llama igual en todas, antes de esa busqueda.
public class AttachPatch : ModulePatch
{
    internal const string MountSlot = "mod_charm", CharmSlot = "mod_keychain";
    internal const string Frame = "weapon";
    internal const string M4A1 = "5447a9cd4bdc2dbd208b4567";
    private static readonly HashSet<string> Logged = new();

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ObjectsFactory), nameof(ObjectsFactory.AttachMods));

    [PatchPrefix]
    public static void Prefix(ContainerCollection __0, ContainerCollectionView __1)
    {
        try
        {
            var item = __0?.TryCast<CompoundItem>();
            var root = __1?.GameObject;
            if (item?.Slots == null || root == null) return;
            if (Plugin.IsOurs(item)) Tags.AddHooks(root);
            if (!HasSlot(item.Slots)) return;

            var isM4 = item.TemplateId.ToString() == M4A1;
            var id = item.Id.ToString();
            // El arma de un PMC puede ser igual que una del jugador, pero no es la copia de un icono
            var original = Stow.IsGuest(item) ? id : Plugin.Copies.Original(id, Plugin.Print(item), Time.realtimeSinceStartup);
            if (original == id && Plugin.HasMount(item)) Stow.Add(item);
            if (original == id) Builds.Adopt(item);
            // El arma puede traer varias versiones del modelo: preparamos todas
            var count = 0;
            foreach (var frame in root.GetComponentsInChildren<Transform>(true))
            {
                if (frame.name != Frame) continue;
                var bone = frame.Find(MountSlot);
                if (bone == null)
                {
                    bone = new GameObject(MountSlot) { layer = frame.gameObject.layer }.transform;
                    bone.SetParent(frame, false);
                }
                Plugin.AddMount(new Mount { Item = item, Bone = bone, Frame = frame, ItemId = original, Photo = original != id, IsM4 = isM4 });
                count++;
            }
            if (count == 0 && Logged.Add(root.name)) Plugin.L.LogWarning("No encuentro donde pegar el soporte en " + root.name);
        }
        catch (Exception e) { Plugin.L.LogError(e); }
    }

    // Para el primer instante, mientras se busca un sitio de verdad: el lado izquierdo de la pieza mas grande del cuerpo
    internal static System.Numerics.Vector3 Guess(Transform frame)
    {
        var best = 0f;
        var spot = new Vector3(-0.02f, -0.35f, 0f);
        foreach (var filter in frame.GetComponentsInChildren<MeshFilter>(true))
        {
            var mesh = filter.sharedMesh;
            if (mesh == null || !IsBody(filter.transform, frame)) continue;
            var box = mesh.bounds;
            var lo = new Vector3(9, 9, 9);
            var hi = -lo;
            for (var i = 0; i < 8; i++)
            {
                var corner = box.center + Vector3.Scale(box.extents, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2 - 1));
                var p = frame.InverseTransformPoint(filter.transform.TransformPoint(corner));
                lo = Vector3.Min(lo, p);
                hi = Vector3.Max(hi, p);
            }
            var size = hi - lo;
            var volume = size.x * size.y * size.z;
            if (volume <= best) continue;
            best = volume;
            spot = new Vector3(lo.x, (lo.y + hi.y) / 2, lo.z + size.z * 0.65f);
        }
        return new(spot.x, spot.y, spot.z);
    }

    private static bool IsBody(Transform part, Transform frame)
    {
        if (part.name.Contains("bolt", StringComparison.OrdinalIgnoreCase)) return false;
        for (; part != null && part != frame; part = part.parent)
            if (part.name.StartsWith("mod_")) return false;
        return true;
    }

    private static bool HasSlot(Il2CppReferenceArray<Slot> slots)
    {
        foreach (var slot in slots)
            if (slot.ID == MountSlot) return true;
        return false;
    }
}

// El juego busca el dibujo de una ranura vacia en "Slots/<nombre>" y no tiene uno para las nuestras.
// Antes de que lo pida, dejamos en su cache el dibujo de los accesorios tacticos con ese nombre.
public class IconPatch : ModulePatch
{
    private static readonly HashSet<string> Logged = new();

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ModSlotView), nameof(ModSlotView.Show),
        new[] { typeof(Slot), typeof(ItemContext), typeof(ItemController), typeof(ItemUiContext) });

    [PatchPrefix]
    public static void Prefix(Slot __0)
    {
        try
        {
            var id = __0?.ID;
            if (id != AttachPatch.MountSlot && Tags.IndexOf(id) < 0) return;
            var key = "Slots/" + id;
            var cache = ResourcesCache._storage;
            if (cache.ContainsKey(key) && cache[key] != null) return;
            var sprite = ResourcesCache.Pop<Sprite>("Slots/mod_tactical");
            if (sprite != null) cache[key] = sprite;
            else if (Logged.Add(id)) Plugin.L.LogWarning("No hay dibujo para la ranura " + id);
        }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}
