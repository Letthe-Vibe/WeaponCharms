using System;
using System.Numerics;

namespace WeaponCharms.Client;

// La cadena de un charm que cae. La figura la mueve la fisica del juego; de ella cuelga la cadena, suelta por el
// otro extremo. Se calcula respecto a la union con la figura, en metros del mundo. Sin nada de Unity, para probarla aparte
public sealed class Trail
{
    public struct Wall
    {
        public bool On;
        public Vector3 Normal;
        public float Level;            // altura del plano en la direccion de Normal
    }

    private const float Sub = 1f / 480, Gravity = 9.81f;
    private const float Air = 3f;      // el aire frena a la cadena mas que a la figura, y por eso va detras
    private const float Loss = 1.2f, Grip = 25f, Fastest = 3.5f, Fold = 0.26f;
    private const float Halt = 0.05f;    // la figura ya no se mueve
    public const float Round = 2.7f;     // forma de la figura: 2 = huevo, 3 = cabeza, de 4 en adelante = caja
    private const float Slide = 6f;      // empuje hacia el lado, en m/s2
    private const int Iterations = 24;

    private readonly int _n, _last;
    private readonly Vector3[] _rest, _p, _u, _was, _push;
    private readonly float[] _len, _fold;
    private readonly bool[] _touch;
    private readonly Vector3 _center, _half;       // caja de la figura, en los ejes del modelo
    private readonly float _radius, _round;
    private readonly bool _square;                // casi una caja: choca con sus caras, no con una forma redonda
    private readonly Quaternion[] _turns, _free;
    private Vector3 _hook, _speed;
    private Quaternion _turn;
    private float _left, _flat, _side = 1, _quiet, _rested, _ease = 1;
    private Vector3 _under = Vector3.UnitY;
    private readonly Vector3 _lean;               // hacia donde resbala si queda encima de la figura

    public readonly Wall[] Floors, Walls;

    // rest: punto del que cuelga cada pieza en el modelo recto, de la argolla a la figura, ya a su tamano
    public Trail(Vector3[] rest, Vector3 boxCenter, Vector3 boxHalf, float radius, Vector3 hook, Quaternion turn, Vector3 speed, int seed, float round = Round)
    {
        _n = rest.Length;
        _last = _n - 1;
        _rest = rest;
        _p = new Vector3[_n];
        _u = new Vector3[_n];
        _was = new Vector3[_n];
        _push = new Vector3[_n];
        _touch = new bool[_n];
        _turns = new Quaternion[_n];
        _free = new Quaternion[_n];
        Array.Fill(_free, turn);
        Floors = new Wall[_n];
        Walls = new Wall[_n];
        _len = new float[_last];
        for (var i = 0; i < _last; i++) _len[i] = Vector3.Distance(rest[i], rest[i + 1]);
        _fold = new float[_last - 1];
        for (var i = 0; i < _last - 1; i++) _fold[i] = MathF.Sqrt(_len[i] * _len[i] + _len[i + 1] * _len[i + 1] + 2 * _len[i] * _len[i + 1] * Fold);
        _center = boxCenter - rest[_last];
        _half = boxHalf;
        _round = Math.Clamp(round, 2, 3);
        _square = round >= 4;
        _radius = radius;
        _hook = hook;
        _turn = turn;
        _speed = speed;
        // Sale recta, con un empujon minimo distinto en cada una para que no caiga como un palo
        var random = new Random(seed);
        var way = Vector3.Transform(new Vector3((float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f, 0), turn);
        way = way.Length() > 0.01f ? Vector3.Normalize(way) : Vector3.UnitX;
        var flat = new Vector3(way.X, 0, way.Z);
        _lean = flat.Length() > 0.01f ? Vector3.Normalize(flat) : Vector3.UnitX;
        for (var i = 0; i < _last; i++)
        {
            _p[i] = Vector3.Transform(rest[i] - rest[_last], turn);
            _u[i] = way * (0.35f * MathF.Sin((_last - i) * 1.1f));
        }
    }

    // La forma mas redonda que deja dentro casi todos los puntos. Cada punto va de 0 (centro) a 1 (borde de la caja) en cada eje
    public static float Fit(System.Collections.Generic.IReadOnlyList<Vector3> points)
    {
        if (points.Count == 0) return Round;
        for (var round = 2f; round < 8; round += 0.25f)
        {
            var outside = 0;
            foreach (var p in points)
                if (MathF.Pow(p.X, round) + MathF.Pow(p.Y, round) + MathF.Pow(p.Z, round) > MathF.Pow(1.05f, round)) outside++;
            if (outside <= points.Count * 0.04f) return round;
        }
        return 8;
    }

    public int Count => _n;
    public Vector3 Point(int i) => _hook + _p[i];
    public bool Asleep => _quiet > 0.3f;

    // speed: velocidad del mundo de la union con la figura
    public void Update(Vector3 hook, Quaternion turn, Vector3 speed, float dt)
    {
        // Si la figura frena de golpe, la cadena sigue con la velocidad que llevaba
        var change = speed - _speed;
        for (var i = 0; i < _last; i++) _u[i] -= change;
        _hook = hook;
        _turn = turn;
        _speed = speed;
        // Un paron del juego (cargando el mapa) no cuenta como tiempo de caida: la cadena se quedaria a medias en el aire
        dt = MathF.Min(dt, 0.1f);
        _left += dt;
        // Con la figura parada, la cadena termina de caer y se va deteniendo: sin esto puede temblar donde queda apretada
        _rested = speed.Length() < Halt ? _rested + dt : 0;
        _ease = Math.Clamp((1f - _rested) / 0.7f, 0, 1);
        var touched = false;
        var top = 0f;
        for (; _left >= Sub; _left -= Sub)
        {
            Simulate();
            touched |= _touch[0] || _touch[1];
            top = 0;
            for (var i = 0; i < _last; i++) top = MathF.Max(top, _u[i].Length());
        }
        // La argolla es una placa: apoyada, se tumba sobre su cara mas cercana
        if (touched)
        {
            _under = Floors[_touch[0] ? 0 : 1].On ? Floors[_touch[0] ? 0 : 1].Normal : _under;
            _flat = MathF.Min(1, _flat + dt * 9);
        }
        else if (_flat > 0 && !(speed.Length() < Halt)) _flat = MathF.Max(0, _flat - dt * 9);
        Follow(dt);
        _quiet = speed.Length() < Halt && top < 0.004f ? _quiet + dt : 0;
    }

    private void Simulate()
    {
        var keep = MathF.Exp(-Loss * Sub);
        // Roce entre eslabones: frena el doblez, no la caida
        for (var i = 1; i < _last; i++)
        {
            var bend = (_u[i] - (_u[i - 1] + _u[i + 1]) * 0.5f) * 0.3f;
            _u[i] -= bend;
            _u[i - 1] += bend * 0.5f;
            if (i + 1 < _last) _u[i + 1] += bend * 0.5f;
        }
        // Con la figura de pie, la cadena no se amontona en su cabeza: resbala hacia un lado y cuelga
        var below = Vector3.Transform(_center, _turn);
        var standing = _speed.Length() < Halt && below.Y < -0.8f * below.Length();
        for (var i = 0; i < _last; i++)
        {
            _was[i] = _p[i];
            if (standing && _p[i].Y > 0) _u[i] += _lean * (Slide * (_last - i) / _last * Sub);
            _u[i] = _u[i] * keep + (new Vector3(0, -Gravity, 0) - (_u[i] + _speed) * Air) * Sub;
            // En el aire la figura tambien esta cayendo: vistas desde ella, las dos caen a la vez
            var l = _u[i].Length();
            if (l > Fastest) _u[i] *= Fastest / l;
            _p[i] += _u[i] * Sub;
            _push[i] = Vector3.Zero;
            _touch[i] = false;
        }
        for (var k = 0; k < Iterations; k++)
        {
            for (var i = 0; i + 2 < _n; i++) Keep(i, i + 2, _fold[i], true);
            for (var i = _last - 1; i >= 0; i--) Keep(i, i + 1, _len[i], false);
            for (var i = 0; i < _last; i++)
            {
                if (i < _last - 1) Box(i);
                Clear(i, Walls[i]);
                Clear(i, Floors[i]);
            }
        }
        if (_ease < 1)
            for (var i = 0; i < _last; i++) _p[i] = _was[i] + (_p[i] - _was[i]) * _ease;
        var stick = MathF.Exp(-Grip * Sub);
        for (var i = 0; i < _last; i++)
        {
            _u[i] = (_p[i] - _was[i]) / Sub;
            if (!_touch[i]) continue;
            var press = _push[i].Length();
            if (press < 1e-8f) continue;
            // Apoyada: no rebota y el roce la para
            var n = _push[i] / press;
            var v = _u[i] + _speed;
            var into = Vector3.Dot(v, n);
            _u[i] = (v - n * into) * stick + n * MathF.Min(into, 0.05f) - _speed;
        }
    }

    private void Keep(int a, int b, float length, bool least)
    {
        var d = _p[b] - _p[a];
        var l = d.Length();
        if (l < 1e-6f || least && l >= length) return;
        // La union con la figura no cede
        if (b == _last) _p[a] += d * ((l - length) / l);
        else
        {
            d *= (l - length) / l * 0.5f;
            _p[a] += d;
            _p[b] -= d;
        }
    }

    private void Clear(int i, Wall wall)
    {
        if (!wall.On) return;
        var deep = wall.Level + _radius - Vector3.Dot(_hook + _p[i], wall.Normal);
        if (deep <= 0) return;
        _p[i] += wall.Normal * deep;
        _push[i] += wall.Normal * deep;
        _touch[i] = true;
    }

    // La cadena no entra en la figura, que es una caja de bordes redondos: asi se apoya en ella en vez de doblarse
    // sobre unas esquinas que no se ven. Si esta debajo, sale por un lado y no por el suelo
    private void Box(int i)
    {
        var half = _half + new Vector3(_radius * 0.7f);
        var q = Vector3.Transform(_p[i], Quaternion.Conjugate(_turn)) - _center;
        var u = new Vector3(MathF.Abs(q.X) / half.X, MathF.Abs(q.Y) / half.Y, MathF.Abs(q.Z) / half.Z);
        if (u.X >= 1 || u.Y >= 1 || u.Z >= 1) return;
        if (_square)
        {
            Escape(i, q);
            return;
        }
        var size = MathF.Pow(MathF.Pow(u.X, _round) + MathF.Pow(u.Y, _round) + MathF.Pow(u.Z, _round), 1 / _round);
        if (size >= 1) return;
        if (size < 0.75f)
        {
            Escape(i, q);
            return;
        }
        // Hacia donde se sale antes
        float Slope(float at, float wide, float sign) => MathF.Pow(at / size, _round - 1) / wide * MathF.Sign(sign);
        var way = Vector3.Transform(new Vector3(Slope(u.X, half.X, q.X), Slope(u.Y, half.Y, q.Y), Slope(u.Z, half.Z, q.Z)), _turn);
        var steep = way.Length();
        if (steep < 1e-3f) return;
        var normal = way / steep;
        if (Floors[i].On && normal.Y < -0.3f && Vector3.Dot(_hook + _p[i], Floors[i].Normal) - Floors[i].Level < 3 * _radius)
        {
            var side = new Vector3(normal.X, 0, normal.Z);
            normal = side.Length() > 0.05f ? Vector3.Normalize(side) : _lean;
            steep = MathF.Max(Vector3.Dot(way, normal), steep * 0.3f);
        }
        _p[i] += normal * MathF.Min((1 - size) / steep, MathF.Min(half.X, half.Y));
    }

    // Sale por la cara mas cercana de la caja
    private void Escape(int i, Vector3 q)
    {
        var best = float.MaxValue;
        var push = Vector3.Zero;
        foreach (var axis in Axes)
        {
            var deep = MathF.Abs(Vector3.Dot(_half, axis)) + _radius * 0.7f - Vector3.Dot(q, axis);
            if (deep >= best) continue;
            var way = Vector3.Transform(axis, _turn);
            if (Floors[i].On && way.Y < -0.3f && Vector3.Dot(_hook + _p[i], Floors[i].Normal) - Floors[i].Level < 3 * _radius) continue;
            best = deep;
            push = way;
        }
        if (best < float.MaxValue) _p[i] += push * best;
    }

    private static readonly Vector3[] Axes = { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ };

    // Cada pieza gira lo justo desde donde estaba, asi nunca da un salto, y vuelve poco a poco a mirar como la figura
    private void Follow(float dt)
    {
        _free[_last] = _turn;
        for (var i = _last - 1; i >= 0; i--)
        {
            var rest = Vector3.Normalize(_rest[i + 1] - _rest[i]);
            var want = Vector3.Normalize(_p[i + 1] - _p[i]);
            var kept = Quaternion.Normalize(Between(Vector3.Transform(rest, _free[i]), want) * _free[i]);
            var like = Vector3.Transform(rest, _free[i + 1]);
            var side = Vector3.Dot(like, want);
            if (side > -0.5f)
            {
                var goal = Quaternion.Normalize(Between(like, want) * _free[i + 1]);
                if (Quaternion.Dot(kept, goal) < 0) goal = -goal;
                kept = Quaternion.Normalize(Quaternion.Slerp(kept, goal, MathF.Min(1, 8 * dt) * _ease * MathF.Min(1, side + 0.5f)));
                // Los dos giros llevan la pieza a la misma direccion, pero a medio camino se desvia un poco
                kept = Quaternion.Normalize(Between(Vector3.Transform(rest, kept), want) * kept);
            }
            _free[i] = kept;
        }
    }

    // Sitio de la argolla y giro de cada pieza, para que la figura quede justo donde la puso el juego
    public (Vector3 Start, Quaternion[] Turns) Pose()
    {
        var start = _hook;
        _turns[_last] = _turn;
        for (var i = _last - 1; i >= 0; i--)
        {
            _turns[i] = _free[i];
            start -= Vector3.Transform(_rest[i + 1] - _rest[i], _free[i]);
        }
        var way = Vector3.Normalize(_p[1] - _p[0]);
        var face = Vector3.Transform(Vector3.UnitX, _free[0]);
        if (_flat <= 0) _side = Vector3.Dot(face, _under) < 0 ? -1 : 1;
        var up = _under - way * Vector3.Dot(_under, way);
        if (_flat <= 0 || up.Length() < 0.2f) return (start, _turns);
        up = Vector3.Normalize(up) * _side;
        face = Vector3.Normalize(face - way * Vector3.Dot(face, way));
        var angle = MathF.Atan2(Vector3.Dot(Vector3.Cross(face, up), way), Vector3.Dot(face, up));
        // Girar alrededor de su propia direccion no mueve la cadena
        _turns[0] = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(way, angle * _flat) * _free[0]);
        return (start, _turns);
    }

    private static Quaternion Between(Vector3 a, Vector3 b)
    {
        var w = 1 + Vector3.Dot(a, b);
        if (w >= 1e-4f) return Quaternion.Normalize(new Quaternion(Vector3.Cross(a, b), w));
        var side = Vector3.Cross(a, Vector3.UnitY);
        if (side.LengthSquared() < 1e-4f) side = Vector3.Cross(a, Vector3.UnitX);
        return new Quaternion(Vector3.Normalize(side), 0);
    }
}
