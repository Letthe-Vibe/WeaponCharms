using System;
using System.Numerics;

namespace WeaponCharms.Client;

// Un charm suelto, tumbado en el suelo o en un mueble con la cadena caida. Sin nada de Unity, para poder probarlo aparte
public static class Lying
{
    // En el modelo colgado, Z va hacia arriba por la cadena y X es la cara fina de la argolla
    internal const float Thin = 0.0014f;

    // Que cara de la caja mira hacia arriba: el objeto puede descansar en una cuesta
    public static Vector3 Face(Quaternion turn, Vector3 up)
    {
        var best = Vector3.UnitZ;
        var most = -2f;
        foreach (var axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
        {
            var a = Vector3.Transform(axis, turn);
            var d = Vector3.Dot(a, up);
            if (MathF.Abs(d) <= most) continue;
            most = MathF.Abs(d);
            best = d < 0 ? -a : a;
        }
        return best;
    }

    // rest = punto del que cuelga cada pieza en el modelo recto, de la argolla a la figura.
    // figure = donde ha quedado la figura; center y half = su caja, vista desde donde cuelga; up = cara de arriba; floor = altura de la superficie medida en esa direccion.
    // Devuelve el sitio del primer punto y el giro de cada pieza
    public static (Vector3 Start, Quaternion[] Turns) Lay(Vector3[] rest, Pose figure, Vector3 center, Vector3 half, float scale, Vector3 up, float floor, int seed)
    {
        var random = new Random(seed);
        var last = rest.Length - 1;
        var turn = figure.Rotation;
        var hook = figure.Position;
        var chain = Vector3.Transform(Vector3.UnitZ, turn);
        var ahead = chain - up * Vector3.Dot(chain, up);
        if (ahead.Length() < 0.5f)
        {
            // Se quedo de pie: se tumba alli mismo
            var middle = hook + Vector3.Transform(center, turn) * scale;
            var any = Vector3.Transform(Vector3.UnitX, turn);
            any = Vector3.Normalize(any - up * Vector3.Dot(any, up));
            ahead = Vector3.Transform(any, Quaternion.CreateFromAxisAngle(up, (float)random.NextDouble() * MathF.Tau));
            // Sobre su cara mas ancha: una placa no se queda de canto
            turn = Facing(ahead, up);
            var tall = half.X;
            if (half.Y < half.X)
            {
                tall = half.Y;
                turn = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(ahead, -MathF.PI / 2) * turn);
            }
            middle += up * (floor + tall * scale - Vector3.Dot(middle, up));
            hook = middle - Vector3.Transform(center, turn) * scale;
        }
        else ahead = Vector3.Normalize(ahead);

        // La cadena sale de la figura, cae hasta la superficie y serpentea un poco
        var turns = new Quaternion[rest.Length];
        turns[last] = turn;
        var at = hook;
        var bend = (0.25f + 0.2f * (float)random.NextDouble()) * (random.Next(2) == 0 ? 1 : -1);
        var angle = 0f;
        for (var i = last - 1; i >= 0; i--)
        {
            var length = (rest[i] - rest[i + 1]).Length() * scale;
            // Primero hacia un lado y despues, con mas fuerza, hacia el otro
            angle += i > last / 2 ? bend : -bend * 1.5f;
            var way = Vector3.Transform(ahead, Quaternion.CreateFromAxisAngle(up, angle));
            var drop = Math.Clamp(floor + Thin * scale - Vector3.Dot(at, up), -0.8f * length, 0.8f * length);
            var step = way * MathF.Sqrt(length * length - drop * drop) + up * drop;
            // El modelo no cuelga perfectamente recto: se gira lo justo para que cada tramo siga su direccion
            var from = Vector3.Normalize(rest[i] - rest[i + 1]);
            turns[i] = Quaternion.Normalize(Facing(step / length, up) * Between(from, Vector3.UnitZ));
            at += step;
        }
        return (at, turns);
    }

    private static readonly string[] Places =
    {
        "sofa", "couch", "divan", "mattress", "matress", "matras", "pillow", "cushion", "blanket", "beanbag",
        "chair", "stool", "bench", "seat",
        "garbage", "trash", "rubbish", "junk", "debris", "litter", "dumpster"
    };

    // Asientos, camas y basura, por el nombre del objeto y de los que lo contienen, del mas cercano al mas lejano
    public static bool Untidy(System.Collections.Generic.IEnumerable<string> names)
    {
        foreach (var name in names)
        {
            // Un conjunto de muebles distintos: su nombre no dice nada de este
            if (name.Contains("group", StringComparison.OrdinalIgnoreCase)) return false;
            // El banco de trabajo es una mesa
            var plain = name.Replace("workbench", "", StringComparison.OrdinalIgnoreCase);
            foreach (var place in Places)
                if (plain.Contains(place, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    // Lo primero que hay desde un punto en una direccion, hasta una distancia; null si nada
    public delegate float? Probe(Vector3 from, Vector3 way, float far);

    // Mesa o estante: hay sitios al lado, sin pared por medio, donde la superficie esta bastante mas abajo. En el suelo no
    public static bool Raised(Vector3 surface, Probe probe)
    {
        const float over = 0.12f, step = 0.15f;
        var drops = 0;
        for (var turn = 0; turn < 12; turn++)
        {
            var angle = turn * MathF.Tau / 12;
            var way = new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle));
            var from = surface + Vector3.UnitY * over;
            var free = probe(from, way, 1.5f) ?? 1.5f;
            for (var away = 0.3f; away < free - 0.05f; away += 0.3f)
            {
                if (probe(from + way * away, -Vector3.UnitY, over + step) != null) continue;
                if (++drops == 2) return true;
                break;
            }
        }
        return false;
    }

    // Figura tumbada sobre uno de sus cuatro costados, con la cadena hacia ahead
    public static Quaternion Down(Vector3 ahead, int side) =>
        Quaternion.Normalize(Facing(ahead, Vector3.UnitY) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, side * MathF.PI / 2));

    // Z hacia ahead y X hacia arriba, para que la argolla quede plana
    private static Quaternion Facing(Vector3 ahead, Vector3 up)
    {
        var x = Vector3.Normalize(up - ahead * Vector3.Dot(up, ahead));
        var y = Vector3.Cross(ahead, x);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, ahead.X, ahead.Y, ahead.Z, 0, 0, 0, 0, 1)));
    }

    private static Quaternion Between(Vector3 a, Vector3 b)
    {
        var c = Vector3.Cross(a, b);
        return Quaternion.Normalize(new Quaternion(c, 1 + Vector3.Dot(a, b)));
    }
}

// Nota cuando algo que cae choca, mirando solo su altura
public sealed class Landing
{
    private const float Window = 0.04f, Least = 0.5f, Pause = 0.12f;
    private float _time, _height, _before, _wait;
    private bool _started;

    // Devuelve a que velocidad ha golpeado, o 0
    public float Step(float height, float dt)
    {
        _wait -= dt;
        if (!_started)
        {
            _started = true;
            _height = height;
            return 0;
        }
        // La fisica avanza a saltos: entre fotogramas seguidos puede parecer quieto
        _time += dt;
        if (_time < Window) return 0;
        var fall = (_height - height) / _time;
        _height = height;
        _time = 0;
        // Tan deprisa no se cae: lo han cambiado de sitio
        if (fall > 40) _before = 0;
        // Lo mas rapido que ha llegado a ir: el golpe puede caer a mitad de una medida
        else if (fall > _before) _before = fall;
        else if (fall < _before * 0.6f)
        {
            var speed = _before;
            _before = 0;
            if (speed < Least || _wait > 0) return 0;
            _wait = Pause;
            return speed;
        }
        return 0;
    }
}
