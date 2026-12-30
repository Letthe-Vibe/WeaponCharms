using System;
using System.Collections.Generic;
using System.Numerics;

namespace WeaponCharms.Client;

// Forma de una pieza del arma: distancia de cada punto a su superficie (negativa = dentro)
public sealed class Shape
{
    private readonly Vector3 _origin;
    private readonly float _cell;
    private readonly int _nx, _ny, _nz;
    private readonly sbyte[] _data;              // decimas de milimetro
    public const float Far = 0.0127f;

    public Shape(Vector3 origin, float cell, int side, sbyte[] data)
    {
        _origin = origin;
        _cell = cell;
        _nx = _ny = _nz = side;
        _data = data;
    }

    public float Distance(Vector3 p)
    {
        var g = (p - _origin) / _cell;
        if (!(g.X >= 0 && g.Y >= 0 && g.Z >= 0 && g.X < _nx - 1 && g.Y < _ny - 1 && g.Z < _nz - 1)) return Far;
        int x = (int)g.X, y = (int)g.Y, z = (int)g.Z, i = (x * _ny + y) * _nz + z, dx = _ny * _nz, dy = _nz;
        float fx = g.X - x, fy = g.Y - y, fz = g.Z - z;
        float L(int k) => _data[k] + (_data[k + 1] - _data[k]) * fz;
        float a = L(i), b = L(i + dy), c = L(i + dx), d = L(i + dx + dy);
        a += (b - a) * fy;
        c += (d - c) * fy;
        return (a + (c - a) * fx) * 1e-4f;
    }

    public Vector3 Normal(Vector3 p)
    {
        var h = _cell * 0.75f;
        var n = new Vector3(
            Distance(p + new Vector3(h, 0, 0)) - Distance(p - new Vector3(h, 0, 0)),
            Distance(p + new Vector3(0, h, 0)) - Distance(p - new Vector3(0, h, 0)),
            Distance(p + new Vector3(0, 0, h)) - Distance(p - new Vector3(0, 0, h)));
        var l = n.Length();
        return l > 1e-7f ? n / l : Vector3.Zero;
    }
}

public struct Placed
{
    public Shape Shape;
    public Vector3 Position;       // de la pieza al arma
    public Quaternion Rotation;
    public float Scale;
}

// Un tramo de dedo o de palma: un palo redondeado, en los ejes del soporte
public struct Finger
{
    public Vector3 A, B;
    public float R;
}

// Cadena de eslabones con la figura al final. La figura es un cuerpo solido, con su peso y su
// inercia de giro. Calcula en los ejes del mundo, relativo al punto del que cuelga, en metros del arma.
public sealed class Chain
{
    private const float Step = 1f / 720f;
    private const int Iterations = 8;
    private const float MaxSpeed = 1.5f;
    // Smoothing: segundos en que se reparte cada tiron. PullCap: tiron maximo, en gravedades
    private const float Smoothing = 0.06f, Joint = 0.4f, PullCap = 1f, SpinBrake = 4f, MaxSpin = 20f, Bulk = 2.5f;

    private readonly int _n;                     // piezas: anilla, eslabones y figura
    private readonly int _last;                  // union de la figura con el ultimo eslabon
    private readonly Vector3[] _rest, _p, _old, _speeds, _contact;
    private readonly float[] _len, _inv, _reach, _fold;
    private readonly float _radius, _core;
    private readonly Quaternion[] _pose;

    // Figura
    private readonly Vector3 _hook;              // de su centro a la union, en reposo
    private readonly Vector3[] _corners;
    private readonly Vector3 _shape;             // inercia por unidad de masa
    private float _bodyInv;
    private Vector3 _x, _v, _w, _invI;
    private Quaternion _q;
    private readonly List<(Vector3 Arm, Vector3 Normal)> _hits = new();

    // Anilla: otro cuerpo solido, suelto dentro de la argolla del soporte
    private const float RingMass = 1.5f, Grip = 0.12f;
    private const int RingPoints = 24;
    private static readonly Vector2[] Circle = MakeCircle();
    private readonly Quaternion _frame, _unframe;   // de los ejes del modelo a los de la cadena, y al reves
    private readonly float _size;
    private readonly Vector3 _ringRest, _ringU, _ringV, _ringN;
    private readonly float _ringInvI;
    private readonly float[] _gaps = new float[RingPoints];
    private readonly List<(Vector3 Arm, Vector3 Normal)> _ringHits = new();
    private Vector3 _rx, _rv, _rw, _safeAt;
    private Quaternion _rq, _safeTurn;

    private Vector3 _anchor, _first, _smooth, _kick, _spin;
    private Quaternion _weapon;
    private float _quiet;                        // segundos que lleva quieto
    private bool _asleep;
    private (int, float, float, float, float) _woken;
    private float _left, _stuck;
    private readonly Vector3 _x0;                // centro de la figura en el modelo
    private bool _started;

    public float Gravity = 2f, Inertia = 0.73f, Damping = 8f, Bend = 0.7f;
    public List<Placed> Obstacles = new();
    public Vector3 Offset;                       // centro de la argolla, en el arma
    public bool Solid = true;                    // la cadena y la figura chocan con el soporte
    public Vector3 Shift;                        // cuanto se aparta la anilla de su sitio en el modelo
    public bool Asleep => _asleep;
    // Las manos que sujetan el arma, siempre en el mismo orden; vacio si no hay
    public Finger[] Hands = Array.Empty<Finger>();

    // En eslabones. Cuanto mas pesa, mas tensa va la cadena
    public float FigureWeight
    {
        set
        {
            _bodyInv = 1f / Math.Clamp(value, 0.5f, 20f);
            _invI = new Vector3(_bodyInv) / _shape;
        }
    }

    // joints: puntos de giro de cada pieza respecto al primero; box: caja de la figura en ese mismo espacio
    // frame: giro de los ejes del modelo en ese espacio
    public Chain(Vector3[] joints, Vector3 boxCenter, Vector3 boxHalf, float linkRadius, Quaternion frame, float size)
    {
        _frame = frame;
        _unframe = Quaternion.Conjugate(frame);
        _size = size;
        _ringRest = Vector3.Transform(Holder.RingCenter, frame) * size;
        _ringN = Vector3.Transform(Holder.RingAxis, frame);
        _ringU = Vector3.Normalize(-_ringRest - _ringN * Vector3.Dot(-_ringRest, _ringN));
        _ringV = Vector3.Cross(_ringN, _ringU);
        _ringInvI = 1f / (RingMass * Holder.RingRadius * Holder.RingRadius * size * size * 0.75f);
        _n = joints.Length;
        _last = _n - 1;
        _rest = new Vector3[_n];
        for (var i = 0; i < _n; i++) _rest[i] = joints[i] - joints[0];
        _p = new Vector3[_n];
        _old = new Vector3[_n];
        _speeds = new Vector3[_n];
        _contact = new Vector3[_n];
        _len = new float[_last];
        _inv = new float[_n];
        _reach = new float[_n];
        for (var i = 0; i < _last; i++)
        {
            _len[i] = Vector3.Distance(_rest[i], _rest[i + 1]);
            _reach[i + 1] = (i == 0 ? 0.0022f * size : _reach[i]) + _len[i];
            _inv[i + 1] = 1;
        }
        _fold = new float[_last - 1];
        for (var i = 0; i < _last - 1; i++) _fold[i] = MathF.Sqrt(_len[i] * _len[i] + _len[i + 1] * _len[i + 1] + 2 * _len[i] * _len[i + 1] * 0.26f);
        _radius = linkRadius;
        _pose = new Quaternion[_n];
        _seen = new Quaternion[_n];

        _hook = joints[_last] - boxCenter;
        _x0 = boxCenter - joints[0];
        _core = MathF.Min(boxHalf.X, MathF.Min(boxHalf.Y, boxHalf.Z));
        _corners = new Vector3[8];
        for (var i = 0; i < 8; i++) _corners[i] = boxHalf * new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2 - 1);
        // Inercia de una caja; la misma en los tres ejes evita bamboleos raros en figuras alargadas
        _shape = new Vector3(boxHalf.LengthSquared() * 2f / 9f * Bulk);
        FigureWeight = 4.3f;
    }

    // Hasta donde puede llegar la figura desde el punto del que cuelga
    public float Reach => _reach[_last] + 2 * _hook.Length() + _core;

    public void Reset() => _started = false;

    // Giros de cada pieza respecto al arma
    public Quaternion[] Update(Vector3 anchor, Quaternion weapon, float dt)
    {
        var move = anchor - _anchor;
        if (!_started || dt > 0.5f || move.Length() > 1f || !float.IsFinite(_x.X + _q.W + _p[_last].X)) return Start(anchor, weapon);
        var from = _weapon;
        _anchor = anchor;
        _weapon = weapon;
        var settings = (Obstacles.Count, Gravity, Damping, _bodyInv, Offset.X + Offset.Y + Offset.Z);
        if (_asleep)
        {
            // Quieto del todo: no se calcula nada hasta que el arma se mueva de verdad
            var stir = move.Length() / MathF.Max(dt, 1e-4f);
            if (_jolt == Vector3.Zero && !HandsMoved() && settings == _woken && stir < 0.004f && MathF.Abs(Quaternion.Dot(weapon, _sleptAt)) > 0.999998f) return _pose;
            Wake(weapon);
            from = weapon;
        }
        // Vista desde el arma, la cadena siente cada cambio de velocidad como un tiron contrario.
        // Se reparte en unos milisegundos: el raton y la camara avanzan a saltos y eso no es movimiento real
        if (dt > 1e-5f)
        {
            // Dos filtros seguidos: quitan los microsaltos y dejan pasar el movimiento de verdad
            var part = 1 - MathF.Exp(-dt / Smoothing);
            _first += (move / dt - _first) * part;
            var change = (_first - _smooth) * part;
            _smooth += change;
            _kick -= change * Inertia;
        }
        _left += MathF.Min(dt, 0.1f);
        var steps = (int)(_left / Step);
        if (steps == 0) return Show(weapon, dt);
        _left -= steps * Step;
        // Los tirones suaves pasan enteros; los bruscos se recortan segun la gravedad, para que no salga volando
        _kick /= 1 + _kick.Length() / (Gravity * PullCap * steps * Step);
        var pull = _kick / steps;
        _kick = Vector3.Zero;
        var calm = NearHands() && _jolt == Vector3.Zero && _smooth.Length() < 0.004f && MathF.Abs(Quaternion.Dot(weapon, from)) > 0.999999f;
        _heldStill = calm && _heldAgo < 0.3f ? _heldStill + dt : 0;
        var turn = weapon * Quaternion.Conjugate(from);
        if (turn.W < 0) turn = -turn;
        _spin = new Vector3(turn.X, turn.Y, turn.Z) * (2 / (steps * Step));
        for (var s = 1; s <= steps; s++)
        {
            _blend = s / (float)steps;
            Recoil();
            Simulate(Quaternion.Normalize(Quaternion.Slerp(from, weapon, _blend)), pull);
        }
        Rest(settings, move.Length() / MathF.Max(dt, 1e-4f), turn, dt);
        // Si aun asi la figura queda dentro del arma, vuelve a empezar desde fuera
        if (Obstacles.Count > 0)
        {
            if (Inside(weapon)) _stuck += dt;
            else if (_stuck > 0) _stuck = 0;
            else _stuck = MathF.Min(0, _stuck + dt);
            if (_stuck > 0.3f)
            {
                _stuck = -3;
                return Start(anchor, weapon);
            }
        }
        return Show(weapon, dt);
    }

    // Se duerme cuando el arma y todo lo que cuelga llevan un rato parados
    private void Rest((int, float, float, float, float) settings, float stir, Quaternion turn, float dt)
    {
        var still = stir < 0.002f && new Vector3(turn.X, turn.Y, turn.Z).Length() < 2e-4f && _smooth.Length() < 0.002f && _v.Length() < 0.025f;
        // Con el arma quieta, cuanto mas tarda en pararse mas se le ayuda
        _calm = still ? _calm + dt : 0;
        var ease = 1 + 4 * Math.Clamp(_calm - 1, 0, 4);
        // Cuenta lo que se ve: nada se ha apartado de donde estaba hace un rato
        still &= Vector3.Distance(Shift, _seenAt) < 0.00006f * ease;
        for (var i = 0; i < _n && still; i++) still = MathF.Abs(Quaternion.Dot(_pose[i], _seen[i])) > 1 - 0.00002f * ease * ease;
        if (!still)
        {
            _quiet = 0;
            _seenAt = Shift;
            Array.Copy(_pose, _seen, _n);
            return;
        }
        _quiet += dt;
        if (_quiet < 0.5f) return;
        _asleep = true;
        _woken = settings;
        _sleptAt = _weapon;
        _handsAt = (Finger[])Hands.Clone();
    }

    // Un disparo: el arma da un golpe hacia atras y vuelve. Es demasiado corto para verlo en el movimiento del arma,
    // que se suaviza para quitar los saltos de la camara, asi que se le da a la figura directamente. En los ejes del soporte
    public void Jolt(Vector3 speed)
    {
        _jolt += speed;
        _jolt = Limit(_jolt, 1);
    }

    private void Recoil()
    {
        if (_jolt != Vector3.Zero)
        {
            Shove(_jolt + _return);
            _return = _jolt * -0.8f;
            _returnIn = 0.05f;
            _jolt = Vector3.Zero;
            _quiet = _calm = 0;
            return;
        }
        if (_return == Vector3.Zero || (_returnIn -= Step) > 0) return;
        Shove(_return);
        _return = Vector3.Zero;
    }

    private void Shove(Vector3 speed)
    {
        speed = Vector3.Transform(speed, _weapon);
        for (var i = 1; i < _n; i++) _old[i] -= speed * (Step * i / _last);
        _v += speed;
    }
    private Vector3 _jolt, _return;
    private float _returnIn;

    // De todos los dedos, los que la figura puede llegar a tocar. Dice si estan quietos
    private bool NearHands()
    {
        var still = true;
        _fingers.Clear();
        var known = _before.Length == Hands.Length;
        for (var i = 0; i < Hands.Length; i++)
        {
            var now = Hands[i];
            if (Vector3.Distance(Closest(now.A, now.B, Offset), Offset) > Reach + now.R) continue;
            var old = known ? _before[i] : now;
            // Un salto asi no es un movimiento: la mano acaba de aparecer
            if (Vector3.DistanceSquared(old.A, now.A) > 0.01f) old = now;
            still &= Vector3.DistanceSquared(old.A, now.A) < 1e-7f && Vector3.DistanceSquared(old.B, now.B) < 1e-7f;
            _fingers.Add((old, now));
        }
        if (!known) _before = new Finger[Hands.Length];
        Array.Copy(Hands, _before, Hands.Length);
        return still;
    }
    private readonly List<(Finger Old, Finger Now)> _fingers = new();
    private Finger[] _before = Array.Empty<Finger>(), _handsAt = Array.Empty<Finger>();
    private float _blend = 1;

    private bool HandsMoved()
    {
        if (_handsAt.Length != Hands.Length) return true;
        for (var i = 0; i < Hands.Length; i++)
        {
            Finger a = Hands[i], b = _handsAt[i];
            if (Vector3.DistanceSquared(a.A, b.A) < 1e-6f && Vector3.DistanceSquared(a.B, b.B) < 1e-6f) continue;
            if (Vector3.Distance(Closest(a.A, a.B, Offset), Offset) < Reach + a.R) return true;
        }
        return false;
    }

    private static Vector3 Closest(Vector3 a, Vector3 b, Vector3 p)
    {
        var d = b - a;
        var l = d.LengthSquared();
        return l < 1e-10f ? a : a + d * Math.Clamp(Vector3.Dot(p - a, d) / l, 0, 1);
    }

    // Una vez por paso: donde esta cada dedo ahora, y solo los que quedan al alcance de como cuelga en este momento
    private void PlaceHands(Quaternion weapon)
    {
        _touchable = 0;
        _held = false;
        if (_fingers.Count == 0) return;
        var middle = _x * 0.5f;
        var wide = middle.Length() + _corners[0].Length() + 0.002f;
        foreach (var (old, now) in _fingers)
        {
            if (_touchable == _hand.Length) break;
            var a = Vector3.Transform(Vector3.Lerp(old.A, now.A, _blend) - Offset, weapon);
            var b = Vector3.Transform(Vector3.Lerp(old.B, now.B, _blend) - Offset, weapon);
            if (Vector3.Distance(Closest(a, b, middle), middle) > wide + now.R) continue;
            // Si la mano tapa el soporte, los eslabones salen de dentro de ella y no pueden chocar
            var covers = Closest(a, b, Vector3.Zero).Length() < now.R + 0.003f;
            _hand[_touchable++] = (a, b, now.R, covers);
        }
    }
    private readonly (Vector3 A, Vector3 B, float R, bool Covers)[] _hand = new (Vector3, Vector3, float, bool)[20];
    private int _touchable;
    private bool _held;
    private float _heldAgo = 1;
    private float _heldStill;                    // segundos apoyado en la mano sin que nada se mueva

    // La mano es blanda: empuja como un muelle, mas cuanto mas se hunde, y contra el metal o la cadena tensa cede ella.
    // push: aceleracion
    private bool Touch(Vector3 p, float radius, bool chain, out Vector3 push)
    {
        push = Vector3.Zero;
        var worst = 0f;
        for (var i = 0; i < _touchable; i++)
        {
            ref var f = ref _hand[i];
            if (chain && f.Covers) continue;
            var away = p - Closest(f.A, f.B, p);
            var reach = radius + f.R;
            var l = away.LengthSquared();
            if (l >= reach * reach || l < 1e-10f) continue;
            l = MathF.Sqrt(l);
            if (reach - l <= worst) continue;
            worst = reach - l;
            push = away * (MathF.Min(worst * 2500, 12) / l);
        }
        _held |= worst > 0;
        return worst > 0;
    }

    // Mientras duerme va pegado al arma: al despertar sigue justo donde se veia
    private void Wake(Quaternion weapon)
    {
        _asleep = false;
        _quiet = 0;
        var turn = Quaternion.Normalize(weapon * Quaternion.Conjugate(_sleptAt));
        for (var i = 0; i < _n; i++) _p[i] = _old[i] = Vector3.Transform(_p[i], turn);
        _x = Vector3.Transform(_x, turn);
        _rx = Vector3.Transform(_rx, turn);
        _q = Quaternion.Normalize(turn * _q);
        _rq = Quaternion.Normalize(turn * _rq);
        _v = _w = _rv = _rw = _first = _smooth = _kick = Vector3.Zero;
        _left = 0;
    }
    private Quaternion _sleptAt;
    private Vector3 _seenAt;
    private readonly Quaternion[] _seen;

    private bool Inside(Quaternion weapon) => Depth(Vector3.Transform(_x, Quaternion.Conjugate(weapon)) + Offset) < -0.001f;

    // El arma acaba de estrenar forma: si la figura estaba dentro, sale ya
    public void Unstick() => _stuck = 1;

    private Quaternion[] Start(Vector3 anchor, Quaternion weapon)
    {
        // Empieza estirado hacia fuera de la superficie, algo ladeado, y cae desde ahi: si empezara
        // ya colgando podria aparecer dentro de un arma ancha, y de dentro no se sale
        var hang = Vector3.Normalize(_x0);
        var begin = Quaternion.Normalize(weapon * Between(hang, Vector3.Normalize(new Vector3(-1, 0.15f, 0.1f))));
        for (var i = 0; i < _n; i++) _p[i] = _old[i] = Vector3.Transform(_rest[i], begin);
        _q = begin;
        _x = _p[_last] - Vector3.Transform(_hook, begin);
        _v = _w = _first = _smooth = _kick = _spin = Vector3.Zero;
        _rq = begin;
        _rx = Vector3.Transform(_ringRest, begin);
        _rv = _rw = Vector3.Zero;
        _safeAt = Vector3.Transform(_rx, Quaternion.Conjugate(weapon));
        _safeTurn = Quaternion.Normalize(Quaternion.Conjugate(weapon) * begin);
        _asleep = false;
        _quiet = 0;
        _anchor = anchor;
        _weapon = weapon;
        _left = 0;
        _started = true;
        // Aparece ya colgando y apoyado, sin dar un salto a la vista
        Pose(weapon);
        _jolt = _return = Vector3.Zero;
        _blend = 1;
        _before = Array.Empty<Finger>();
        NearHands();
        var (gravity, damping) = (Gravity, Damping);
        (Gravity, Damping) = (9.81f, 6f);
        for (var s = 0; s < 900; s++) Simulate(weapon, Vector3.Zero);
        (Gravity, Damping) = (gravity, damping);
        for (var s = 0; s < 60; s++) Simulate(weapon, Vector3.Zero);
        Pose(weapon);
        _shownTurn = _pose[0];
        _shownAt = Shift;
        return _pose;
    }

    // Donde acaba parado con el arma derecha y horizontal, calculado de golpe.
    // mount: giro del soporte en el arma. Los ajustes de F12 no cambian donde se para, solo cuanto tarda
    public Quaternion[] Settle(Quaternion mount)
    {
        var level = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2);
        var hold = Quaternion.Normalize(level * mount);
        var (gravity, damping) = (Gravity, Damping);
        (Gravity, Damping) = (9.81f, 6f);
        Reset();
        for (var i = 0; i < 240; i++) Update(Vector3.Zero, hold, 1 / 60f);
        var pose = (Quaternion[])Update(Vector3.Zero, hold, 1 / 60f).Clone();
        (Gravity, Damping) = (gravity, damping);
        Reset();
        return pose;
    }

    private void Simulate(Quaternion weapon, Vector3 pull)
    {
        var keep = MathF.Exp(-Damping * Step);
        var fall = new Vector3(0, -Gravity * Step, 0) + pull;    // cambio de velocidad en este paso

        for (var i = 1; i < _n; i++) _speeds[i] = _p[i] - _old[i];
        _speeds[0] = (_rv + Vector3.Cross(_rw, _p[0] - _rx)) * Step;
        // Roce entre eslabones: frena solo el doblez, no el balanceo, y nunca anade energia
        for (var i = 1; i < _last; i++)
        {
            float a = _len[i] / (_len[i - 1] + _len[i]), b = 1 - a;
            var bend = _speeds[i] - _speeds[i - 1] * a - _speeds[i + 1] * b;
            if (i == 1)
            {
                // El extremo de la anilla lo lleva su propio cuerpo
                var arm = _p[0] - _rx;
                var size = bend.Length();
                if (size < 1e-9f) continue;
                var dir = bend / size;
                var j = Bend * size / (_inv[i] + a * a * RingWeight(arm, dir) + b * b * _inv[i + 1]);
                _speeds[i] -= dir * (j * _inv[i]);
                _speeds[i + 1] += dir * (j * b * _inv[i + 1]);
                RingKick(arm, dir, j * a / Step);
                continue;
            }
            bend *= Bend / (_inv[i] + a * a * _inv[i - 1] + b * b * _inv[i + 1]);
            _speeds[i] -= bend * _inv[i];
            _speeds[i - 1] += bend * a * _inv[i - 1];
            _speeds[i + 1] += bend * b * _inv[i + 1];
        }
        Rattle();
        PlaceHands(weapon);
        if (_touchable > 0) PushHands();
        for (var i = 1; i < _n; i++)
        {
            _old[i] = _p[i];
            _p[i] += Limit(_speeds[i] * keep + fall * Step, MaxSpeed * Step);
        }
        _old[0] = _p[0];
        _rv = Limit(_rv * keep + fall, MaxSpeed);
        _rw = Limit(_rw * MathF.Exp(-(Damping + SpinBrake) * Step), MaxSpin);
        Vector3 rx0 = _rx, rv0 = _rv, rw0 = _rw;
        var rq0 = _rq;
        _rx += _rv * Step;
        _rq = Turned(_rq, _rw * Step);
        Carry();

        _v = Limit(_v * keep + fall, MaxSpeed);
        Twist(weapon);
        _w = Limit(_w * MathF.Exp(-(Damping + SpinBrake) * Step), MaxSpin);
        Vector3 x0 = _x, v0 = _v, w0 = _w;
        var q0 = _q;
        _x += _v * Step;
        _q = Turned(_q, _w * Step);

        Array.Clear(_contact);
        RingFind(weapon);
        for (var k = 0; k < Iterations; k++)
        {
            for (var i = 1; i < _n; i++)
            {
                var l = _p[i].Length();
                if (l > _reach[i]) _p[i] *= _reach[i] / l;
            }
            Bends();
            Links();
            Join();
            if ((k & 1) == 1)
            {
                if (k == Iterations - 1) _hits.Clear();
                if (Solid || Obstacles.Count > 0) Collide(weapon);
            }
            if (k == Iterations - 1) _ringHits.Clear();
            RingCollide(weapon, (k & 1) == 1);
        }
        Links();
        Join();
        // Con movimientos bruscos el ultimo tiron de la cadena puede meterla en el metal
        if ((_rx - rx0).Length() > 0.05f * Step || _wedged > 0)
        {
            RingFind(weapon);
            RingCollide(weapon, false);
        }
        Hold(weapon);

        _rv = (_rx - rx0) / Step;
        var rd = _rq * Quaternion.Conjugate(rq0);
        if (rd.W < 0) rd = -rd;
        _rw = new Vector3(rd.X, rd.Y, rd.Z) * (2 / Step);
        RingSettle(rv0, rw0);

        _v = (_x - x0) / Step;
        var d = _q * Quaternion.Conjugate(q0);
        if (d.W < 0) d = -d;
        _w = new Vector3(d.X, d.Y, d.Z) * (2 / Step);
        // Salir del arma no da impulso: solo se conserva la velocidad con la que el arma empuja
        foreach (var (arm, normal) in _hits)
        {
            var most = MathF.Max(0.01f, Vector3.Dot(Vector3.Cross(_spin, _x + arm), normal));
            most = MathF.Max(most, Vector3.Dot(v0 + Vector3.Cross(w0, arm), normal));
            var over = Vector3.Dot(_v + Vector3.Cross(_w, arm), normal) - most;
            if (over <= 0) continue;
            var j = over / Weight(arm, normal);
            _v -= normal * (j * _bodyInv);
            _w -= Vector3.Cross(arm, normal) * _invI * j;
        }
        _hits.Clear();
        Slide();
        // Piel y tela: donde se apoya en la mano se frena enseguida, en vez de resbalar como en el metal
        _heldAgo = _held ? 0 : _heldAgo + Step;
        if (_held || _heldStill > 0.3f)
        {
            // Con todo quieto se queda donde esta: la chapa entre dos dedos no tiene por que encontrar un equilibrio perfecto
            var grip = MathF.Exp(-(25 + 60 * Math.Clamp(_heldStill - 0.3f, 0, 1)) * Step);
            var ride = Vector3.Cross(_spin, _x);
            _v = ride + (_v - ride) * grip;
            _w = _spin + (_w - _spin) * grip;
            if (_heldStill > 0.3f)
                for (var i = 1; i < _n; i++) _old[i] = _p[i] - (Vector3.Cross(_spin, _p[i]) * Step * (1 - grip) + (_p[i] - _old[i]) * grip);
        }
        Pose(weapon);
    }

    private static Vector2[] MakeCircle()
    {
        var points = new Vector2[RingPoints];
        for (var i = 0; i < RingPoints; i++) points[i] = new Vector2(MathF.Cos(i * MathF.Tau / RingPoints), MathF.Sin(i * MathF.Tau / RingPoints));
        return points;
    }

    // El primer punto de la cadena es el de la anilla que en el modelo cae en el centro de la argolla
    private void Carry() => _p[0] = _rx - Vector3.Transform(_ringRest, _rq);

    private float RingWeight(Vector3 arm, Vector3 dir) => 1 / RingMass + Vector3.Cross(arm, dir).LengthSquared() * _ringInvI;

    private void RingPush(Vector3 arm, Vector3 dir, float j)
    {
        _rx += dir * (j / RingMass);
        _rq = Turned(_rq, Vector3.Cross(arm, dir) * (_ringInvI * j));
        Carry();
    }

    private void RingKick(Vector3 arm, Vector3 dir, float j)
    {
        _rv += dir * (j / RingMass);
        _rw += Vector3.Cross(arm, dir) * (_ringInvI * j);
    }

    // Donde puede tocar el alambre al soporte: el punto mas hundido de cada zona, entre 24, y los cantos del agujero.
    // Se busca una vez por paso; las vueltas del calculo solo miran esos pocos puntos
    private void RingFind(Quaternion weapon)
    {
        _touching = 0;
        var back = Quaternion.Normalize(_unframe * Quaternion.Conjugate(weapon));
        var turn = back * _rq;
        Vector3 center = Vector3.Transform(_rx, back) / _size, u = Vector3.Transform(_ringU, turn), v = Vector3.Transform(_ringV, turn);
        const float r = Holder.RingRadius, part = MathF.Tau / RingPoints;
        float Gap(float t) => Holder.Distance(center + (u * MathF.Cos(t) + v * MathF.Sin(t)) * r);
        for (var i = 0; i < RingPoints; i++)
        {
            var p = center + (u * Circle[i].X + v * Circle[i].Y) * r;
            _gaps[i] = p.LengthSquared() > Holder.Far * Holder.Far ? 1 : Holder.Distance(p);
        }
        for (var i = 0; i < RingPoints; i++)
        {
            float gap = _gaps[i], left = _gaps[(i + RingPoints - 1) % RingPoints], right = _gaps[(i + 1) % RingPoints];
            if (gap > Holder.WireSide + 0.0004f || gap > left || gap >= right) continue;
            // Se afina entre los vecinos hasta dar con el punto exacto: si fuera a saltos, temblaria
            var t = i * part;
            for (var h = part / 2; h > part / 40; h /= 3)
            {
                float a = Gap(t - h), b = Gap(t), c = Gap(t + h), curve = a + c - 2 * b;
                t += curve > 1e-9f ? Math.Clamp((a - c) / (2 * curve), -1, 1) * h : a < c ? -h : h;
            }
            Touching(t);
        }
        // Donde cruza las dos caras de la argolla: ahi se apoya de verdad
        float x = u.Y * r, y = v.Y * r, wide = MathF.Sqrt(x * x + y * y), phase = MathF.Atan2(y, x);
        for (var face = -1; face <= 1; face += 2)
        {
            var c = (face * Holder.Half * 0.97f - center.Y) / wide;
            if (!(MathF.Abs(c) < 1)) continue;
            var open = MathF.Acos(c);
            if (Gap(phase + open) < Holder.WireSide + 0.0002f) Touching(phase + open);
            if (Gap(phase - open) < Holder.WireSide + 0.0002f) Touching(phase - open);
        }
    }

    private void Touching(float t)
    {
        if (_touching < _touch.Length) _touch[_touching++] = _ringU * MathF.Cos(t) + _ringV * MathF.Sin(t);
    }
    private readonly Vector3[] _touch = new Vector3[10];
    private int _touching;

    private void RingCollide(Quaternion weapon, bool gun)
    {
        var back = Quaternion.Normalize(_unframe * Quaternion.Conjugate(weapon));
        var forth = Quaternion.Conjugate(back);
        for (var i = 0; i < _touching; i++) RingTouch(_touch[i], back, forth);
        if (!gun || Obstacles.Count == 0) return;
        // Y el arma alrededor de la base
        for (var i = 0; i < RingPoints; i += 3)
        {
            var arm = Vector3.Transform(_ringU * Circle[i].X + _ringV * Circle[i].Y, _rq) * (Holder.RingRadius * _size);
            var at = Vector3.Transform(_rx + arm, back) / _size;
            // Pegado a la base manda el soporte: la forma del arma es mas basta
            if (at.X < 0.0025f || MathF.Abs(at.Y) < 0.0045f && MathF.Abs(at.Z) < 0.0045f) continue;
            if (!Hit(_rx + arm, Holder.WireFlat * _size, weapon, Quaternion.Conjugate(weapon), out var push, false)) continue;
            var deep = push.Length();
            var n = push / deep;
            arm -= n * (Holder.WireFlat * _size);
            RingPush(arm, n, deep / RingWeight(arm, n));
            _ringHits.Add((arm, n));
        }
    }

    private void RingTouch(Vector3 spot, Quaternion back, Quaternion forth)
    {
        var spoke = Vector3.Transform(spot, _rq);
        var at = Vector3.Transform(_rx + spoke * (Holder.RingRadius * _size), back) / _size;
        if (at.LengthSquared() > Holder.Far * Holder.Far) return;
        var gap = Holder.Distance(at);
        if (gap > Holder.WireSide) return;
        var normal = Vector3.Transform(Holder.Normal(at), forth);
        // El alambre es doble: mas ancho de lado que de canto
        var side = Vector3.Dot(normal, Vector3.Transform(_ringN, _rq));
        var wire = MathF.Sqrt(side * side * Holder.WireSide * Holder.WireSide + (1 - MathF.Min(1, side * side)) * Holder.WireFlat * Holder.WireFlat);
        var deep = (wire - gap) * _size;
        if (deep <= -0.00003f) return;
        var arm = (spoke * Holder.RingRadius - normal * wire) * _size;
        if (deep > 0) RingPush(arm, normal, deep / RingWeight(arm, normal));
        _ringHits.Add((arm, normal));
    }

    // Nunca puede salirse de la argolla: si un tiron la atravesara, vuelve a donde estaba
    private void Hold(Quaternion weapon)
    {
        var back = Quaternion.Conjugate(weapon);
        var turn = _unframe * back * _rq;
        var center = Vector3.Transform(_rx, Quaternion.Normalize(_unframe * back)) / _size;
        Vector3 u = Vector3.Transform(_ringU, turn), v = Vector3.Transform(_ringV, turn);
        var fine = Holder.Linked(center, u, v);
        for (var i = 0; i < RingPoints && fine; i++)
        {
            var at = center + (u * Circle[i].X + v * Circle[i].Y) * Holder.RingRadius;
            fine = at.LengthSquared() > Holder.Far * Holder.Far || Holder.Distance(at) > -0.0001f;
        }
        if (fine)
        {
            _wedged = 0;
            _safeAt = Vector3.Transform(_rx, back);
            _safeTurn = Quaternion.Normalize(back * _rq);
            return;
        }
        Saved++;
        if (++_wedged > 6)
        {
            // Atascada: vuelve al centro del agujero, mirando hacia la cadena
            _wedged = 0;
            var hook = Vector3.Normalize(_rest[1]);
            var want = Vector3.Transform(_p[1], back);
            // Sin torcerse hacia el eje del agujero, que la dejaria de canto
            var hole = Vector3.Transform(Vector3.UnitY, _frame);
            want -= hole * Vector3.Dot(want, hole);
            _safeTurn = want.LengthSquared() > 1e-8f ? Between(hook, Vector3.Normalize(want)) : Quaternion.Identity;
            _safeAt = Vector3.Transform(_ringRest, _safeTurn);
        }
        _rx = Vector3.Transform(_safeAt, weapon);
        _rq = Quaternion.Normalize(weapon * _safeTurn);
        Carry();
    }
    private int _wedged;
    public int Saved;                            // para las pruebas

    // Apoyada en la argolla: no rebota, y el roce la va frenando
    private void RingSettle(Vector3 v0, Vector3 w0)
    {
        var hold = Grip * Gravity * Step * (RingMass + _last - 1 + 1 / _bodyInv) / MathF.Max(1, _ringHits.Count);
        foreach (var (arm, normal) in _ringHits)
        {
            var under = Vector3.Cross(_spin, _rx + arm);
            // Solo se despega si ya iba subiendo de verdad: los botes diminutos se quedan pegados
            var most = Vector3.Dot(under, normal);
            var before = Vector3.Dot(v0 + Vector3.Cross(w0, arm), normal);
            if (before > most + 0.01f) most = before;
            var over = Vector3.Dot(_rv + Vector3.Cross(_rw, arm), normal) - most;
            if (over > 0) RingKick(arm, normal, -over / RingWeight(arm, normal));
            var slip = _rv + Vector3.Cross(_rw, arm) - under;
            slip -= normal * Vector3.Dot(slip, normal);
            var l = slip.Length();
            if (l < 1e-6f) continue;
            RingKick(arm, slip / l, -MathF.Min(l / RingWeight(arm, slip / l), hold));
        }
        if (_ringHits.Count > 0)
        {
            // Apoyada y casi parada: el doble alambre agarra y la deja quieta
            var ride = Vector3.Cross(_spin, _rx);
            var speed = (_rv - ride).Length() + (_rw - _spin).Length() * Holder.RingRadius * _size;
            var keep = MathF.Exp(-Cling * Step / (1 + speed * speed / (0.012f * 0.012f)) - 60 * Step * Math.Clamp(_calm - 0.5f, 0, 2));
            _rv = ride + (_rv - ride) * keep;
            _rw = _spin + (_rw - _spin) * keep;
        }
        _ringHits.Clear();
    }
    private const float Cling = 90f;
    private float _calm;

    // Roce en la argolla de la figura: sin el, los ultimos eslabones tiemblan junto a ella
    private void Rattle()
    {
        var arm = _p[_last - 1] - _x;
        var slip = _speeds[_last - 1] / Step - _v - Vector3.Cross(_w, arm);
        var l = slip.Length();
        if (l < 1e-6f) return;
        var dir = slip / l;
        var j = Joint * l / (_inv[_last - 1] + Weight(arm, dir));
        _speeds[_last - 1] -= dir * (j * _inv[_last - 1] * Step);
        _v += dir * (j * _bodyInv);
        _w += Vector3.Cross(arm, dir) * _invI * j;
    }

    private static Vector3 Limit(Vector3 v, float max)
    {
        var l = v.Length();
        return l > max ? v * (max / l) : v;
    }

    private static Quaternion Turned(Quaternion q, Vector3 by) =>
        Quaternion.Normalize(q + new Quaternion(by * 0.5f, 0) * q);

    private float Weight(Vector3 arm, Vector3 dir)
    {
        var c = Vector3.Cross(arm, dir);
        return _bodyInv + Vector3.Dot(c * _invI, c);
    }

    // La figura y el ultimo eslabon comparten la union
    private void Join()
    {
        var arm = Vector3.Transform(_hook, _q);
        var gap = _p[_last] - (_x + arm);
        var l = gap.Length();
        if (l < 1e-9f) return;
        var dir = gap / l;
        var j = l / (_inv[_last] + Weight(arm, dir));
        _p[_last] -= dir * (j * _inv[_last]);
        Push(arm, dir, j);
    }

    private void Push(Vector3 arm, Vector3 dir, float j)
    {
        _x += dir * (j * _bodyInv);
        _q = Turned(_q, Vector3.Cross(arm, dir) * _invI * j);
    }

    // La cadena retuerce suavemente la figura hacia su cara de siempre
    private void Twist(Quaternion weapon)
    {
        var goal = weapon * _pose[_last - 1];
        var e = goal * Quaternion.Conjugate(_q);
        if (e.W < 0) e = -e;
        var axis = Vector3.Normalize(Vector3.Transform(_hook, _q));
        var angle = 2 * MathF.Atan2(Vector3.Dot(new Vector3(e.X, e.Y, e.Z), axis), e.W);
        _w += axis * (Math.Clamp(angle, -1f, 1f) * 60f - Vector3.Dot(_w, axis) * 5f) * Step;
    }

    // Dos piezas seguidas no pueden doblarse mas de unos 75 grados: se tocan entre ellas
    private void Bends()
    {
        for (var i = 0; i + 2 < _n; i++)
        {
            var d = _p[i + 2] - _p[i];
            var l = d.Length();
            if (l >= _fold[i] || l < 1e-6f) continue;
            if (i == 0)
            {
                var dir = d / l;
                var j = (l - _fold[i]) / (RingWeight(_p[0] - _rx, dir) + _inv[2]);
                _p[2] -= dir * (j * _inv[2]);
                RingPush(_p[0] - _rx, dir, j);
                continue;
            }
            d *= (l - _fold[i]) / l / (_inv[i] + _inv[i + 2]);
            _p[i] += d * _inv[i];
            _p[i + 2] -= d * _inv[i + 2];
        }
    }

    private void Links()
    {
        // El primer eslabon va cogido a la anilla
        var hook = Vector3.Transform(_rest[1] - _ringRest, _rq);
        var gap = _p[1] - (_rx + hook);
        var far = gap.Length();
        if (far > 1e-9f)
        {
            var dir = gap / far;
            var j = far / (_inv[1] + RingWeight(hook, dir));
            _p[1] -= dir * (j * _inv[1]);
            RingPush(hook, dir, j);
        }
        for (var i = 1; i < _last; i++)
        {
            var d = _p[i + 1] - _p[i];
            var l = d.Length();
            if (l < 1e-6f) { d = new Vector3(0, -1, 0); l = 1e-6f; }
            d *= (l - _len[i]) / l / (_inv[i] + _inv[i + 1]);
            _p[i] += d * _inv[i];
            _p[i + 1] -= d * _inv[i + 1];
        }
    }

    private void PushHands()
    {
        for (var i = 2; i < _last; i++)
            if (Touch(_p[i], _radius, true, out var push)) _speeds[i] += push * (Step * Step);
        if (Touch(_x, _core, false, out var c)) _v += c * Step;
        for (var i = 0; i < 8; i++)
        {
            var arm = Vector3.Transform(_corners[i], _q);
            if (!Touch(_x + arm, 0.0003f, false, out var push)) continue;
            _v += push * Step;
            _w += Vector3.Cross(arm, push) * _invI * (Step / _bodyInv);
        }
    }

    private void Collide(Quaternion weapon)
    {
        var back = Quaternion.Conjugate(weapon);
        for (var i = 2; i < _n; i++)
            if (Hit(_p[i], _radius, weapon, back, out var push))
            {
                _p[i] += push;
                _contact[i] += push;
            }

        if (Hit(_x, _core, weapon, back, out var c)) Bump(Vector3.Zero, c, _core);
        for (var i = 0; i < 8; i++)
        {
            var arm = Vector3.Transform(_corners[i], _q);
            if (Hit(_x + arm, 0.0003f, weapon, back, out var push)) Bump(arm, push, 0);
        }
    }

    private void Bump(Vector3 arm, Vector3 push, float radius)
    {
        var l = push.Length();
        if (l < 1e-9f) return;
        var n = push / l;
        arm -= n * radius;
        Push(arm, n, l / Weight(arm, n));
        _hits.Add((arm, n));
    }

    // Metal contra metal: sin rebote, y resbala libre para no apagar el balanceo
    private void Slide()
    {
        for (var i = 1; i < _n; i++)
        {
            var press = _contact[i].Length();
            if (press < 1e-8f) continue;
            var n = _contact[i] / press;
            var v = _p[i] - _old[i];
            var into = Vector3.Dot(v, n);
            _old[i] = _p[i] - (v - n * into) - n * Math.Clamp(into, 0, 0.05f * Step);
        }
    }

    // Empuje en el mundo para sacar una esfera de las piezas del arma
    private bool Hit(Vector3 p, float radius, Quaternion weapon, Quaternion back, out Vector3 push, bool mount = true)
    {
        push = Vector3.Zero;
        var local = Vector3.Transform(p, back) + Offset;
        var worst = 0f;
        foreach (var o in Obstacles)
        {
            var q = Vector3.Transform(local - o.Position, Quaternion.Conjugate(o.Rotation)) / o.Scale;
            var deep = radius - o.Shape.Distance(q) * o.Scale;
            if (deep <= worst) continue;
            worst = deep;
            push = Vector3.Transform(Vector3.Transform(o.Shape.Normal(q), o.Rotation), weapon) * deep;
        }
        if (!Solid || !mount) return worst > 0;
        // El propio soporte
        var m = Vector3.Transform(Vector3.Transform(p, back), _unframe) / _size;
        var reach = Holder.Far + radius / _size;
        if (m.LengthSquared() > reach * reach) return worst > 0;
        var sunk = radius - Holder.Distance(m) * _size;
        if (sunk <= worst) return worst > 0;
        push = Vector3.Transform(Vector3.Transform(Holder.Normal(m), _frame), weapon) * sunk;
        return true;
    }

    // Lo que se dibuja: los movimientos de milesimas de la anilla se suavizan, para que el metal no centellee
    private Quaternion[] Show(Quaternion weapon, float dt)
    {
        var back = Quaternion.Conjugate(weapon);
        var turn = Quaternion.Normalize(back * _rq);
        var at = Vector3.Transform(_p[0], back);
        if (Quaternion.Dot(turn, _shownTurn) < 0) turn = -turn;
        var d = turn * Quaternion.Conjugate(_shownTurn);
        var far = MathF.Max(new Vector3(d.X, d.Y, d.Z).Length() / 0.012f, Vector3.Distance(at, _shownAt) / (0.0001f * _size));
        var part = MathF.Min(1, far * far + 6 * dt);
        _shownTurn = Quaternion.Normalize(Quaternion.Slerp(_shownTurn, turn, part));
        _shownAt = Vector3.Lerp(_shownAt, at, part);
        Pose(weapon, _shownTurn);
        Shift = _shownAt;
        return _pose;
    }
    private Quaternion _shownTurn;
    private Vector3 _shownAt;

    // Cada eslabon gira lo justo desde el anterior, asi nunca da un salto. La figura lleva su propio giro
    private Quaternion[] Pose(Quaternion weapon, Quaternion? ring = null)
    {
        var back = Quaternion.Conjugate(weapon);
        var turn = ring ?? Quaternion.Normalize(back * _rq);
        Shift = Vector3.Transform(_p[0], back);
        _pose[0] = turn;
        for (var i = 1; i < _last; i++)
        {
            var want = Vector3.Normalize(Vector3.Transform(_p[i + 1] - _p[i], back));
            var now = Vector3.Normalize(Vector3.Transform(_rest[i + 1] - _rest[i], turn));
            turn = Quaternion.Normalize(Between(now, want) * turn);
            _pose[i] = turn;
        }
        _pose[_last] = Quaternion.Normalize(back * _q);
        return _pose;
    }

    private static Quaternion Between(Vector3 a, Vector3 b)
    {
        var w = 1 + Vector3.Dot(a, b);
        if (w < 1e-4f)
        {
            // Direccion opuesta: media vuelta sobre el eje del canon
            var side = Vector3.Cross(a, Vector3.UnitY);
            if (side.LengthSquared() < 1e-4f) side = Vector3.Cross(a, Vector3.UnitX);
            return new Quaternion(Vector3.Normalize(side), 0);
        }
        return Quaternion.Normalize(new Quaternion(Vector3.Cross(a, b), w));
    }

    // Para las pruebas: donde se dibuja de verdad, sin estirar. El punto _n es el centro de la figura
    public Vector3 Point(int i, Quaternion weapon)
    {
        var at = Offset + Shift;
        for (var k = 0; k < Math.Min(i, _last); k++) at += Vector3.Transform(_rest[k + 1] - _rest[k], _pose[k]);
        return i == _n ? at - Vector3.Transform(_hook, _pose[_last]) : at;
    }
    public Vector3 Corner(int i, Quaternion weapon) => Point(_n, weapon) + Vector3.Transform(_corners[i], _pose[_last]);
    public int Count => _n;
    public float Depth(Vector3 local)
    {
        var d = Shape.Far;
        foreach (var o in Obstacles)
            d = MathF.Min(d, o.Shape.Distance(Vector3.Transform(local - o.Position, Quaternion.Conjugate(o.Rotation)) / o.Scale) * o.Scale);
        return d;
    }
    // Cuanto se hunde el alambre en el soporte, mirado con mucho mas detalle que en la simulacion
    public float RingDepth()
    {
        var deep = 0f;
        for (var i = 0; i < 360; i++)
        {
            var spoke = Vector3.Transform((_ringU * MathF.Cos(i * MathF.Tau / 360) + _ringV * MathF.Sin(i * MathF.Tau / 360)), _pose[0]);
            var at = Shift + Vector3.Transform(_ringRest, _pose[0]) + spoke * (Holder.RingRadius * _size);
            deep = MathF.Max(deep, Holder.WireFlat - Holder.Distance(Vector3.Transform(at, _unframe) / _size));
        }
        return deep;
    }
    public float Stretch()
    {
        var m = Vector3.Distance(_p[_last], _x + Vector3.Transform(_hook, _q)) / _hook.Length();
        for (var i = 1; i < _last; i++) m = MathF.Max(m, MathF.Abs(Vector3.Distance(_p[i], _p[i + 1]) / _len[i] - 1));
        return m;
    }
}

// El golpe de un disparo. El arma retrocede hacia la culata, asi que el charm se va hacia la boca del canon (-Y), y algo a un lado
public static class Shot
{
    // strength: 1 para un fusil normal; side y lift, al azar de -1 a 1
    public static Vector3 Kick(float strength, float side, float lift) =>
        new Vector3(-0.10f + 0.08f * side, -0.50f, 0.11f + 0.06f * lift) * strength;
}
