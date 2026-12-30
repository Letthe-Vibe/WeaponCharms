using System;
using System.Collections.Generic;
using System.Reflection;
using Comfort.Common;
using EFT.Ballistics;
using EFT.Interactive;
using EFT.InventoryLogic;
using EFT.UI;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;
using NQ = System.Numerics.Quaternion;
using NV = System.Numerics.Vector3;

namespace WeaponCharms.Client;

// Charms que estan en el mundo sin arma. Los que caen llevan la cadena suelta desde el primer momento;
// los que ya estaban puestos en el mapa aparecen tumbados
internal static class Loose
{
    private sealed class Charm
    {
        internal LootItem Loot;
        internal Transform Ring;
        internal Vector3 Last;
        internal int Still;
        internal bool Laid;
        internal int Seed;
        internal Trail Fall;
        internal Transform[] Pieces;
        internal NV[] Rest;
        internal NV Center, Half;            // caja de la figura, vista desde la union con la cadena
        internal int Mask;
        internal bool Blind, Told;
        internal bool Map;                   // lo ha puesto el mapa, no un jugador
        internal bool Wide;                  // la zona para recogerlo ya incluye la cadena
        internal readonly Landing Landing = new();
    }

    private static readonly List<Charm> All = new();
    // Sitio de la anilla en el modelo recto
    private static readonly Vector3 RingAt = new(Holder.HoleAt.X, Holder.HoleAt.Y, Holder.HoleAt.Z);
    private static float _next;
    private static int _errors, _logs, _sounds, _ends;
    private static bool _mute;
    internal static bool Spawning;           // el juego esta colocando un objeto del mapa

    internal static void Add(LootItem loot, Item item)
    {
        if (loot == null || item == null || !Plugin.IsCharm(item)) return;
        var ring = Ring(loot.transform);
        if (ring == null) return;
        Restore(ring);
        // Antes de que el juego mida su caja, para que caiga y se recoja con ese tamano
        Resize(ring, Plugin.Size * Plugin.Ground);
        All.RemoveAll(c => c.Loot == null || c.Loot.Pointer == loot.Pointer);
        var seed = 0;
        foreach (var letter in item.Id.ToString()) seed = seed * 31 + letter;
        All.Add(new Charm { Loot = loot, Ring = ring, Seed = seed & 0x7fffffff, Map = Spawning });
    }

    internal static void Step()
    {
        if (_errors >= 5 || All.Count == 0) return;
        try
        {
            var look = Time.unscaledTime >= _next;
            if (look) _next = Time.unscaledTime + 0.25f;
            for (var i = All.Count - 1; i >= 0; i--)
            {
                var c = All[i];
                // El juego reutiliza los modelos: si lo recogieron, vuelve a estar recto
                if (c.Loot == null || c.Ring == null || !c.Ring.IsChildOf(c.Loot.transform))
                {
                    if (c.Ring != null) Restore(c.Ring);
                    All.RemoveAt(i);
                    continue;
                }
                if (c.Fall != null || c.Loot.IsPhysicsOn)
                {
                    Falling(c);
                    continue;
                }
                if (!look) continue;
                var at = c.Loot.transform.position;
                var moved = (at - c.Last).sqrMagnitude > 1e-8f;
                c.Last = at;
                if (moved)
                {
                    c.Still = 0;
                    if (c.Laid) Straighten(c.Ring);
                    c.Laid = false;
                    continue;
                }
                if (c.Laid || ++c.Still < 2) continue;
                c.Laid = true;
                Lay(c);
            }
        }
        catch (Exception e)
        {
            Plugin.L.LogError(e);
            if (++_errors == 5) Plugin.L.LogWarning("Los charms sueltos se quedan rectos por errores repetidos");
        }
    }

    // Argolla, eslabones y figura cuelgan uno de otro
    internal static Transform Ring(Transform root)
    {
        foreach (var t in root.GetComponentsInChildren<Transform>(true))
            if (t.name == "ANILLA" && t.parent != null && t.parent.name == "modelo") return t;
        return null;
    }

    internal static void Straighten(Transform ring)
    {
        ring.localPosition = RingAt;
        for (var t = ring; t != null; t = Hanging.Next(t)) t.localRotation = Quaternion.identity;
    }

    private static void Resize(Transform ring, float size)
    {
        var root = ring.parent.parent;
        ring.parent.localScale = Vector3.one * size;
        var box = root == null ? null : root.Find("colider");
        if (box != null) box.localScale = Vector3.one * size;
    }

    private static BoxCollider Box(Transform ring)
    {
        var root = ring.parent.parent;
        var box = root == null ? null : root.Find("colider");
        return box == null ? null : box.GetComponent<BoxCollider>();
    }

    private static void Falling(Charm c)
    {
        if (c.Fall == null) Drop(c);
        var on = c.Loot.IsPhysicsOn;
        if (c.Fall.Asleep && !on)
        {
            if (!c.Wide) Widen(c);
            if (!c.Told)
            {
                c.Told = true;
                var low = float.MaxValue;
                for (var i = 0; i < c.Fall.Count - 1; i++) low = Mathf.Min(low, c.Fall.Floors[i].On ? NV.Dot(c.Fall.Point(i), c.Fall.Floors[i].Normal) - c.Fall.Floors[i].Level : 1);
                if (_ends++ < 5) Plugin.L.LogInfo($"Cadena parada, eslabon mas bajo a {low * 1000:F1} mm del suelo");
            }
            return;
        }
        var model = c.Ring.parent;
        var turn = N(model.rotation);
        var hook = N(model.position) + NV.Transform(c.Rest[^1], turn);
        var center = hook + NV.Transform(c.Center, turn);
        var body = on ? c.Loot.RigidBody : null;
        var speed = body == null ? NV.Zero : N(body.GetPointVelocity(U(hook)));
        var hit = c.Landing.Step(center.Y, Time.deltaTime);
        if (hit > 0) Clink(U(center), hit);
        Touch(c, center, turn, speed.Length() < 0.05f);
        c.Fall.Update(hook, turn, speed, Time.deltaTime);
        var (start, turns) = c.Fall.Pose();
        Put(c.Pieces, start, turns);
    }

    // Empieza a caer: el juego mueve solo la figura, y la cadena cuelga de ella
    private static void Drop(Charm c)
    {
        Straighten(c.Ring);
        c.Laid = false;
        c.Pieces = Pieces(c.Ring).ToArray();
        var model = c.Ring.parent;
        var scale = Mathf.Abs(model.lossyScale.x);
        c.Rest = new NV[c.Pieces.Length];
        for (var i = 0; i < c.Rest.Length; i++) c.Rest[i] = N(model.InverseTransformPoint(c.Pieces[i].position)) * scale;
        var bounds = c.Pieces[^1].GetComponent<MeshFilter>().sharedMesh.bounds;
        c.Center = N(bounds.center) * scale;
        c.Half = N(bounds.extents) * scale;

        // Con la caja entera, la cadena haria de palo y la figura podria quedarse en el aire
        var child = Box(c.Ring);
        if (child != null) Fit(child, c, false);
        if (c.Loot.BoundCollider != null) Fit(c.Loot.BoundCollider, c, false);

        c.Mask = Solid(c.Loot, out var layers);
        // Los del mapa nacen de pie a unos centimetros de la superficie. Los que tira un jugador caen como caigan
        if (c.Map && c.Loot.LastOwner == null) Settle(c, model);

        var turn = N(model.rotation);
        var hook = N(model.position) + NV.Transform(c.Rest[^1], turn);
        var body = c.Loot.RigidBody;
        c.Fall = new Trail(c.Rest, c.Rest[^1] + c.Center, c.Half, Lying.Thin * scale, hook, turn, body == null ? NV.Zero : N(body.GetPointVelocity(U(hook))), c.Seed, Roundness(c.Pieces[^1]));
        if (_logs++ < 5) Plugin.L.LogInfo($"Charm cayendo con la cadena suelta, cajas {layers}, choca con {c.Mask:X}");
    }

    private static readonly HashSet<MaterialType> Soft = new()
    {
        MaterialType.Body, MaterialType.Fabric, MaterialType.GarbagePaper, MaterialType.GenericSoft, MaterialType.GrassHigh, MaterialType.GrassLow, MaterialType.Gravel,
        MaterialType.Mud, MaterialType.Pebbles, MaterialType.Soil, MaterialType.SoilForest, MaterialType.Rubber, MaterialType.Tyre, MaterialType.Swamp, MaterialType.Snow
    };

    private static int _settled;

    // De pie solo sobre algo duro, plano y en alto, como una mesa o un estante. En el suelo o en un sofa, tumbado
    private static void Settle(Charm c, Transform model)
    {
        try
        {
            var turn = N(model.rotation);
            var center = N(model.position) + NV.Transform(c.Rest[^1] + c.Center, turn);
            if (MathF.Abs(NV.Transform(NV.UnitZ, turn).Y) < 0.35f) return;
            var why = "no se ve la superficie";
            var floor = center.Y - c.Half.Z;
            if (Physics.Raycast(U(center), Vector3.down, out var hit, 1.5f, c.Mask, QueryTriggerInteraction.Ignore))
            {
                floor = hit.point.y;
                why = hit.normal.y < 0.96f ? "inclinada" : Yielding(c, center, hit.distance) ? "blanda, asiento o basura" : Lying.Raised(N(hit.point), (from, way, far) => Far(c, from, way, far)) ? null : "suelo";
            }
            if (_settled++ < 10) Plugin.L.LogInfo($"Charm del mapa {(why == null ? "de pie: superficie dura y en alto" : "tumbado: " + why)} ({(hit.collider == null ? "nada" : hit.collider.name)})");
            if (why == null) return;

            var random = new System.Random(c.Seed);
            var side = random.Next(4);
            var thick = side % 2 == 0 ? c.Half.X : c.Half.Y;
            var middle = new NV(center.X, MathF.Min(center.Y, floor + thick + 0.015f), center.Z);
            var ahead = NV.UnitX;
            // Hacia donde quepa: puede estar pegado a una pared
            for (var i = 0; i < 12; i++)
            {
                var angle = (float)random.NextDouble() * MathF.Tau;
                ahead = new NV(MathF.Cos(angle), 0, MathF.Sin(angle));
                if (Far(c, middle, ahead, c.Half.Z * 2.5f) == null && Far(c, middle, -ahead, c.Half.Z * 1.2f) == null) break;
            }
            var down = Lying.Down(ahead, side);
            var root = c.Loot.transform;
            var place = middle - NV.Transform(c.Rest[^1] + c.Center, down);
            root.rotation = U(down) * Quaternion.Inverse(model.rotation) * root.rotation;
            root.position += U(place) - model.position;
            var body = c.Loot.RigidBody;
            if (body == null) return;
            body.position = root.position;
            body.rotation = root.rotation;
        }
        catch (Exception e) { Plugin.L.LogWarning("Un charm del mapa se queda como lo puso el juego: " + e.Message); }
    }

    // Muchos sofas llevan una caja sin material por encima de la tela: cuenta todo lo que haya hasta 4 cm mas abajo
    private static bool Yielding(Charm c, NV center, float far)
    {
        foreach (var hit in Physics.RaycastAll(U(center), Vector3.down, far + 0.04f, c.Mask, QueryTriggerInteraction.Ignore))
            if (Yielding(hit.collider)) return true;
        return false;
    }

    private static bool Yielding(Collider on)
    {
        var skin = on.GetComponentInParent<BallisticCollider>();
        if (skin != null && Soft.Contains(skin.TypeOfMaterial)) return true;
        var names = new List<string>();
        for (var t = on.transform; t != null && names.Count < 3; t = t.parent) names.Add(t.name);
        return Lying.Untidy(names);
    }

    private static float? Far(Charm c, NV from, NV way, float far) =>
        Physics.Raycast(U(from), U(way), out var hit, far, c.Mask, QueryTriggerInteraction.Ignore) ? hit.distance : null;

    private static readonly Dictionary<string, float> Shapes = new();

    // Lo redonda que es la figura, para que la cadena se apoye en ella. Las del juego no dejan leer su forma: valor normal
    private static float Roundness(Transform figure)
    {
        var mesh = figure.GetComponent<MeshFilter>().sharedMesh;
        var box = mesh.bounds;
        var key = $"{mesh.vertexCount} {box.center:F5} {box.extents:F5}";
        if (Shapes.TryGetValue(key, out var known)) return known;
        var round = Trail.Round;
        try
        {
            if (figure.childCount == 0 && mesh.isReadable)
            {
                Vector3[] points = mesh.vertices;
                var step = Math.Max(1, points.Length / 1500);
                var seen = new List<NV>();
                for (var i = 0; i < points.Length; i += step)
                {
                    var p = points[i] - box.center;
                    seen.Add(new NV(Mathf.Abs(p.x) / Mathf.Max(box.extents.x, 1e-5f), Mathf.Abs(p.y) / Mathf.Max(box.extents.y, 1e-5f), Mathf.Abs(p.z) / Mathf.Max(box.extents.z, 1e-5f)));
                }
                round = Trail.Fit(seen);
            }
        }
        catch (Exception e) { Plugin.L.LogWarning("No se pudo leer la forma de un charm: " + e.Message); }
        Shapes[key] = round;
        Plugin.L.LogInfo($"Forma de la figura para la cadena: {round:F1}");
        return round;
    }

    // Las superficies con las que choca de verdad en el juego. El objeto en si esta en una capa que no toca el suelo:
    // quien choca son sus cajas
    private static int Solid(LootItem loot, out string layers)
    {
        var ground = LayerMask.GetMask("Default", "Terrain", "HighPolyCollider", "LowPolyCollider", "DoorLowPolyCollider", "TransparentCollider");
        var mask = 0;
        layers = "";
        foreach (var box in loot.GetComponentsInChildren<Collider>())
        {
            if (!box.enabled || box.isTrigger) continue;
            layers += LayerMask.LayerToName(box.gameObject.layer) + " ";
            mask |= Hits(box.gameObject.layer);
        }
        mask &= ground;
        return mask != 0 ? mask : Hits(LayerMask.NameToLayer("Loot")) & ground;
    }

    private static int Hits(int layer)
    {
        var mask = 0;
        for (var i = 0; i < 32; i++)
            if (!Physics.GetIgnoreLayerCollision(layer, i)) mask |= 1 << i;
        return mask;
    }

    // Ya quieto: que se pueda recoger tambien apuntando a la cadena
    private static void Widen(Charm c)
    {
        c.Wide = true;
        var box = c.Loot.BoundCollider;
        if (box == null) return;
        Fit(box, c, true);
        if (_ends < 5) Plugin.L.LogInfo($"Zona para recogerlo: {box.size.x * 100:F1} x {box.size.y * 100:F1} x {box.size.z * 100:F1} cm");
    }

    private static void Fit(BoxCollider box, Charm c, bool chain)
    {
        var figure = c.Pieces[^1];
        var mesh = figure.GetComponent<MeshFilter>().sharedMesh.bounds;
        Vector3 low = Vector3.one * float.MaxValue, high = -low;
        void Add(Vector3 world)
        {
            var p = box.transform.InverseTransformPoint(world);
            low = Vector3.Min(low, p);
            high = Vector3.Max(high, p);
        }
        for (var k = 0; k < 8; k++) Add(figure.TransformPoint(mesh.center + Vector3.Scale(mesh.extents, new Vector3((k & 1) * 2 - 1, (k & 2) - 1, (k & 4) / 2 - 1))));
        if (chain) for (var i = 0; i < c.Fall.Count; i++) Add(U(c.Fall.Point(i)));
        box.center = (low + high) / 2;
        var size = high - low;
        // La de recoger no choca con nada: con el margen que el juego da a los objetos pequenos es facil apuntarle
        if (box == c.Loot.BoundCollider && (box.isTrigger || !c.Loot.IsPhysicsOn)) size = new Vector3(Reach(size.x), Reach(size.y), Reach(size.z));
        box.size = size;
    }

    // La regla del juego (la mitad mas, hasta 12,5 cm) y como minimo 9 cm
    private static float Reach(float size) => Mathf.Max(size, Mathf.Min(size * 1.5f, 0.125f), 0.09f);

    // Suelo debajo de cada eslabon y pared entre el y la figura, que nunca esta dentro de nada
    private static void Touch(Charm c, NV center, NQ turn, bool still)
    {
        // Si la figura esta parada, algo la sostiene: aunque no lo veamos, la cadena no puede caer mas abajo
        Trail.Wall below = default;
        if (still && !Look(c, center, -NV.UnitY, 3 * c.Half.Length()).On)
        {
            NV x = NV.Transform(NV.UnitX, turn), y = NV.Transform(NV.UnitY, turn), z = NV.Transform(NV.UnitZ, turn);
            var tall = MathF.Abs(x.Y) * c.Half.X + MathF.Abs(y.Y) * c.Half.Y + MathF.Abs(z.Y) * c.Half.Z;
            below = new Trail.Wall { On = true, Normal = NV.UnitY, Level = center.Y - tall };
            if (!c.Blind) Plugin.L.LogWarning("No se encuentra el suelo bajo un charm: se usa la altura de la figura");
            c.Blind = true;
        }
        for (var i = 0; i < c.Fall.Count - 1; i++)
        {
            var p = c.Fall.Point(i);
            var from = new NV(p.X, MathF.Max(p.Y, center.Y) + 0.005f, p.Z);
            c.Fall.Floors[i] = Look(c, from, -NV.UnitY, from.Y - p.Y + 0.12f);
            if (!c.Fall.Floors[i].On) c.Fall.Floors[i] = below;
            var way = p - center;
            var far = way.Length();
            c.Fall.Walls[i] = far < 1e-4f ? default : Look(c, center, way / far, far + 0.004f);
        }
    }

    private static Trail.Wall Look(Charm c, NV from, NV way, float far)
    {
        if (!Physics.Raycast(U(from), U(way), out var hit, far, c.Mask, QueryTriggerInteraction.Ignore)) return default;
        if (hit.transform != null && hit.transform.IsChildOf(c.Loot.transform)) return default;
        var normal = N(hit.normal);
        return new Trail.Wall { On = true, Normal = normal, Level = NV.Dot(normal, N(hit.point)) };
    }

    private static List<Transform> Pieces(Transform ring)
    {
        var pieces = new List<Transform>();
        for (var t = ring; t != null; t = Hanging.Next(t)) pieces.Add(t);
        return pieces;
    }

    private static void Put(IReadOnlyList<Transform> pieces, NV start, NQ[] turns)
    {
        pieces[0].position = U(start);
        for (var i = 0; i < turns.Length; i++) pieces[i].rotation = new Quaternion(turns[i].X, turns[i].Y, turns[i].Z, turns[i].W);
    }

    // Como salio del paquete: para el inventario o para colgarlo de un arma
    private static void Restore(Transform ring)
    {
        Straighten(ring);
        Resize(ring, 1);
        var box = Box(ring);
        if (box == null) return;
        // La caja que rodea la cadena recta y la figura: cada charm tiene la suya
        Vector3 low = Vector3.one * float.MaxValue, high = -low;
        foreach (var piece in Pieces(ring))
        {
            var filter = piece.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null) continue;
            var mesh = filter.sharedMesh.bounds;
            for (var k = 0; k < 8; k++)
            {
                var p = box.transform.InverseTransformPoint(piece.TransformPoint(mesh.center + Vector3.Scale(mesh.extents, new Vector3((k & 1) * 2 - 1, (k & 2) - 1, (k & 4) / 2 - 1))));
                low = Vector3.Min(low, p);
                high = Vector3.Max(high, p);
            }
        }
        if (low.x > high.x) return;
        box.center = (low + high) / 2;
        box.size = high - low;
    }

    // El juego solo tiene sonidos de caida para armas y cargadores: aqui suena la cadena del inventario, en el sitio del golpe
    private static void Clink(Vector3 at, float speed)
    {
        if (_mute) return;
        try
        {
            var camera = Camera.main;
            if (camera == null || (camera.transform.position - at).sqrMagnitude > 25 * 25) return;
            var clip = Singleton<GUISounds>.Instance?.GetItemClip("jewelry", EInventorySoundType.drop);
            var audio = MonoBehaviourSingleton<BetterAudio>.Instance;
            if (clip == null || audio == null) return;
            var options = PlayOptions.Default.Clone();
            options.volume = Mathf.Clamp(speed / 4, 0.25f, 1);
            audio.PlayAtPoint(at, clip, BetterAudio.AudioSourceGroupType.ItemDrop, 25, ref options, -1);
            if (_sounds++ < 3) Plugin.L.LogInfo($"Charm contra el suelo a {speed:F1} m/s");
        }
        catch (Exception e)
        {
            _mute = true;
            Plugin.L.LogWarning("Los charms no sonaran al caer: " + e.Message);
        }
    }

    // Antes de la foto de un icono: si es el modelo que estaba en el suelo, recto otra vez
    internal static void ForPhoto(Transform model)
    {
        var ring = Ring(model);
        if (ring != null && (ring.localPosition != RingAt || ring.parent.localScale != Vector3.one)) Restore(ring);
    }

    private static void Lay(Charm c)
    {
        Straighten(c.Ring);
        var pieces = Pieces(c.Ring);
        if (pieces.Count < 3) return;
        var model = c.Ring.parent;
        var turn = N(model.rotation);
        var scale = Mathf.Abs(model.lossyScale.x);
        var rest = new NV[pieces.Count];
        for (var i = 0; i < rest.Length; i++) rest[i] = N(model.InverseTransformPoint(pieces[i].position));

        var up = Lying.Face(turn, NV.UnitY);
        // La superficie es la cara de abajo de la caja con la que ha caido
        var floor = float.MaxValue;
        foreach (var piece in pieces)
        {
            var mesh = piece.GetComponent<MeshFilter>().sharedMesh.bounds;
            for (var k = 0; k < 8; k++)
            {
                var corner = mesh.center + Vector3.Scale(mesh.extents, new Vector3((k & 1) * 2 - 1, (k & 2) - 1, (k & 4) / 2 - 1));
                floor = Mathf.Min(floor, NV.Dot(N(piece.TransformPoint(corner)), up));
            }
        }
        var figure = new Pose { Position = N(pieces[^1].position), Rotation = turn };
        var shape = pieces[^1].GetComponent<MeshFilter>().sharedMesh.bounds;
        var (start, turns) = Lying.Lay(rest, figure, N(shape.center), N(shape.extents), scale, up, floor, c.Seed);
        Put(pieces, start, turns);
        // La zona para recogerlo, donde ha quedado
        c.Pieces = pieces.ToArray();
        if (c.Loot.BoundCollider != null) Fit(c.Loot.BoundCollider, c, false);
        if (_logs++ < 5) Plugin.L.LogInfo("Charm suelto colocado sobre una superficie");
    }

    private static Vector3 U(NV v) => new(v.X, v.Y, v.Z);
    private static Quaternion U(NQ q) => new(q.X, q.Y, q.Z, q.W);
    private static NV N(Vector3 v) => new(v.x, v.y, v.z);
    private static NQ N(Quaternion q) => new(q.x, q.y, q.z, q.w);
}

// Solo los objetos que coloca el mapa pasan por aqui
public class SpawnPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.GetDeclaredMethods(typeof(EFT.GameWorld))
        .Find(m => m.Name == nameof(EFT.GameWorld.SpawnLootItem) && m.GetParameters().Length == 4);

    [PatchPrefix]
    public static void Prefix() => Loose.Spawning = true;

    [PatchPostfix]
    public static void Postfix() => Loose.Spawning = false;
}

public class LootPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.GetDeclaredMethods(typeof(LootItem))
        .Find(m => m.Name == nameof(LootItem.Init) && m.GetParameters().Length == 7);

    [PatchPrefix]
    public static void Prefix(LootItem __instance, Item __0)
    {
        try { Loose.Add(__instance, __0); }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}
