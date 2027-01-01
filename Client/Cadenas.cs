using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Comfort.Common;
using Diz.Resources;
using EFT;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Bindings;
using UnityEngine.Rendering;
using NV = System.Numerics.Vector3;
using NQ = System.Numerics.Quaternion;

namespace WeaponCharms.Client;

// Que es cada cosa en el modelo de un dogtag. Turn y Shift: como se endereza para que cuelgue, con el frente hacia fuera.
// Verts: puntos del modelo, para saber que es el esperado. Bead: primer triangulo de una bolita, o -1 si su cadena no es de
// bolitas. Hole y Span: altura del agujero y, si cuelga de dos, lo que se aparta cada uno. Plate: triangulos de la chapa
internal sealed record TagShape(Quaternion Turn, Vector3 Shift, int Verts, int Bead, float Hole, float Span, params (int First, int Count)[] Plate);

// La cadena y la chapa se sacan del modelo que tiene cada jugador en su juego: el mod no reparte nada de el
internal sealed class TagMesh
{
    internal sealed class Bead
    {
        internal Vector3[] Points, Normals;
        internal Vector4[] Tangents;
        internal Vector2[] Uv;
        internal int[] Triangles;
        internal float Radius;
        internal Material Material;              // si es prestada de otro dogtag
    }

    // El modelo del que se toma la cadena para los que traen una tira plana
    private const string Lender = "item_barter_dogtags_prestige_01.bundle";
    private const string LenderKey = "assets/content/items/barter/item_barter_dogtags_prestige_01/" + Lender;
    private const int BeadTriangles = 48, Stride = 36;
    private static readonly Dictionary<string, TagMesh> Known = new();
    private static readonly HashSet<string> Failed = new();
    private static Bead _lent;
    private static Il2CppSystem.Object _token;
    private static bool _asked, _noLender;
    private static float _askedAt, _nextLook;

    internal TagShape Shape;
    internal string Name;
    internal Mesh Plate;
    internal NV Half, Middle;                    // Middle: centro de la chapa, visto desde la argolla cuando cuelga recta
    internal Bead Own;

    internal static MeshFilter Find(Transform model, TagShape shape)
    {
        foreach (var filter in model.GetComponentsInChildren<MeshFilter>(true))
        {
            var mesh = filter.sharedMesh;
            if (mesh != null && mesh.vertexCount == shape.Verts && !filter.name.Contains("SHADOW", StringComparison.OrdinalIgnoreCase)) return filter;
        }
        return null;
    }

    // No se va a poder: que se vea como en el juego
    internal static bool Never(string name) => Failed.Contains(name) || _noLender && Known.TryGetValue(name, out var known) && known.Own == null;

    // Nada si no se puede, o si aun se esta cargando la cadena
    internal static TagMesh Of(string name, TagShape shape, MeshFilter part)
    {
        if (Failed.Contains(name)) return null;
        if (!Known.TryGetValue(name, out var found))
        {
            try
            {
                found = Read(name, shape, part.sharedMesh);
            }
            catch (Exception e)
            {
                Failed.Add(name);
                Plugin.L.LogError($"No se pudo leer el dogtag {name}: se vera con su cadena original y sin moverse. {e}");
                return null;
            }
            Known[name] = found;
        }
        if (found.Own == null)
        {
            Borrow();
            found.Own = _lent;
        }
        return found.Own == null ? null : found;
    }

    // Se pide nada mas abrir el juego, para que este antes que el primer icono
    internal static void Preload()
    {
        if (_lent == null && !_noLender) Borrow();
    }

    private static void Borrow()
    {
        if (_lent != null || _noLender || Time.unscaledTime < _nextLook) return;
        _nextLook = Time.unscaledTime + 0.25f;
        try
        {
            var assets = Singleton<IEasyAssets>.Instance;
            if (assets == null) return;
            if (!_asked)
            {
                _asked = true;
                _askedAt = Time.unscaledTime;
                var token = EasyAssetsExtensions.Retain(assets, LenderKey, null, null);
                _token = token;                  // mientras se guarde, el juego no lo descarga
                _ = EasyAssetsExtensions.LoadBundles(token);
                return;
            }
            if (!EasyAssetsExtensions.IsAssetLoaded(assets, LenderKey))
            {
                if (Time.unscaledTime - _askedAt > 60) throw new Exception("el juego no termina de cargarlo");
                return;
            }
            var model = EasyAssetsExtensions.GetAsset<GameObject>(assets, LenderKey);
            var shape = Tags.Shapes[Lender];
            var part = model == null ? null : Find(model.transform, shape);
            if (part == null) throw new Exception("el modelo no es el esperado");
            var read = Read(Lender, shape, part.sharedMesh);
            read.Own.Material = part.GetComponent<MeshRenderer>().sharedMaterial;
            _lent = read.Own;
        }
        catch (Exception e)
        {
            _noLender = true;
            Plugin.L.LogError($"No se pudo leer la cadena de bolitas: BEAR, USEC y parecidos se veran con la suya y sin moverse. {e}");
        }
    }

    // El juego solo guarda estas mallas en la tarjeta grafica: se copian de ahi una vez
    private static TagMesh Read(string name, TagShape shape, Mesh mesh)
    {
        if (mesh.GetVertexBufferStride(0) != Stride || mesh.GetVertexAttributeFormat(VertexAttribute.Normal) != VertexAttributeFormat.Float16
            || mesh.GetVertexAttributeOffset(VertexAttribute.TexCoord0) != 28 || mesh.indexFormat != IndexFormat.UInt16)
            throw new Exception("formato de malla desconocido");
        var data = Copy(Mesh.GetVertexBufferImpl_Injected(mesh.m_CachedPtr, 0));
        var index = Copy(Mesh.GetIndexBufferImpl_Injected(mesh.m_CachedPtr));
        if (data.Length < shape.Verts * Stride) throw new Exception("copia incompleta");
        var first = (int)mesh.GetIndexStart(0);
        int Corner(int triangle, int k) => BitConverter.ToUInt16(index, (first + triangle * 3 + k) * 2) + (int)mesh.GetBaseVertex(0);

        var plate = new List<int>();
        foreach (var (from, count) in shape.Plate)
            for (var t = from; t < from + count; t++)
                for (var k = 0; k < 3; k++) plate.Add(Corner(t, k));
        var body = Part(data, plate);
        var result = new TagMesh { Shape = shape, Name = name };

        NV lo = new(9), hi = new(-9);
        var turn = new NQ(shape.Turn.x, shape.Turn.y, shape.Turn.z, shape.Turn.w);
        foreach (var p in body.Points)
        {
            var at = NV.Transform(new NV(p.x, p.y, p.z), turn) + new NV(shape.Shift.x, shape.Shift.y, shape.Shift.z);
            lo = NV.Min(lo, at);
            hi = NV.Max(hi, at);
        }
        result.Middle = new NV((lo.X + hi.X) / 2, 0, (lo.Z + hi.Z) / 2);
        result.Half = new NV((hi.X - lo.X) / 2, MathF.Max(-lo.Y, hi.Y), (hi.Z - lo.Z) / 2);
        // Si la copia ha salido mal, los numeros no son los de una chapa
        if (!(result.Half.X < 0.004f && result.Half.Y is > 0.009f and < 0.02f && result.Half.Z is > 0.012f and < 0.03f && hi.Z is < 0 and > -0.008f))
            throw new Exception($"medidas imposibles: {lo} {hi}");
        result.Plate = new Mesh { name = "dogtag " + name, hideFlags = HideFlags.HideAndDontSave };
        Fill(result.Plate, body.Points, body.Normals, body.Tangents, body.Uv, body.Triangles);
        result.Plate.RecalculateBounds();

        if (shape.Bead >= 0)
        {
            var corners = new List<int>();
            for (var t = shape.Bead; t < shape.Bead + BeadTriangles; t++)
                for (var k = 0; k < 3; k++) corners.Add(Corner(t, k));
            var bead = Part(data, corners);
            Vector3 low = new(9, 9, 9), high = -low;
            foreach (var p in bead.Points)
            {
                low = Vector3.Min(low, p);
                high = Vector3.Max(high, p);
            }
            for (var i = 0; i < bead.Points.Length; i++) bead.Points[i] -= (low + high) / 2;
            bead.Radius = (high - low).x / 2;
            if (!(bead.Radius is > 0.0004f and < 0.0015f)) throw new Exception($"bolita imposible: {bead.Radius}");
            result.Own = bead;
        }
        return result;
    }

    // buffer: direccion interna de Unity. No se puede usar GraphicsBuffer: aqui se crea mal y el juego se cierra
    private static unsafe byte[] Copy(IntPtr buffer)
    {
        if (buffer == IntPtr.Zero) throw new Exception("la malla no esta en la tarjeta grafica");
        try
        {
            var size = (long)GraphicsBuffer.get_count_Injected(buffer) * GraphicsBuffer.get_stride_Injected(buffer);
            if (size is <= 0 or > 16 << 20) throw new Exception($"tamano imposible: {size}");
            var data = new byte[size];
            fixed (byte* start = data)
            {
                var span = new ManagedSpanWrapper(start, data.Length);
                GraphicsBuffer.InternalGetData_Injected(buffer, ref span, 0, 0, data.Length, 1);
            }
            return data;
        }
        finally { GraphicsBuffer.DestroyBuffer_Injected(buffer); }
    }

    private static Bead Part(byte[] data, List<int> corners)
    {
        var number = new Dictionary<int, int>();
        var used = new List<int>();
        var triangles = new int[corners.Count];
        for (var i = 0; i < triangles.Length; i++)
        {
            if (!number.TryGetValue(corners[i], out var n))
            {
                number[corners[i]] = n = used.Count;
                used.Add(corners[i]);
            }
            triangles[i] = n;
        }
        var part = new Bead { Points = new Vector3[used.Count], Normals = new Vector3[used.Count], Tangents = new Vector4[used.Count], Uv = new Vector2[used.Count], Triangles = triangles };
        for (var i = 0; i < used.Count; i++)
        {
            var at = used[i] * Stride;
            float F(int o) => BitConverter.ToSingle(data, at + o);
            float H(int o) => (float)BitConverter.ToHalf(data, at + o);
            part.Points[i] = new Vector3(F(0), F(4), F(8));
            part.Normals[i] = new Vector3(H(12), H(14), H(16));
            part.Tangents[i] = new Vector4(H(20), H(22), H(24), H(26));
            part.Uv[i] = new Vector2(F(28), F(32));
        }
        return part;
    }

    internal static void Fill(Mesh mesh, Vector3[] points, Vector3[] normals, Vector4[] tangents, Vector2[] uv, int[] triangles)
    {
        mesh.vertices = points;
        mesh.normals = normals;
        mesh.tangents = tangents;
        mesh.uv = uv;
        mesh.SetTriangles((Il2CppStructArray<int>)triangles, 0);
    }
}

// Un dogtag puesto en la base: ensena solo su chapa, y al lado su cadena, que se redibuja al moverse
internal sealed class DressedTag
{
    internal const string ChainName = "cadena";
    private const float Wire = 0.0002f;
    private static readonly List<DressedTag> All = new();

    internal readonly Transform Model;
    internal readonly TagMesh Mesh;
    internal HangingTags Owner;                  // quien lo mueve ahora
    private bool _shown = true;
    private readonly MeshFilter _part;
    private readonly Mesh _original;
    private readonly MeshRenderer _plate, _chain;
    private readonly LODGroup _lod;
    private readonly bool _lodOn;
    private readonly List<Renderer> _others = new();
    private readonly Quaternion _partTurn;
    private readonly Vector3 _partAt;
    private readonly GameObject _object;
    private readonly Mesh _links;
    private readonly int _beads;
    private readonly Il2CppStructArray<Vector3> _points;

    // Lo que no cambia de una cadena a otra igual
    private sealed record Pattern(Il2CppStructArray<Vector3> Normals, Il2CppStructArray<Vector4> Tangents, Il2CppStructArray<Vector2> Uv, Il2CppStructArray<int> Triangles);
    private static readonly Dictionary<(TagMesh.Bead, int), Pattern> Patterns = new();

    // Modelos recien puestos que aun no tienen su cadena: no se ven
    private static readonly List<(Transform Model, string Name, Renderer[] Parts)> Veiled = new();

    // No si se va a ver con el aspecto del juego
    internal static bool Veil(Transform model, string name)
    {
        if (HangingTags.Broken || TagMesh.Never(name)) return false;
        foreach (var d in All)
            if (d.Model != null && d.Model.Pointer == model.Pointer) return true;
        foreach (var v in Veiled)
            if (v.Model != null && v.Model.Pointer == model.Pointer) return false;
        Renderer[] parts = model.GetComponentsInChildren<Renderer>(true);
        foreach (var part in parts) part.forceRenderingOff = true;
        Veiled.Add((model, name, parts));
        // La primera vez se coloca igual, por si al final no se pudiera
        return false;
    }

    internal static void Unveil(Transform model)
    {
        for (var i = Veiled.Count - 1; i >= 0; i--)
        {
            if (Veiled[i].Model != null && model != null && Veiled[i].Model.Pointer != model.Pointer) continue;
            foreach (var part in Veiled[i].Parts)
                if (part != null) part.forceRenderingOff = false;
            Veiled.RemoveAt(i);
        }
    }

    // Una parte del modelo que no se debe ver nunca: la cadena de siempre
    internal static bool Hides(Renderer renderer)
    {
        foreach (var d in All)
            foreach (var other in d._others)
                if (other != null && other.Pointer == renderer.Pointer) return true;
        return false;
    }

    internal void Show(bool on)
    {
        if (_shown == on) return;
        _shown = on;
        if (_plate != null) _plate.forceRenderingOff = !on;
        if (_chain != null) _chain.forceRenderingOff = !on;
    }

    // El mismo si ya estaba puesto
    internal static DressedTag On(Transform model, string name, int beads)
    {
        foreach (var d in All)
            if (d.Model != null && d.Model.Pointer == model.Pointer && d._beads == beads) return d;
        // Mismo modelo en otro puesto: su cadena tiene otro largo
        for (var i = All.Count - 1; i >= 0; i--)
            if (All[i].Model != null && All[i].Model.Pointer == model.Pointer)
            {
                All[i].Off();
                All.RemoveAt(i);
            }
        if (!Tags.Shapes.TryGetValue(name, out var shape)) return null;
        var part = TagMesh.Find(model, shape);
        var mesh = part == null ? null : TagMesh.Of(name, shape, part);
        if (mesh == null) return null;
        Unveil(model);
        var tag = new DressedTag(model, part, mesh, beads);
        tag.Show(false);
        All.Add(tag);
        return tag;
    }

    private DressedTag(Transform model, MeshFilter part, TagMesh mesh, int beads)
    {
        Model = model;
        Mesh = mesh;
        _part = part;
        _beads = beads;
        _original = part.sharedMesh;
        _plate = part.GetComponent<MeshRenderer>();
        _partTurn = Quaternion.Inverse(model.rotation) * part.transform.rotation;
        _partAt = model.InverseTransformPoint(part.transform.position);

        // Las versiones de lejos llevan la cadena vieja pegada
        _lod = model.GetComponentInChildren<LODGroup>(true);
        foreach (var renderer in model.GetComponentsInChildren<Renderer>(true))
            if (renderer.Pointer != _plate.Pointer)
            {
                _others.Add(renderer);
                renderer.forceRenderingOff = true;
            }
        if (_lod != null)
        {
            _lodOn = _lod.enabled;
            _lod.enabled = false;
        }
        part.sharedMesh = mesh.Plate;

        var bead = mesh.Own;
        int each = bead.Points.Length, step = each + 6, count = step * beads;
        if (!Patterns.TryGetValue((bead, beads), out var pattern)) Patterns[(bead, beads)] = pattern = Weave(bead, beads);
        _points = new Il2CppStructArray<Vector3>(count);
        _links = new Mesh { name = "cadena de dogtag", hideFlags = HideFlags.HideAndDontSave };
        _links.MarkDynamic();
        _links.vertices = _points;
        _links.normals = pattern.Normals;
        _links.tangents = pattern.Tangents;
        _links.uv = pattern.Uv;
        _links.SetTriangles(pattern.Triangles, 0);
        _links.bounds = new Bounds(new Vector3(Holder.HoleAt.X, 0, 0), Vector3.one * 0.2f);

        _object = new GameObject(ChainName) { layer = part.gameObject.layer };
        _object.transform.SetParent(model, false);
        _object.AddComponent<MeshFilter>().sharedMesh = _links;
        _chain = _object.AddComponent<MeshRenderer>();
        _chain.sharedMaterial = bead.Material != null ? bead.Material : _plate.sharedMaterial;
        _chain.shadowCastingMode = _plate.shadowCastingMode;
        _chain.receiveShadows = _plate.receiveShadows;
        _chain.lightProbeUsage = _plate.lightProbeUsage;
        _chain.reflectionProbeUsage = _plate.reflectionProbeUsage;
    }

    private static Pattern Weave(TagMesh.Bead bead, int beads)
    {
        int each = bead.Points.Length, step = each + 6, count = step * beads;
        var normals = new Vector3[count];
        var tangents = new Vector4[count];
        var uv = new Vector2[count];
        var triangles = new int[beads * (bead.Triangles.Length + 18)];
        var n = 0;
        for (var b = 0; b < beads; b++)
        {
            for (var i = 0; i < each; i++)
            {
                normals[b * step + i] = bead.Normals[i];
                tangents[b * step + i] = bead.Tangents[i];
                uv[b * step + i] = bead.Uv[i];
            }
            foreach (var t in bead.Triangles) triangles[n++] = b * step + t;
            // El alambre hasta la siguiente: un prisma de tres caras
            for (var i = 0; i < 6; i++)
            {
                var a = Mathf.PI * 2 / 3 * (i % 3);
                normals[b * step + each + i] = new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0);
                tangents[b * step + each + i] = new Vector4(0, 0, 1, 1);
                uv[b * step + each + i] = bead.Uv[0];
            }
            for (var i = 0; i < 3; i++)
            {
                int p = b * step + each + i, q = b * step + each + (i + 1) % 3;
                foreach (var t in new[] { p, q, p + 3, q, q + 3, p + 3 }) triangles[n++] = t;
            }
        }
        return new Pattern(normals, tangents, uv, triangles);
    }

    // at y turn: centro y giro de la chapa; beads: bolitas. Todo desde la argolla, en los ejes del punto del que cuelga
    internal void Pose(NV at, NQ turn, NV[] beads, float size, bool redraw)
    {
        if (Model == null) return;
        // La fisica mira hacia +X y aqui fuera es -X: media vuelta
        var spin = NQ.Normalize(turn * new NQ(0, 0, -1, 0));
        var shape = Mesh.Shape;
        var where = at / size + NV.Transform(new NV(shape.Shift.x, shape.Shift.y, shape.Shift.z) - Mesh.Middle, spin) + Holder.HoleAt;
        var root = new Quaternion(spin.X, spin.Y, spin.Z, spin.W) * shape.Turn * Quaternion.Inverse(_partTurn);
        Model.localRotation = root;
        Model.localPosition = new Vector3(where.X, where.Y, where.Z) - root * _partAt;
        // La cadena no gira con la chapa: se queda en los ejes del punto del que cuelga
        var back = Quaternion.Inverse(root);
        _object.transform.localRotation = back;
        _object.transform.localPosition = back * -Model.localPosition;
        if (_chain.enabled != _plate.enabled) _chain.enabled = _plate.enabled;
        if (redraw) Draw(beads, size);
    }

    // Todo con System.Numerics: cada suma de vectores de Unity es una llamada al motor, y aqui hay miles por fotograma
    private void Draw(NV[] beads, float size)
    {
        var bead = Mesh.Own;
        var shape = MemoryMarshal.Cast<Vector3, NV>(bead.Points.AsSpan());
        var points = MemoryMarshal.Cast<Vector3, NV>(_points.AsSpan());
        var n = 0;
        for (var b = 0; b < _beads; b++)
        {
            NV here = Holder.HoleAt + beads[b] / size, next = Holder.HoleAt + beads[(b + 1) % _beads] / size, way = next - here;
            foreach (var point in shape) points[n++] = here + point;
            var u = Sideways(way, MathF.Abs(way.X) < 0.8f * way.Length() ? NV.UnitX : NV.UnitY);
            var v = Sideways(way, u);
            for (var i = 0; i < 6; i++) points[n++] = (i < 3 ? here : next) + u * Cos[i % 3] + v * Sin[i % 3];
        }
        _links.vertices = _points;
    }
    private static readonly float[] Cos = { 1, -0.5f, -0.5f }, Sin = { 0, 0.8660254f, -0.8660254f };

    private static NV Sideways(NV way, NV other)
    {
        var side = NV.Cross(way, other);
        var l = side.Length();
        return l > 1e-12f ? side * (Wire / l) : NV.Zero;
    }

    // El juego reutiliza los modelos: en cuanto uno sale de la base, vuelve a ser como era
    internal static void Sweep()
    {
        for (var i = All.Count - 1; i >= 0; i--)
        {
            var parent = All[i].Model == null ? null : All[i].Model.parent;
            if (parent != null && Tags.IndexOf(parent.name) >= 0) continue;
            All[i].Off();
            All.RemoveAt(i);
        }
        for (var i = Veiled.Count - 1; i >= 0; i--)
        {
            var (model, name, parts) = Veiled[i];
            var parent = model == null ? null : model.parent;
            if (parent != null && Tags.IndexOf(parent.name) >= 0 && !TagMesh.Never(name)) continue;
            foreach (var part in parts)
                if (part != null) part.forceRenderingOff = false;
            Veiled.RemoveAt(i);
        }
    }

    // Todo como en el juego
    internal static void OffAll()
    {
        foreach (var d in All) d.Off();
        All.Clear();
        foreach (var v in Veiled)
            foreach (var part in v.Parts)
                if (part != null) part.forceRenderingOff = false;
        Veiled.Clear();
    }

    private void Off()
    {
        if (_object != null) UnityEngine.Object.Destroy(_object);
        if (_links != null) UnityEngine.Object.Destroy(_links);
        if (_part != null) _part.sharedMesh = _original;
        if (_plate != null) _plate.forceRenderingOff = false;
        foreach (var renderer in _others)
            if (renderer != null) renderer.forceRenderingOff = false;
        if (_lod != null) _lod.enabled = _lodOn;
    }
}

// Los dogtags de una base, como un solo conjunto que se balancea. Colgarlos y esperar a que se paren cuesta casi una
// decima de segundo: se hace siempre en otro hilo, y mientras tanto siguen los que ya habia
internal sealed class HangingTags : Hanging
{
    // Bolitas de cada cadena: la de atras cuelga mas, para que se vean las tres
    private static readonly int[] Beads = { 36, 32, 28 };
    private const float Gap = 0.00207f;

    private readonly DressedTag[] _tags = new DressedTag[Beads.Length];
    private DressedTag[] _nextTags;
    private Bunch _bunch, _next;
    private Task _task;
    private bool _again;                         // ha cambiado lo que cuelga
    private bool _rescue;                        // las mismas, por si se habian quedado mal
    private bool _drew;
    private Task<Rest3> _rest;                   // sin arma o en una foto: solo la postura
    private string _restKey, _posed;
    private int _tries;

    internal static bool Broken;
    private static int _fails;

    internal static void Failed()
    {
        if (++_fails < 5) return;
        Broken = true;
        DressedTag.OffAll();
        Plugin.L.LogWarning("Dogtags sin movimiento por errores repetidos");
    }

    // .NET empieza usando una version lenta de cada funcion y la mejora tras muchas llamadas. Sin esto, el primer charm
    // de la partida tardaba cuatro veces mas: se hacen unos calculos de mentira al abrir el juego, en otro hilo
    internal static void Warm() => Task.Factory.StartNew(() =>
    {
        try
        {
            var random = new System.Random(1);
            var gun = new NV[60000];
            for (var i = 0; i < gun.Length; i++) gun[i] = new NV(0.004f + 0.04f * random.NextSingle(), i % 3 * 0.002f + i / 3 * 2e-5f - 0.2f, 0.08f * random.NextSingle() - 0.06f);
            var joints = new NV[8];
            for (var i = 0; i < joints.Length; i++) joints[i] = new NV(-0.007f, 0, -0.0035f - i * 0.0045f);
            var tags = new Bunch.Tag[Beads.Length];
            for (var i = 0; i < tags.Length; i++) tags[i] = new Bunch.Tag { Half = new NV(0.0004f, 0.0114f, 0.02f), Hole = 0.015f, Beads = Beads[i], On = true };
            for (var round = 0; round < 10; round++)
            {
                var wall = new Placed { Shape = Baker.Bake(new[] { gun }, new NV(0, 0, -0.03f), 0.1f, 0.0014f), Rotation = NQ.Identity, Scale = 1 };
                var chain = new Chain(joints, joints[^1] - new NV(0, 0, 0.012f), new NV(0.002f, 0.009f, 0.011f), 0.00114f, NQ.Identity, 1) { Offset = joints[0] };
                chain.Obstacles.Add(wall);
                chain.Settle(NQ.Identity);
                var bunch = new Bunch(tags, Gap, 0.00075f, 1);
                bunch.Obstacles.Add(wall);
                bunch.Begin(NV.Zero, NQ.Identity);
                System.Threading.Thread.Sleep(300);
            }
        }
        catch (Exception e) { Plugin.L.LogWarning("Sin calentar: " + e.Message); }
    }, TaskCreationOptions.LongRunning);

    internal static HangingTags Create(Transform bone)
    {
        if (Broken) return null;
        var h = new HangingTags { Bone = bone, _weapon = Frame(bone), _patient = true, _drawn = Array.Empty<Renderer>() };
        return h.Sync() ? h : null;
    }

    internal override bool Holds(Transform charm) => Tags.Any(Bone);

    internal override bool OnWeapon => _weapon == null ? Frame(Bone) == null : base.OnWeapon;

    // Iguala lo que se mueve a lo que hay puesto. Dice si hay algo
    private bool Sync()
    {
        var any = false;
        for (var i = 0; i < _tags.Length; i++)
        {
            var model = Tags.ModelAt(Bone, i, out var name);
            var old = _tags[i];
            if (old != null && (model == null || old.Model == null || old.Model.Pointer != model.Pointer))
            {
                // Las demas siguen colgando
                _tags[i] = null;
                _bunch?.Put(i, false);
            }
            if (model != null && _tags[i] == null && Tags.Shapes.TryGetValue(name, out var shape) && DressedTag.On(model, name, Count(i, shape)) is { } tag)
            {
                _tags[i] = tag;
                _again = true;
            }
            if (_tags[i] == null) continue;
            _tags[i].Owner = this;
            any = true;
        }
        return any;
    }

    // Las de dos agujeros gastan parte de la cadena en cruzar de uno a otro
    private static int Count(int slot, TagShape shape)
    {
        var across = (int)MathF.Round(shape.Span / Gap) * 2;
        return Beads[slot] + across - (shape.Span > 0.01f ? 10 : 0);
    }

    internal override void Update(float dt)
    {
        if (!Sync()) return;
        if (_weapon != null && Plugin.Swing.Value)
        {
            if (_posed != null)
            {
                _posed = _restKey = null;
                _chain = _bunch = null;
            }
            base.Update(dt);
            return;
        }
        Pose(false);
    }

    internal override void Prepare()
    {
        if (_weapon != null) base.Prepare();
    }

    protected override void Build()
    {
        _size = Size();
        _chain = _bunch = Make();
        _again = true;
        _look = 0;
    }

    private Bunch Make()
    {
        var tags = new Bunch.Tag[_tags.Length];
        var radius = 0.00075f;
        for (var i = 0; i < tags.Length; i++)
        {
            if (_tags[i] is not { } tag)
            {
                tags[i] = new Bunch.Tag { Half = new NV(0.0004f, 0.0114f, 0.02f), Hole = 0.015f, Beads = Beads[i] };
                continue;
            }
            var mesh = tag.Mesh;
            radius = mesh.Own.Radius;
            tags[i] = new Bunch.Tag { Half = mesh.Half, Hole = mesh.Shape.Hole - mesh.Middle.Z, Span = mesh.Shape.Span, Beads = Count(i, mesh.Shape), On = true };
        }
        return new Bunch(tags, Gap, radius, _size) { Front = -NV.UnitX, Offset = _weapon == null ? NV.Zero : Local(HomeAt) };
    }

    protected override Vector3 HomeAt => Bone.TransformPoint(Home);

    protected override void Tune() { }

    protected override void Move(NV anchor, NQ turn, float dt)
    {
        if (_task is { IsCompleted: true }) Swap(anchor, turn);
        if (_task == null && (_again || _bunch.Stale || !_bunch.Ready)) Launch(anchor, turn);
        if (!_bunch.Ready)
        {
            Draw(!_hidden);
            return;
        }
        var slept = _bunch.Asleep && _drew;
        _bunch.Update(anchor, turn, dt);
        var redraw = !slept || !_bunch.Asleep;
        for (var i = 0; i < _tags.Length; i++)
            if (_tags[i] != null && _bunch.Has(i)) _tags[i].Pose(_bunch.TagAt[i], _bunch.TagTurn[i], _bunch.BeadAt[i], _size, redraw);
        _drew = true;
        Draw(!_hidden);
    }

    // El que calcula el otro hilo es nuevo y nadie mas lo toca hasta que termina
    private void Launch(NV anchor, NQ turn)
    {
        var next = Make();
        next.Gravity = _bunch.Gravity;
        next.Damping = _bunch.Damping;
        next.Inertia = _bunch.Inertia;
        next.Offset = _bunch.Offset;
        next.Obstacles.AddRange(_bunch.Obstacles);
        next.Hands = (Finger[])_bunch.Hands.Clone();
        _nextTags = (DressedTag[])_tags.Clone();
        _rescue = !_again && _bunch.Ready;
        _again = _bunch.Stale = false;
        _next = next;
        _task = Task.Run(() => next.Begin(anchor, turn));
        Foresee();
    }

    private void Swap(NV anchor, NQ turn)
    {
        var task = _task;
        _task = null;
        if (task.IsFaulted) throw task.Exception;
        // Entretanto el arma se ha movido algo, o han quitado alguna
        _next.Carry(anchor, turn);
        for (var i = 0; i < _tags.Length; i++)
        {
            if (_tags[i] == _nextTags[i]) continue;
            _next.Put(i, false);
            _again |= _tags[i] != null;
        }
        // Ya estaban donde caerian: se dejan como estan
        if (_rescue && !_again && _bunch.Ready && _bunch.Same(_next))
        {
            _next = null;
            return;
        }
        _next.Hands = _bunch.Hands;
        _next.Follow(_bunch);
        _chain = _bunch = _next;
        _next = null;
        _drew = false;
    }

    // Solo se ven las que ya cuelgan
    protected override void Draw(bool visible)
    {
        _hidden = !visible;
        for (var i = 0; i < _tags.Length; i++)
            if (_tags[i] is { } tag && tag.Owner == this) tag.Show(visible && (_posed != null || _bunch != null && _bunch.Ready && _bunch.Has(i)));
    }

    // Una postura quieta ya calculada
    private sealed record Rest3(NV[] At, NQ[] Turn, NV[][] Links);

    private static readonly Dictionary<string, Task<Rest3>> Known = new();
    private static readonly List<HangingTags> Waiting = new();

    // Copia para un icono. now: el juego va a hacer la foto; si no, se deja encargada
    internal static void ForPhoto(Transform bone, bool now)
    {
        Tags.Look();
        if (Broken) return;
        Waiting.RemoveAll(w => w.Bone == null || w.Bone.Pointer == bone.Pointer);
        var h = Create(bone) ?? new HangingTags { Bone = bone, _weapon = Frame(bone), _drawn = Array.Empty<Renderer>() };
        var done = h.Sync() && h.Pose(now);
        if (!now)
        {
            if (!done) Waiting.Add(h);
            return;
        }
        // Mejor con el aspecto del juego que un icono sin dogtag
        for (var i = 0; i < Beads.Length; i++)
            if (h._tags[i] == null && Tags.ModelAt(bone, i, out _) is { } model) DressedTag.Unveil(model);
    }

    // Lo que quedo encargado y no ha llegado a tener foto
    internal static void Late()
    {
        TagMesh.Preload();
        for (var i = Waiting.Count - 1; i >= 0; i--)
            if (Waiting[i].Bone == null || !Tags.Any(Waiting[i].Bone) || Waiting[i].Sync() && Waiting[i].Pose(false)) Waiting.RemoveAt(i);
    }

    private string Posture(NQ mount, string body)
    {
        var key = $"{_size:F3} {mount.X:F3} {mount.Y:F3} {mount.Z:F3} {mount.W:F3} {_body?.Redone} {body}";
        foreach (var tag in _tags) key += "|" + (tag == null ? "" : tag.Mesh.Name);
        return key;
    }

    // mount: giro del soporte en el arma
    private static Task<Rest3> Hung(string key, NQ mount, Func<Bunch> make)
    {
        if (Known.TryGetValue(key, out var rest) && !rest.IsFaulted) return rest;
        if (Known.Count > 60) Known.Clear();
        var bunch = make();
        var level = NQ.Normalize(NQ.CreateFromAxisAngle(NV.UnitX, -MathF.PI / 2) * mount);
        return Known[key] = Task.Run(() =>
        {
            bunch.Begin(NV.Zero, level);
            return new Rest3(bunch.TagAt, bunch.TagTurn, bunch.BeadAt);
        });
    }

    // El juego va a querer un icono nuevo del arma: su postura se adelanta ya
    private void Foresee()
    {
        if (_body == null || Guest) return;
        var mount = NQ.Normalize(N(Quaternion.Inverse(_weapon.rotation) * Bone.rotation));
        Hung(Posture(mount, Key(N(_weapon.InverseTransformPoint(Bone.position)), _bunch.Reach)), mount, () =>
        {
            var bunch = Make();
            bunch.Obstacles.AddRange(_bunch.Obstacles);
            return bunch;
        });
    }

    // Los deja colgando y quietos, sin moverse despues. Dice si ya esta hecho
    private bool Pose(bool now)
    {
        if (!now && !_again && _posed != null && Time.frameCount % 30 != 0) return true;
        _size = _weapon == null ? 1 : Size();
        var mount = _weapon == null ? NQ.Identity : NQ.Normalize(N(Quaternion.Inverse(_weapon.rotation) * Bone.rotation));
        var body = "";
        if (_weapon != null && Plugin.Collide.Value)
        {
            var center = N(_weapon.InverseTransformPoint(Bone.position));
            var reach = 0.092f * _size;
            body = Key(center, reach);
            _body = now ? Bodies.Now(body, _weapon, center, reach, true) : Bodies.Find(body);
            // Con la forma del arma aun sin calcular no merece la pena adelantar nada
            if (_body == null && !now && _posed == null && Plugin.IsPhoto(Bone) && _tries++ < 60) return false;
            _magazine = _body?.Magazine == null ? null : Bodies.Magazine(_weapon);
            if (_body == null) body = "-";
        }
        var key = Posture(mount, body);
        if (_posed == key) return true;
        if (_restKey != key)
        {
            _restKey = key;
            _rest = Hung(key, mount, () =>
            {
                var bunch = Make();
                _chain = bunch;
                if (_weapon != null) Obstacles();
                _chain = _bunch = null;
                return bunch;
            });
        }
        if (!now && !_rest.IsCompleted) return false;
        var rest = _rest.GetAwaiter().GetResult();
        _posed = key;
        _again = false;
        for (var i = 0; i < _tags.Length; i++) _tags[i]?.Pose(rest.At[i], rest.Turn[i], rest.Links[i], _size, true);
        Draw(true);
        return true;
    }

    private string Key(NV center, float reach)
    {
        var (outline, magazine) = Plugin.Outline(Bone, _weapon);
        return Bodies.Key(outline, center, reach) + " " + magazine;
    }

    // En pausa se quedan como estaban
    protected override void Rest() { }
}
