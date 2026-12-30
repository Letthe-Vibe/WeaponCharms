using System;
using System.Collections.Generic;
using System.Numerics;

namespace WeaponCharms.Client;

// Donde y como va pegado el soporte, en las coordenadas del arma
public struct Pose
{
    public Vector3 Position;
    public Quaternion Rotation;

    // El movimiento que lleva una pieza de un sitio a otro
    public static Pose Moved(Pose from, Pose to)
    {
        var turn = Quaternion.Normalize(to.Rotation * Quaternion.Conjugate(from.Rotation));
        return new Pose { Position = to.Position - Vector3.Transform(from.Position, turn), Rotation = turn };
    }
}

public enum Fit { Good, Moving, Edge, Uneven }

public struct Spot
{
    public Fit Fit;
    public Pose Pose;
    public Vector3 Normal;
    public float Relief;            // desnivel bajo el soporte, en metros
    public string Path;             // pieza del modelo que lo sujeta
}

// La superficie de un arma, triangulo a triangulo, y la busqueda de sitios planos.
// Sin nada de Unity, para poder probarla fuera del juego.
public sealed class Surface
{
    public sealed class Part
    {
        public string Name;
        public bool Moving, Body;       // Body: del arma misma, no de un accesorio
        public Vector3[] Points;        // tres por triangulo
        public Vector3 Low, High;
    }

    // El soporte del modelo, a tamano 1: largo y alto de la cara que se pega
    public const float HalfLong = 0.00377f, HalfTall = 0.00357f;
    public const float MaxRelief = 0.0005f;
    // Hueco libre que necesita por encima: la argolla sobresale 7,2 mm, pero solo en el centro
    private const float Clear = 0.005f, RingClear = 0.0076f, RingHalf = 0.0012f;
    private const int Across = 11, Along = 17;
    private const float Level = 0.9f;

    public readonly List<Part> Parts = new();
    private readonly List<(Vector3 A, Vector3 B, Vector3 C, bool Moving)> _near = new();

    // Comienzos de palabra que delatan una pieza movil en el arma y en los nombres de sus ranuras
    private static readonly string[] Movers = { "bolt", "slide", "trigger", "magazine", "charge", "charging", "hammer", "selector", "safety", "release", "catch", "dustcover", "lever", "cylinder", "crane", "bipod", "belt", "shell", "patron" };
    // Dentro de un accesorio casi nada se mueve: solo esto
    private static readonly string[] LooseBits = { "trigger", "selector", "safety", "dustcover", "bolt", "charge", "charging", "charghing", "slide", "magazine", "bipod", "patron", "shell" };
    private static readonly char[] Breaks = { '_', ' ', '.', '-', '(', ')' };

    // Por los nombres de aquello de lo que cuelga, desde el arma. folds: la culata de esta arma se pliega.
    // Se compara por palabras: "cantilever" no es "lever", y muchas armas llaman "stock" a un cuerpo fijo
    public static bool IsMoving(string path, bool folds)
    {
        var inside = false;
        foreach (var name in path.Split('/'))
        {
            var slot = name.StartsWith("mod_");
            inside |= slot;
            foreach (var word in name.ToLowerInvariant().Split(Breaks))
            {
                if (word == "mag" || folds && word.StartsWith("stock")) return true;
                foreach (var mover in inside && !slot && !name.StartsWith("weapon_") ? LooseBits : Movers)
                    if (word.StartsWith(mover)) return true;
            }
        }
        return false;
    }

    // Versiones de lejos del mismo modelo
    public static bool IsFar(string name) =>
        name.Contains("LOD1", StringComparison.OrdinalIgnoreCase) || name.Contains("LOD2", StringComparison.OrdinalIgnoreCase) || name.Contains("LOD3", StringComparison.OrdinalIgnoreCase)
        || name.Contains("shadow", StringComparison.OrdinalIgnoreCase);

    public Part Add(string name, Vector3[] points, bool moving, bool body)
    {
        var part = new Part { Name = name, Points = points, Moving = moving, Body = body, Low = new Vector3(float.MaxValue), High = new Vector3(float.MinValue) };
        foreach (var p in points)
        {
            part.Low = Vector3.Min(part.Low, p);
            part.High = Vector3.Max(part.High, p);
        }
        Parts.Add(part);
        return part;
    }

    // Primer punto del arma que toca una linea
    public bool Pick(Vector3 from, Vector3 dir, out Vector3 at, out Vector3 normal, out Part hit)
    {
        var best = float.MaxValue;
        at = normal = default;
        hit = null;
        foreach (var part in Parts)
        {
            if (!Crosses(part, from, dir, best)) continue;
            var p = part.Points;
            for (var i = 0; i + 2 < p.Length; i += 3)
            {
                if (!Hit(from, dir, p[i], p[i + 1], p[i + 2], out var t) || t >= best) continue;
                best = t;
                hit = part;
                normal = Vector3.Cross(p[i + 1] - p[i], p[i + 2] - p[i]);
            }
        }
        if (hit == null) return false;
        at = from + dir * best;
        normal = Vector3.Normalize(normal);
        if (Vector3.Dot(normal, dir) > 0) normal = -normal;
        return true;
    }

    // Prueba el soporte en un punto: lo apoya sobre la superficie y mira si toda la cara queda bien pegada
    public Spot Test(Vector3 at, Vector3 normal, float twist, float size)
    {
        var halfLong = HalfLong * size;
        var halfTall = HalfTall * size;
        Gather(at, MathF.Sqrt(halfLong * halfLong + halfTall * halfTall) + RingClear);

        var spot = new Spot { Fit = Fit.Edge, Normal = normal, Pose = Stand(at, normal, twist) };
        // Dos pasadas: la primera corrige la inclinacion, la segunda mide con ella ya corregida
        for (var pass = 0; pass < 2; pass++)
        {
            var x = Vector3.Transform(Vector3.UnitX, spot.Pose.Rotation);
            var y = Vector3.Transform(Vector3.UnitY, spot.Pose.Rotation);
            var z = Vector3.Transform(Vector3.UnitZ, spot.Pose.Rotation);
            // Desnivel = a*u + b*v + c, por minimos cuadrados; la rejilla es simetrica y se resuelve directo
            float suu = 0, svv = 0, sud = 0, svd = 0, sd = 0;
            var depth = new float[Across * Along];
            var moving = false;
            var n = 0;
            for (var i = 0; i < Along; i++)
            for (var j = 0; j < Across; j++)
            {
                var u = halfLong * (2f * i / (Along - 1) - 1);
                var v = halfTall * (2f * j / (Across - 1) - 1);
                var free = MathF.Abs(u) < RingHalf * size ? RingClear : Clear;
                if (!Down(spot.Pose.Position + y * u + z * v - x * free, x, free + Clear, out var d, out var slides)) return spot;
                moving |= slides;
                d = free - d;                       // positivo = sobresale
                depth[n++] = d;
                suu += u * u; svv += v * v; sud += u * d; svd += v * d; sd += d;
            }
            float a = sud / suu, b = svd / svv, c = sd / n;
            float top = float.MinValue, low = float.MaxValue;
            n = 0;
            for (var i = 0; i < Along; i++)
            for (var j = 0; j < Across; j++)
            {
                var u = halfLong * (2f * i / (Along - 1) - 1);
                var v = halfTall * (2f * j / (Across - 1) - 1);
                var rest = depth[n++] - a * u - b * v - c;
                top = MathF.Max(top, rest);
                low = MathF.Min(low, rest);
            }
            spot.Relief = top - low;
            if (pass == 0)
            {
                if (spot.Relief > MaxRelief * 6)
                {
                    spot.Fit = Fit.Uneven;
                    return spot;
                }
                var tilted = Vector3.Normalize(-x - y * a - z * b);
                spot.Normal = tilted;
                spot.Pose = Stand(spot.Pose.Position - x * c, tilted, twist);
                continue;
            }
            // Se apoya sobre lo que mas sobresale, para no quedar hundido
            spot.Pose.Position -= x * (c + top);
            spot.Fit = spot.Relief > MaxRelief ? Fit.Uneven : moving ? Fit.Moving : Fit.Good;
        }
        return spot;
    }

    // Busca, de cerca a lejos, un sitio plano en el lado izquierdo del cuerpo del arma.
    // Si no hay ninguno, al final da el menos irregular
    public IEnumerable<Spot?> Search(float size)
    {
        Part body = null;
        var most = 0f;
        // Algunas armas son solo mecanismo y todo lo demas son accesorios
        var loose = !Parts.Exists(p => p.Body && !p.Moving);
        foreach (var part in Parts)
        {
            if (!part.Body && !loose || part.Moving) continue;
            var s = part.High - part.Low;
            if (s.X * s.Y * s.Z <= most) continue;
            most = s.X * s.Y * s.Z;
            body = part;
        }
        if (body == null) yield break;
        const float grid = 0.006f;
        var box = body.High - body.Low;
        var center = new Vector2((body.Low.Y + body.High.Y) / 2, body.Low.Z + box.Z * 0.65f);
        Spot? second = null;
        var spots = new List<Vector2>();
        for (var y = body.Low.Y + grid; y < body.High.Y; y += grid)
        for (var z = body.Low.Z + grid; z < body.High.Z; z += grid)
            spots.Add(new Vector2(y, z));
        spots.Sort((p, q) => Vector2.DistanceSquared(p, center).CompareTo(Vector2.DistanceSquared(q, center)));
        foreach (var p in spots)
        {
            // Se mira el arma entera: si un accesorio tapa ese punto, no sirve
            if (Pick(new Vector3(-0.3f, p.X, p.Y), Vector3.UnitX, out var at, out var normal, out var hit) && (hit.Body || loose) && !hit.Moving && normal.X < -Level)
            {
                var spot = Test(at, normal, 0, size);
                spot.Path = hit.Name;
                if (spot.Fit == Fit.Good)
                {
                    yield return spot;
                    yield break;
                }
                if (spot.Fit == Fit.Uneven && spot.Relief < (second?.Relief ?? 0.003f)) second = spot;
            }
            yield return null;
        }
        yield return second;
    }

    // Accesorios donde alguien pegaria un charm. Ni miras, ni bocachas, ni la empunadura, ni lo que cuelga de un rail
    private static readonly string[] Holders = { "mod_handguard", "mod_stock", "mod_reciever", "mod_gas_block" };

    // Vale para el charm de un PMC? El arma misma, o un accesorio que cuelga solo de esos
    public static bool Suits(string path)
    {
        foreach (var name in path.Split('/'))
        {
            if (!name.StartsWith("mod_")) continue;
            if (!Array.Exists(Holders, name.StartsWith) || name.Contains("lock") || name.Contains("retract")) return false;
        }
        return true;
    }

    // Un sitio al azar que cumple lo mismo que se le pide al jugador, en cualquiera de los dos lados y girado a saltos de 15 grados.
    // Con la misma semilla sale siempre el mismo. Si no aparece ninguno, el de siempre
    public Spot? Scatter(float size, int seed)
    {
        const float small = 0.012f;                 // no se apunta a piezas menores que esto
        const int tries = 250;
        var random = new Random(seed);
        var parts = new List<(Part Part, float Upto)>();
        var suits = new HashSet<Part>();
        var total = 0f;
        foreach (var part in Parts)
        {
            if (part.Moving || !Suits(part.Name)) continue;
            suits.Add(part);
            var box = part.High - part.Low;
            if (box.Y < small || box.Z < small) continue;
            // La raiz reparte mejor: si no, casi todos acabarian en la pieza mas grande
            total += MathF.Sqrt(box.Y * box.Z);
            parts.Add((part, total));
        }
        for (var i = 0; i < tries && parts.Count > 0; i++)
        {
            var ticket = random.NextSingle() * total;
            var part = parts[^1].Part;
            foreach (var (one, upto) in parts)
                if (ticket < upto)
                {
                    part = one;
                    break;
                }
            var side = random.Next(2) == 0 ? -1f : 1f;
            var y = part.Low.Y + (part.High.Y - part.Low.Y) * random.NextSingle();
            var z = part.Low.Z + (part.High.Z - part.Low.Z) * random.NextSingle();
            // Uno de cada tres, derecho
            var twist = random.Next(3) == 0 ? 0 : random.Next(24) * MathF.PI / 12;
            if (!Pick(new Vector3(0.3f * side, y, z), new Vector3(-side, 0, 0), out var at, out var normal, out var hit)) continue;
            if (!suits.Contains(hit) || normal.X * side < 0.8f) continue;
            // La mano izquierda tapa la mitad de abajo del guardamanos
            if (hit.Name.Contains("mod_handguard") && at.Z < (hit.Low.Z + hit.High.Z) / 2) continue;
            var spot = Test(at, normal, twist, size);
            if (spot.Fit != Fit.Good) continue;
            spot.Path = hit.Name;
            return spot;
        }
        Spot? last = null;
        foreach (var spot in Search(size)) last = spot ?? last;
        return last;
    }

    // El modelo se pega por su cara +X y sale hacia -X. Lo ponemos con la parte de arriba hacia arriba
    public static Pose Stand(Vector3 at, Vector3 normal, float twist)
    {
        var x = -normal;
        var up = MathF.Abs(normal.Z) > Level ? -Vector3.UnitY : Vector3.UnitZ;
        var z = Vector3.Normalize(up - x * Vector3.Dot(up, x));
        var y = Vector3.Cross(z, x);
        var turn = Quaternion.CreateFromRotationMatrix(new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1));
        return new Pose { Position = at, Rotation = Quaternion.Normalize(turn * Quaternion.CreateFromAxisAngle(Vector3.UnitX, twist)) };
    }

    private void Gather(Vector3 at, float reach)
    {
        _near.Clear();
        Vector3 lo = at - new Vector3(reach), hi = at + new Vector3(reach);
        foreach (var part in Parts)
        {
            if (Apart(part.Low, part.High, lo, hi)) continue;
            var p = part.Points;
            for (var i = 0; i + 2 < p.Length; i += 3)
            {
                if (Apart(Vector3.Min(p[i], Vector3.Min(p[i + 1], p[i + 2])), Vector3.Max(p[i], Vector3.Max(p[i + 1], p[i + 2])), lo, hi)) continue;
                _near.Add((p[i], p[i + 1], p[i + 2], part.Moving));
            }
        }
    }

    private bool Down(Vector3 from, Vector3 dir, float reach, out float depth, out bool moving)
    {
        depth = reach;
        moving = false;
        var found = false;
        foreach (var (a, b, c, slides) in _near)
        {
            if (!Hit(from, dir, a, b, c, out var t) || t > depth) continue;
            depth = t;
            moving = slides;
            found = true;
        }
        return found;
    }

    private static bool Apart(Vector3 lowA, Vector3 highA, Vector3 lowB, Vector3 highB) =>
        lowA.X > highB.X || highA.X < lowB.X || lowA.Y > highB.Y || highA.Y < lowB.Y || lowA.Z > highB.Z || highA.Z < lowB.Z;

    private static bool Crosses(Part part, Vector3 from, Vector3 dir, float best)
    {
        var inv = Vector3.One / dir;
        var a = (part.Low - from) * inv;
        var b = (part.High - from) * inv;
        Vector3 near = Vector3.Min(a, b), far = Vector3.Max(a, b);
        // Con un eje paralelo a la caja salen NaN: en ese caso se prueba igualmente
        var enter = MathF.Max(near.X, MathF.Max(near.Y, near.Z));
        var exit = MathF.Min(far.X, MathF.Min(far.Y, far.Z));
        return !(enter > exit) && !(exit < 0) && !(enter > best);
    }

    private static bool Hit(Vector3 from, Vector3 dir, Vector3 a, Vector3 b, Vector3 c, out float t)
    {
        t = 0;
        Vector3 e = b - a, f = c - a;
        var p = Vector3.Cross(dir, f);
        var det = Vector3.Dot(e, p);
        if (det is > -1e-14f and < 1e-14f) return false;
        var inv = 1 / det;
        var s = from - a;
        var u = Vector3.Dot(s, p) * inv;
        if (u < -1e-5f || u > 1.00001f) return false;
        var q = Vector3.Cross(s, e);
        var v = Vector3.Dot(dir, q) * inv;
        if (v < -1e-5f || u + v > 1.00001f) return false;
        t = Vector3.Dot(f, q) * inv;
        return t > 0;
    }
}
