using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using NQ = System.Numerics.Quaternion;
using NV = System.Numerics.Vector3;

namespace WeaponCharms.Client;

// La forma del arma alrededor de un soporte, en las coordenadas del arma.
// El cargador va aparte porque se mueve al recargar.
internal sealed class Body
{
    internal Shape Fixed, Magazine;
    internal Pose MagazineAt;            // donde estaba el cargador al calcularla
    internal Around Around;              // que habia cerca al calcularla
    internal int Redone;
}

// Piezas cercanas a un soporte en un momento dado
internal struct Around
{
    internal int Count;
    internal bool Seen;                  // el juego dibujaba el arma
    internal string Stock;               // hacia donde apunta la culata: puede estar plegada
}

// Calcula esas formas: lee las piezas una por fotograma y hace las cuentas en otro hilo
internal static class Bodies
{
    private const int Most = 40, MostGuests = 24;
    private const float Margin = 0.012f;
    private const string MagazineSlot = "mod_magazine";
    private static readonly Dictionary<string, Body> Ready = new();
    // Las de los PMC se olvidan aparte: por muchos que haya, no echan a las del jugador
    private static readonly List<string> Order = new(), Guests = new();
    private static readonly HashSet<string> Failed = new();
    private static int _logs, _photos;

    // El trabajo en marcha: uno cada vez
    private static string _key;
    private static Scan _scan;
    private static Task<Body> _task;
    private static NV _center;
    private static float _half;
    private static float _began;
    private static Around _around;
    private static bool _guest;

    // Depende del arma y del sitio del soporte, no de lo que se este viendo: guardada, en la mano
    // o recargando es la misma, y la forma ya calculada sigue valiendo
    internal static string Key(string gun, NV center, float reach) =>
        $"{(int)MathF.Round(center.X * 1000)} {(int)MathF.Round(center.Y * 1000)} {(int)MathF.Round(center.Z * 1000)} {(int)MathF.Round(reach * 1000)} {gun}";

    private static Around Look(Transform frame, NV center, float reach)
    {
        var around = new Around { Stock = "" };
        foreach (var (filter, path, _) in Scan.Pieces(frame, out around.Seen))
        {
            if (!IsMagazine(path) && !IsNear(filter, frame, center, reach + Margin)) continue;
            around.Count++;
            if (!path.Contains("stock", StringComparison.OrdinalIgnoreCase)) continue;
            var way = frame.InverseTransformDirection(filter.transform.up) * 2;
            around.Stock += $"{Mathf.RoundToInt(way.x)}{Mathf.RoundToInt(way.y)}{Mathf.RoundToInt(way.z)} ";
        }
        return around;
    }

    // Se calculo con el arma oculta o a medio montar, y ahora se ve mejor?
    internal static bool Worse(Body body, Transform frame, NV center, float reach)
    {
        if (body.Redone >= 4) return false;
        var now = Look(frame, center, reach);
        if (!Sketchy(body.Around, now))
        {
            body.Around.Seen |= now.Seen && now.Count == body.Around.Count;
            return false;
        }
        return true;
    }

    internal static bool Sketchy(Around old, Around now) =>
        now.Seen && (now.Count > old.Count || now.Count == old.Count && now.Stock != old.Stock || !old.Seen && now.Count < old.Count);

    internal static Body Find(string key) => Ready.TryGetValue(key, out var body) ? body : null;

    // Devuelve la forma si ya esta lista; si no, la encarga
    internal static Body Get(string key, Transform frame, NV center, float reach, bool again = false, bool guest = false)
    {
        if (Ready.TryGetValue(key, out var body) && !again) return body;
        if (_key != null || Scan.Broken || Failed.Contains(key)) return null;
        _key = key;
        _guest = guest;
        _center = center;
        _half = reach + Margin;
        _around = Look(frame, center, reach);
        _began = Time.realtimeSinceStartup;
        _scan = new Scan(frame, (filter, path) => IsMagazine(path) || IsNear(filter, frame, center, reach + Margin)) { Gentle = guest };
        return null;
    }

    // Una vez por fotograma
    internal static void Step()
    {
        if (_key == null) return;
        if (_task == null)
        {
            // El arma desaparecio a medias: lo leido no vale
            if (!_scan.Alive || Scan.Broken)
            {
                Clear();
                return;
            }
            _scan.Step();
            if (!_scan.Done) return;
            _task = Bake(_scan, _center, _half);
            return;
        }
        if (!_task.IsCompleted) return;
        if (_task.IsFaulted)
        {
            Failed.Add(_key);
            Plugin.L.LogError(_task.Exception);
        }
        else
        {
            Keep(_key, _task.Result, _around, _guest);
            if (_logs++ < 40) Plugin.L.LogInfo($"Colision lista: {_scan.Surface.Parts.Count} piezas cercanas, a la vista {_around.Seen}, vez {_task.Result.Redone + 1}, cargador {_task.Result.Magazine != null}, {(Time.realtimeSinceStartup - _began) * 1000:F0} ms");
        }
        Clear();
    }

    // Lee del juego lo que haga falta y deja las cuentas en otro hilo
    private static Task<Body> Bake(Scan scan, NV center, float half)
    {
        var magazine = Magazine(scan.Frame);
        var at = magazine == null ? default : Where(magazine, scan.Frame);
        var parts = scan.Surface.Parts;
        var still = parts.Where(p => magazine == null || !IsMagazine(p.Name)).Select(p => p.Points).ToArray();
        var moving = parts.Where(p => magazine != null && IsMagazine(p.Name)).Select(p => p.Points).ToArray();
        var cell = MathF.Max(0.001f, half / 70);
        var body = Task.Run(() => Baker.Bake(still, center, half, cell));
        var clip = moving.Length == 0 ? Task.FromResult<Shape>(null) : Task.Run(() => Baker.Bake(moving, center, half, cell));
        return Task.WhenAll(body, clip).ContinueWith(both => new Body { Fixed = both.Result[0], Magazine = both.Result[1], MagazineAt = at });
    }

    private static void Keep(string key, Body body, Around around, bool guest = false)
    {
        body.Around = around;
        if (Ready.TryGetValue(key, out var old)) body.Redone = old.Redone + 1;
        else (guest ? Guests : Order).Add(key);
        Ready[key] = body;
        Trim(Order, Most);
        Trim(Guests, MostGuests);
    }

    private static void Trim(List<string> keys, int most)
    {
        if (keys.Count <= most) return;
        Ready.Remove(keys[0]);
        keys.RemoveAt(0);
    }

    // Era de un PMC y ahora la usa el jugador
    internal static void Own(string key)
    {
        if (!Guests.Remove(key)) return;
        Order.Add(key);
        Trim(Order, Most);
    }

    // Para la foto del icono, o cuando el llavero va a aparecer, no se puede dejar para luego: se calcula ya
    internal static Body Now(string key, Transform frame, NV center, float reach, bool photo)
    {
        // En la foto no hay segunda oportunidad: si la que hay se hizo con el arma oculta, se repite
        if (Ready.TryGetValue(key, out var body) && !(photo && Worse(body, frame, center, reach))) return body;
        var old = body;
        if (Failed.Contains(key)) return old;
        var around = Look(frame, center, reach);
        var began = Time.realtimeSinceStartup;
        try
        {
            if (key == _key && _task != null && !photo) (body, around) = (_task.Result, _around);
            else
            {
                var scan = new Scan(frame, (filter, path) => IsMagazine(path) || IsNear(filter, frame, center, reach + Margin));
                if (!scan.Finish()) return old;
                body = Bake(scan, center, reach + Margin).Result;
            }
        }
        catch (Exception e)
        {
            // No se vuelve a intentar: el llavero se ve igual, pero sin colision
            Failed.Add(key);
            Plugin.L.LogError(e);
            return old;
        }
        Keep(key, body, around);
        if (_photos++ < 40) Plugin.L.LogInfo($"Forma del arma calculada de una vez{(photo ? " para un icono" : "")}: {around.Count} piezas cercanas, a la vista {around.Seen}, vez {body.Redone + 1}, en {(Time.realtimeSinceStartup - began) * 1000:F0} ms");
        return body;
    }

    private static void Clear()
    {
        _key = null;
        _scan = null;
        _task = null;
    }

    internal static Transform Magazine(Transform frame)
    {
        foreach (var (filter, path, _) in Scan.Pieces(frame))
        {
            if (!IsMagazine(path)) continue;
            for (var t = filter.transform; t != null && t != frame; t = t.parent)
                if (t.name.StartsWith(MagazineSlot)) return t;
        }
        return null;
    }

    internal static Pose Where(Transform part, Transform frame)
    {
        var at = frame.InverseTransformPoint(part.position);
        var turn = Quaternion.Inverse(frame.rotation) * part.rotation;
        return new Pose { Position = new NV(at.x, at.y, at.z), Rotation = new NQ(turn.x, turn.y, turn.z, turn.w) };
    }

    private static bool IsMagazine(string path) => path.StartsWith(MagazineSlot) || path.Contains("/" + MagazineSlot);

    private static bool IsNear(MeshFilter filter, Transform frame, NV center, float half)
    {
        var box = filter.sharedMesh.bounds;
        var from = filter.transform;
        Vector3 lo = new(9, 9, 9), hi = -lo;
        for (var i = 0; i < 8; i++)
        {
            var corner = box.center + Vector3.Scale(box.extents, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2 - 1));
            var p = frame.InverseTransformPoint(from.TransformPoint(corner));
            lo = Vector3.Min(lo, p);
            hi = Vector3.Max(hi, p);
        }
        return lo.x < center.X + half && hi.x > center.X - half && lo.y < center.Y + half && hi.y > center.Y - half && lo.z < center.Z + half && hi.z > center.Z - half;
    }
}
