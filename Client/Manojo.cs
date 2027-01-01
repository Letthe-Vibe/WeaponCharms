using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.Intrinsics;

namespace WeaponCharms.Client;

// Lo que cuelga de un soporte: un charm con su cadena, o un manojo de dogtags
public interface ISwing
{
    float Gravity { get; set; }
    float Inertia { get; set; }
    float Damping { get; set; }
    float Reach { get; }
    Vector3 Offset { get; set; }
    List<Placed> Obstacles { get; }
    Finger[] Hands { get; set; }
    void Jolt(Vector3 speed);
    void Reset();
    void Unstick();
}

// Hasta tres dogtags en la misma argolla, cada uno con su propia cadena de bolitas: se quitan de uno en uno y los demas
// siguen colgando. Las cadenas se rozan y se cruzan; las chapas son cuerpos solidos que chocan entre si y con el arma. Calcula en los ejes del mundo, relativo al
// centro de la argolla, en metros del arma. Cada chapa: eje X = hacia donde mira, Z = arriba, origen en su centro
public sealed class Bunch : ISwing
{
    private const float Step = 1f / 720f, Smoothing = 0.06f, PullCap = 1f, MaxSpeed = 1.5f, MaxSpin = 25f;
    private const int Iterations = 8;
    private const float BeadMass = 0.12f, TagMass = 1.6f, Bulk = 1.6f, SpinBrake = 3f, Rub = 0.25f, Flesh = 5000, Cloth = 0.05f, Twist = 260, MaxTurn = 16, Bond = 150;
    private const float Lost = 0.006f;           // mas metida que esto no es un roce: ha pasado por otro lado
    private readonly float _bead, _root, _thick, _size;   // radio de bolita, separacion en la argolla y holgura

    // Half: media caja de la chapa. Hole: altura del agujero sobre su centro
    // Span: si cuelga de dos agujeros, lo que se aparta cada uno del medio. On: hay chapa en ese puesto
    // Beads: bolitas de su cadena
    public struct Tag { public Vector3 Half; public float Hole, Span; public int Beads; public bool On; }

    private sealed class Plate
    {
        internal Vector3 X, X0, V, W, Hole, InvI, Half;
        internal Quaternion Q, Q0;
        internal Vector3[] Rim;
        internal int N, Bead, Wide; internal float Span;
                    // bolitas de su cadena, y la que pasa por el agujero
        internal Vector3[] P, Old;
        internal float[] Reach;
        internal bool[] Held;
        internal Vector3 Root;                   // donde se apoya en la argolla
        internal float Side;                     // -1 la de atras, 1 la de delante
        internal bool On = true;
        internal bool Touched, Rubs, Leans;      // apoyada en el arma, en otra chapa o en la mano
        internal Vector3 Out;
    }

    private readonly float _gap;
    private readonly Plate[] _tags;
    private Vector3 _anchor, _first, _smooth, _kick, _jolt, _return;
    private float _returnIn, _left, _quiet, _calm;
    private Quaternion _weapon, _sleptAt;
    private bool _started, _asleep;
    private int _together;                       // cuantas cuelgan

    public float Gravity { get; set; } = 2f;
    public float Inertia { get; set; } = 0.73f;
    public float Damping { get; set; } = 8f;
    public Vector3 Down = -Vector3.UnitY;
    public List<Placed> Obstacles { get; } = new();
    public Finger[] Hands { get; set; } = Array.Empty<Finger>();   // las manos que sujetan el arma, en los ejes del soporte
    public Vector3 Offset { get; set; }                       // centro de la argolla, en el arma
    public Vector3 Front = Vector3.UnitX;        // hacia fuera del arma, en los ejes del arma
    public bool Asleep => _asleep;

    // Lo que hay que dibujar, visto desde el arma y respecto a la argolla
    public readonly Vector3[][] BeadAt;
    public readonly Vector3[] TagAt;
    public readonly Quaternion[] TagTurn;
    private readonly Vector3[] _seenAt;
    private readonly Quaternion[] _seenTurn;

    // gap: distancia entre bolitas
    // size: tamano del soporte
    public Bunch(Tag[] tags, float gap, float bead, float size)
    {
        _gap = gap *= size;
        _bead = bead * size;
        _root = 0.0009f * size;
        _thick = 0.0002f * size;
        _size = size;
        _tags = new Plate[tags.Length];
        for (var i = 0; i < tags.Length; i++)
        {
            var t = tags[i];
            var h = t.Half * size;
            // Centro de gravedad en el origen: lo que se corre es el agujero
            var body = new Plate { Half = h, Hole = new Vector3(0, 0, t.Hole * size), On = t.On, Span = t.Span * size, Wide = (int)MathF.Round(t.Span * size / gap), N = t.Beads, Bead = t.Beads / 2, Side = i - (tags.Length - 1) / 2f };
            body.P = new Vector3[body.N];
            body.Old = new Vector3[body.N];
            body.Held = new bool[body.N];
            body.Reach = new float[body.N];
            for (var k = 0; k < body.N; k++) body.Reach[k] = Math.Min(k, body.N - k) * gap;
            var m = TagMass * Bulk / 3;
            body.InvI = new Vector3(1 / (m * (h.Y * h.Y + h.Z * h.Z)), 1 / (m * h.Z * h.Z), 1 / (m * h.Z * h.Z * 0.6f));
            // Contorno de una chapa redondeada, corrido igual que el agujero
            var rim = new List<Vector3>();
            for (var k = 0; k < 12; k++)
            {
                var a = MathF.Tau * k / 12;
                float c = MathF.Cos(a), s = MathF.Sin(a);
                rim.Add(new Vector3(0, h.Y * MathF.Sign(c) * MathF.Sqrt(MathF.Abs(c)), h.Z * MathF.Sign(s) * MathF.Sqrt(MathF.Abs(s))));
            }
            rim.Add(Vector3.Zero);
            rim.Add(new Vector3(0, 0, -h.Z / 2));
            body.Rim = rim.ToArray();
            _tags[i] = body;
        }
        BeadAt = new Vector3[tags.Length][];
        for (var i = 0; i < tags.Length; i++) BeadAt[i] = new Vector3[tags[i].Beads];
        TagAt = new Vector3[tags.Length];
        TagTurn = new Quaternion[tags.Length];
        _seenAt = new Vector3[tags.Length];
        _seenTurn = new Quaternion[tags.Length];
        _was = new Vector3[tags.Length][];
        _wasAt = new Vector3[tags.Length];
        _wasTurn = new Quaternion[tags.Length];
    }

    // Lo que alcanza la chapa mas grande con la cadena mas larga. Siempre igual: la forma del arma se calcula hasta aqui,
    // y asi no hay que repetirla al poner o quitar una
    public float Reach => 0.092f * _size;

    public void Reset() => _started = false;

    // Ya cuelgan en algun sitio
    public bool Ready => _started && Fine();

    // Siguen colgando, pero conviene volver a colgarlas desde el principio
    public bool Stale { get; set; }

    public bool Has(int i) => _tags[i].On;

    // Poner o quitar una sin tocar las demas
    public void Put(int i, bool on)
    {
        var t = _tags[i];
        if (t.On == on) return;
        t.On = on;
        if (!_started) return;
        if (_asleep) Wake(_weapon);
        _quiet = _calm = 0;
        // Una nueva tiene que entrar en su sitio, entre las otras: se cuelgan todas otra vez
        if (on) Begin(_anchor, _weapon);
    }

    // El arma acaba de estrenar forma: se cuelgan otra vez solo si alguna ha quedado dentro o al otro lado
    public void Unstick() => _unsure = true;
    private bool _unsure;

    private bool Buried()
    {
        var back = Quaternion.Conjugate(_weapon);
        foreach (var t in _tags)
        {
            if (!t.On) continue;
            var inside = 0;
            foreach (var corner in t.Rim)
                if (Deep(Turn(t.X + Turn(corner, t.Q), back) + Offset, -0.003f * _size, out _, out _)) inside++;
            for (var i = 2; i < t.N; i += 2)
                if (Deep(Turn(t.P[i], back) + Offset, -0.003f * _size, out _, out _)) inside++;
            if (inside >= 2) return true;
        }
        return false;
    }

    public void Jolt(Vector3 speed)
    {
        _jolt += speed;
        if (_jolt.Length() > 1) _jolt = Vector3.Normalize(_jolt);
    }

    public void Update(Vector3 anchor, Quaternion weapon, float dt)
    {
        var move = anchor - _anchor;
        if (!_started || !Fine())
        {
            Begin(anchor, weapon);
            return;
        }
        if (dt > 0.5f || move.Length() > 1)
        {
            Carry(anchor, weapon);
            return;
        }
        var from = _weapon;
        if (_unsure)
        {
            _unsure = false;
            if (Buried() || Locked()) Stale = true;
            else if (_asleep) Wake(_weapon);
        }
        _anchor = anchor;
        _weapon = weapon;
        _blend = MathF.Max(0, _blend - dt / 0.22f);
        var stir = move.Length() / MathF.Max(dt, 1e-4f);
        if (_asleep)
        {
            if (_jolt == Vector3.Zero && !HandsMoved() && stir < 0.004f && MathF.Abs(Quaternion.Dot(weapon, _sleptAt)) > 0.999998f) return;
            Wake(weapon);
            from = weapon;
        }
        // Igual que los charms: cada cambio de velocidad del arma es un tiron contrario, repartido en unos milisegundos
        if (dt > 1e-5f)
        {
            var part = 1 - MathF.Exp(-dt / Smoothing);
            _first += (move / dt - _first) * part;
            var change = (_first - _smooth) * part;
            _smooth += change;
            _kick -= change * Inertia;
        }
        _left += MathF.Min(dt, 0.1f);
        var steps = (int)(_left / Step);
        if (steps == 0)
        {
            Show();
            return;
        }
        _left -= steps * Step;
        _kick /= 1 + _kick.Length() / (Gravity * PullCap * steps * Step);
        var pull = _kick / steps;
        _kick = Vector3.Zero;
        for (var s = 1; s <= steps; s++)
        {
            Recoil();
            Simulate(Quaternion.Normalize(Quaternion.Slerp(from, weapon, s / (float)steps)), pull);
        }
        var still = stir < 0.002f && MathF.Abs(Quaternion.Dot(weapon, from)) > 0.9999999f && _smooth.Length() < 0.002f;
        Show();
        // Con el arma quieta, cuanto mas tardan en pararse mas se les ayuda
        _calm = still ? _calm + dt : 0;
        var ease = 1 + 4 * Math.Clamp(_calm - 1, 0, 4);
        // Cuenta lo que se ve: nada se ha apartado de donde estaba hace un rato
        for (var i = 0; i < _tags.Length && still; i++)
            if (_tags[i].On)
                still = Vector3.Distance(TagAt[i], _seenAt[i]) < 0.0001f * ease && MathF.Abs(Quaternion.Dot(TagTurn[i], _seenTurn[i])) > 1 - 0.00001f * ease * ease;
        _quiet = still ? _quiet + dt : 0;
        var spin = 2 * MathF.Acos(MathF.Min(1, MathF.Abs(Quaternion.Dot(weapon, from)))) / MathF.Max(dt, 1e-4f);
        // En pleno meneo es normal que pasen un momento por donde no deben
        Caught(spin > 1 || pull.Length() > 0.4f * Gravity * Step ? dt / 4 : dt);
        if (!still)
        {
            Array.Copy(TagAt, _seenAt, _tags.Length);
            Array.Copy(TagTurn, _seenTurn, _tags.Length);
        }
        if (_quiet < 0.6f || _caught > 0 || _blend > 0) return;
        _asleep = true;
        _sleptAt = weapon;
        _handsAt = (Finger[])Hands.Clone();
    }

    // Con un giro brusco una chapa puede saltar por encima del arma o colarse por un hueco, y quedarse al otro lado con la
    // cadena atravesandola. De ahi no vuelve sola: se cuelgan otra vez desde fuera
    private void Caught(float dt)
    {
        _rested -= dt;
        // Con la base mirando hacia arriba puede caer a un lado o al otro: los dos valen
        if (Vector3.Dot(Turn(Front, _weapon), Down) < -0.5f)
        {
            _caught = 0;
            return;
        }
        var lost = Locked();
        _caught = lost ? _caught + dt : 0;
        if (_caught < 0.35f || _rested > 0) return;
        _caught = 0;
        _rested = 3;
        Stale = true;
    }
    private float _caught, _rested;              // segundos asi, y los que faltan para poder volver a intentarlo

    // Hay arma entre una chapa y el lado del soporte: por si sola no puede volver. Debajo del arma o colgando torcida si puede
    private bool Locked()
    {
        if (Obstacles.Count == 0) return false;
        var back = Quaternion.Conjugate(_weapon);
        foreach (var t in _tags)
        {
            if (!t.On) continue;
            // Con la punta o el centro basta: para volver tendria que subir
            var shut = 0;
            foreach (var height in Heights)
                if (Shut(Turn(t.X + Turn(new Vector3(0, t.Hole.Y, t.Half.Z * height), t.Q), back))) shut += height <= 0 ? 2 : 1;
            if (shut >= 2) return true;
            // O la cadena pasa por un hueco y vuelve a salir por debajo
            shut = 0;
            for (var i = 2; i < t.N && shut < 3; i += 2) shut = Shut(Turn(t.P[i], back)) ? shut + 1 : 0;
            if (shut >= 3) return true;
        }
        return false;
    }
    private static readonly float[] Heights = { 0.7f, 0, -0.7f };

    // at: visto desde el arma y respecto a la argolla
    private bool Shut(Vector3 at)
    {
        var step = 0.001f * _size;
        var solid = 0;
        for (var left = -Vector3.Dot(at, Front); left > 0; left -= step)
        {
            if (Deep(at + Offset, -0.0005f, out _, out _) && ++solid >= 3) return true;
            at += Front * step;
        }
        return false;
    }

    private bool Fine()
    {
        var sum = 0f;
        foreach (var t in _tags) sum += t.P[t.Bead].X + t.X.X + t.Q.W;
        return float.IsFinite(sum);
    }

    // El arma ha dado un salto: van con ella tal como estaban
    public void Carry(Vector3 anchor, Quaternion weapon)
    {
        if (!_asleep) _sleptAt = _weapon;
        Wake(weapon);
        _anchor = anchor;
        _weapon = weapon;
        _kick = _jolt = _return = Vector3.Zero;
        Show();
    }

    // Las cuelga y espera a que se paren. Son decimas de segundo: en otro hilo, o antes de una foto
    public void Begin(Vector3 anchor, Quaternion weapon)
    {
        Stale = false;
        _anchor = anchor;
        _weapon = weapon;
        _started = true;
        _asleep = false;
        _quiet = _calm = _left = 0;
        _first = _smooth = _kick = _jolt = _return = Vector3.Zero;
        Fan(1);
        var drop = Drop(weapon);
        foreach (var t in _tags) Place(t, weapon, drop);
        var (gravity, damping) = (Gravity, Damping);
        (Gravity, Damping) = (9.81f, 10);
        _hungUp = Turn(-drop, Quaternion.Conjugate(weapon));
        _hungFace = Turn(Turn(Vector3.UnitX, _tags[0].Q), Quaternion.Conjugate(weapon));
        for (var s = 0; s < 900 && !Settled(s); s++) Simulate(weapon, Vector3.Zero);
        (Gravity, Damping) = (gravity, damping);
        for (var s = 0; s < 120; s++) Simulate(weapon, Vector3.Zero);
        Remember(weapon);
        _caught = 0;
        _rested = 1;
        Show();
    }

    // Cada tanto: si ya no se mueve ninguna, no hace falta seguir
    private bool Settled(int step)
    {
        if (step % 60 != 0) return false;
        var still = step >= 300;
        for (var i = 0; i < _tags.Length; i++)
        {
            var t = _tags[i];
            if (!t.On) continue;
            still &= Vector3.Distance(t.X, _seenAt[i]) < 0.00004f && MathF.Abs(Quaternion.Dot(t.Q, _seenTurn[i])) > 0.999999f;
            _seenAt[i] = t.X;
            _seenTurn[i] = t.Q;
        }
        return still;
    }

    // El peso de cada una va algo a un lado, para que descansen en abanico y se vean todas. Sola, cuelga recta
    private void Fan(float most)
    {
        _together = 0;
        foreach (var t in _tags) _together += t.On ? 1 : 0;
        var rank = 0;
        foreach (var t in _tags)
        {
            if (!t.On) continue;
            var lean = (rank++ - (_together - 1) / 2f) * (_together == 3 ? 0.005f : 0.006f) * _size;
            var by = Math.Clamp(lean - t.Hole.Y, -most, most);
            if (by == 0) continue;
            var move = new Vector3(0, by, 0);
            t.Hole += move;
            for (var i = 0; i < t.Rim.Length; i++) t.Rim[i] += move;
            // Lo que se ve no se mueve de donde estaba
            move = Turn(move, t.Q);
            t.X -= move;
            t.X0 -= move;                        // no es velocidad
        }
    }

    // El lazo colgando, abierto hacia fuera del arma, y la chapa mirando hacia fuera
    private void Place(Plate t, Quaternion weapon, Vector3 drop)
    {
        var front = Turn(Front, weapon);
        front -= drop * Vector3.Dot(front, drop);
        // Estirada hacia fuera, mira hacia arriba
        if (front.LengthSquared() < 0.01f) front = -Down + drop * Vector3.Dot(Down, drop);
        front = front.LengthSquared() > 0.01f ? Vector3.Normalize(front) : Across(drop);
        t.Root = Turn(Front, weapon) * (t.Side * _root);
        var half = t.Reach[t.Bead];
        for (var i = 0; i < t.N; i++)
        {
            var side = i < t.Bead ? -1 : 1;
            var open = MathF.Min(t.Reach[i], half - t.Reach[i]) * 0.1f;
            t.P[i] = t.Old[i] = t.Root + drop * (t.Reach[i] * 0.95f) + front * (side * open + (0.004f + t.Side * 0.002f) * _size * t.Reach[i] / half);
        }
        t.Q = t.Q0 = Facing(front, -drop);
        if (t.Wide > 0)
        {
            // De dos agujeros: el lazo se abre a lo ancho de la chapa y pasa por detras de ella
            var across = Vector3.Cross(-drop, front);
            for (var i = 1; i < t.N; i++)
            {
                var from = i - t.Bead;
                var wide = Math.Abs(from) <= t.Wide ? from / (float)t.Wide : MathF.Sign(from) * (t.Bead - Math.Abs(from)) / (float)(t.Bead - t.Wide);
                var fall = Math.Min(1, (t.Bead - Math.Abs(from)) / (float)(t.Bead - t.Wide));
                t.P[i] = t.Old[i] = t.Root + across * (wide * t.Span) + drop * (fall * (t.Reach[t.Bead] - t.Reach[t.Wide]) * 0.7f) + front * (0.004f * _size * fall);
            }
        }
        t.X = t.X0 = At(t) - Turn(t.Hole, t.Q);
        t.V = t.W = Vector3.Zero;
    }

    // Hacia donde se estiran al colgarlas. Hacia abajo, salvo que ahi este el arma: entonces, cada vez mas hacia fuera,
    // y luego caen solas. Si nacieran dentro del arma podrian salir por el otro lado
    private Vector3 Drop(Quaternion weapon)
    {
        var front = Turn(Front, weapon);
        var into = Vector3.Dot(Down, front);
        var along = into < 0 ? Down - front * into : Down;
        var back = Quaternion.Conjugate(weapon);
        var drop = Down;
        for (var k = 0; k < 6; k++)
        {
            drop = k == 5 ? front : along + front * (k == 0 && into >= -0.05f ? 0 : 0.15f + 0.4f * k);
            drop = drop.LengthSquared() > 0.001f ? Vector3.Normalize(drop) : front;
            var free = true;
            for (var d = 0.006f; d < Reach / _size && free; d += 0.002f) free = !Deep(Turn(drop * (d * _size), back) + Offset, 0.001f, out _, out _);
            if (free) break;
        }
        return drop;
    }

    private void Wake(Quaternion weapon)
    {
        _asleep = false;
        _quiet = _calm = _left = 0;
        var turn = Quaternion.Normalize(weapon * Quaternion.Conjugate(_sleptAt));
        foreach (var t in _tags)
        {
            for (var i = 0; i < t.N; i++) t.P[i] = t.Old[i] = Turn(t.P[i], turn);
            t.X = Turn(t.X, turn);
            t.Q = Quaternion.Normalize(turn * t.Q);
            t.V = t.W = Vector3.Zero;
        }
        _first = _smooth = _kick = Vector3.Zero;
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
        speed = Turn(speed, _weapon);
        foreach (var t in _tags)
        {
            for (var i = 1; i < t.N; i++) t.Old[i] -= speed * (Step * t.Reach[i] / t.Reach[t.Bead]);
            t.V += speed;
        }
    }

    private void Simulate(Quaternion weapon, Vector3 pull)
    {
        var fall = Down * (Gravity * Step) + pull;
        var keep = MathF.Exp(-Damping * Step);
        PlaceHands(weapon);
        Gather();
        foreach (var t in _tags)
        {
            if (!t.On) continue;
            for (var i = 1; i < t.N; i++)
            {
                var v = Limit((t.P[i] - t.Old[i]) * keep + fall * Step, MaxSpeed * Step);
                t.Old[i] = t.P[i];
                t.P[i] += v;
                t.Held[i] = false;
            }
            t.Root = Turn(Front, weapon) * (t.Side * _root);
            t.P[0] = t.Old[0] = t.Root;
            t.V = Limit(t.V * keep + fall, MaxSpeed);
            t.W = Limit(t.W * MathF.Exp(-(Damping + SpinBrake) * Step), MaxSpin);
            Lean(t);
            Untwist(t, weapon);
            t.X0 = t.X;
            t.Q0 = t.Q;
            t.X += t.V * Step;
            t.Q = Turned(t.Q, t.W * Step);
            t.Touched = t.Rubs = false;
        }
        Fan(0.02f * Step);
        for (var k = 0; k < Iterations; k++)
        {
            foreach (var t in _tags)
            {
                if (!t.On) continue;
                Links(t, (k & 1) == 0);
                Hang(t);
            }
            Together();
            for (var i = 0; i < _tags.Length; i++)
                for (var j = i + 1; j < _tags.Length; j++)
                {
                    if (!_tags[i].On || !_tags[j].On) continue;
                    Apart(_tags[i], _tags[j]);
                    if ((k & 1) == 0) continue;
                    Cross(_tags[i], _tags[j]);
                    Over(_tags[i], _tags[j], -1);
                    Over(_tags[j], _tags[i], 1);
                }
            Collide(weapon);
        }
        if (Obstacles.Count > 0) Bar(weapon);
        foreach (var t in _tags)
        {
            if (!t.On) continue;
            // La cadena tira del agujero, no del centro: asi el peso la endereza
            var hang = Turn(t.Hole, t.Q);
            var off = At(t) - t.X - hang;
            var far = off.Length();
            if (far > 1e-8f) Push(t, hang, off / Weight(t, hang, off / far));
            // Lo que se ve del agujero nunca se separa de la cadena
            t.X += At(t) - t.X - Turn(t.Hole, t.Q);
            t.V = Limit((t.X - t.X0) / Step, MaxSpeed);
            var d = Quaternion.Normalize(t.Q * Quaternion.Conjugate(t.Q0));
            if (d.W < 0) d = -d;
            // Los choques tampoco pueden darle la vuelta de un fotograma a otro. Con dos agujeros ya la sujeta su cadena
            var turned = new Vector3(d.X, d.Y, d.Z).Length() * 2;
            if (t.Wide == 0 && turned > MaxTurn * Step)
            {
                d = Quaternion.Slerp(Quaternion.Identity, d, MaxTurn * Step / turned);
                t.Q = Quaternion.Normalize(d * t.Q0);
                t.X += At(t) - t.X - Turn(t.Hole, t.Q);
            }
            t.W = Limit(new Vector3(d.X, d.Y, d.Z) * (2 / Step), MaxSpin);
            for (var i = 1; i < t.N; i++)
                if (t.Held[i]) t.Old[i] = Vector3.Lerp(t.Old[i], t.P[i], Rub);
            // Rozando se frena. Entre chapas el roce quita sobre todo el temblor, no el balanceo
            if (t.Rubs) t.W *= 0.985f;
            if (t.Leans)
            {
                t.V *= 1 - Cloth;
                t.W *= 1 - Cloth;
            }
            if (!t.Touched) continue;
            t.V *= 1 - Rub * 0.04f;
            t.W *= 1 - Rub * 0.04f;
            var away = Vector3.Dot(t.V, t.Out);
            if (away > 0.05f) t.V -= t.Out * (away - 0.05f);
        }
    }

    private void Links(Plate t, bool forward)
    {
        for (var j = 0; j < t.N; j++)
        {
            var i = forward ? j : t.N - 1 - j;
            var b = (i + 1) % t.N;
            var d = t.P[b] - t.P[i];
            var l = d.Length();
            // Entre bolitas hay un alambre rigido
            if (l < 1e-7f) continue;
            float wa = i == 0 ? 0 : 1, wb = b == 0 ? 0 : 1;
            d *= (l - _gap) / (l * (wa + wb));
            t.P[i] += d * wa;
            t.P[b] -= d * wb;
            // Una cadena de bolitas no se dobla en pico
            var c = (i + 2) % t.N;
            var f = t.P[c] - t.P[i];
            l = f.Length();
            if (l > _gap * 1.25f || l < 1e-7f || b == 0) continue;
            float wc = c == 0 ? 0 : 1;
            f *= (l - _gap * 1.25f) / (l * (wa + wc));
            t.P[i] += f * wa;
            t.P[c] -= f * wc;
        }
        for (var i = 1; i < t.N; i++)
        {
            var l = Vector3.Distance(t.P[i], t.Root);
            if (l > t.Reach[i]) t.P[i] = t.Root + (t.P[i] - t.Root) * (t.Reach[i] / l);
        }
        // Los dos lados del lazo no se cruzan
        for (var i = 2; i < t.N / 2 - 1; i++)
        {
            var d = t.P[t.N - i] - t.P[i];
            var l = d.Length();
            if (l >= _bead * 2 || l < 1e-7f) continue;
            d *= (_bead * 2 - l) / (2 * l);
            t.P[i] -= d;
            t.P[t.N - i] += d;
        }
    }

    // El agujero va donde su bolita, y la cadena que lo atraviesa se queda de traves a la chapa
    private void Hang(Plate t)
    {
        if (t.Wide > 0)
        {
            var side = new Vector3(0, t.Span, 0);
            Hook(t, t.Bead - t.Wide, t.Hole - side);
            Hook(t, t.Bead + t.Wide, t.Hole + side);
            return;
        }
        Hook(t, t.Bead, t.Hole);
        // Solo gira alrededor de la cadena: inclinarse es cosa del peso
        var up = Vector3.Normalize(t.Root - t.P[t.Bead]);
        var along = t.P[t.Bead + 2] - t.P[t.Bead - 2];
        along -= up * Vector3.Dot(along, up);
        var l = along.Length();
        if (l < _gap * 0.3f) return;
        along /= l;
        var face = Turn(Vector3.UnitX, t.Q);
        face -= up * Vector3.Dot(face, up);
        var size = face.Length();
        if (size < 0.3f) return;
        face /= size;
        var dot = Vector3.Dot(face, along);
        // Holgura del agujero: hasta unos 60 grados puede inclinarse libremente
        if (dot > 0.5f) return;
        // Lo que cede es la cadena. Girar la chapa a la fuerza le daba velocidad, y si el arma o el brazo no la dejaban
        // llegar se quedaba dando bandazos sin parar
        var give = face * MathF.Min(0.0001f, (0.5f - dot) * l * 0.1f);
        t.P[t.Bead + 1] += give;
        t.P[t.Bead + 2] += give;
        t.P[t.Bead - 1] -= give;
        t.P[t.Bead - 2] -= give;
    }

    // Donde tira la cadena: su bolita del fondo, o el medio entre las dos que pasan por los agujeros
    private static Vector3 At(Plate t) => t.Wide == 0 ? t.P[t.Bead] : (t.P[t.Bead - t.Wide] + t.P[t.Bead + t.Wide]) / 2;

    private static void Hook(Plate t, int bead, Vector3 hole)
    {
        var arm = Turn(hole, t.Q);
        var d = t.P[bead] - t.X - arm;
        var l = d.Length();
        if (l < 1e-8f) return;
        var n = d / l;
        var push = l / (Weight(t, arm, n) + 1 / BeadMass);
        Push(t, arm, n * push);
        t.P[bead] -= n * (push / BeadMass);
    }

    // Juntas no caben de canto: cada una mira mas o menos hacia donde las demas, y asi se conserva el orden
    private void Together()
    {
        var all = Vector3.Zero;
        var count = 0;
        foreach (var t in _tags)
        {
            if (!t.On) continue;
            all += Turn(Vector3.UnitX, t.Q);
            count++;
        }
        var l = all.Length();
        if (count < 2 || l < 0.1f) return;
        all /= l;
        foreach (var t in _tags)
        {
            if (!t.On) continue;
            var face = Turn(Vector3.UnitX, t.Q);
            var dot = Vector3.Dot(face, all);
            if (dot > 0.85f) continue;
            var axis = Vector3.Cross(face, all);
            l = axis.Length();
            axis = l > 1e-4f ? axis / l : Turn(Vector3.UnitZ, t.Q);
            t.Q = Turned(t.Q, axis * MathF.Min(0.01f, (0.85f - dot) * 0.05f));
        }
    }

    // Dos cadenas que se tocan. Junto a la argolla van apretadas y ahi no se mira
    private void Cross(Plate a, Plate b)
    {
        var room = _bead * 2;
        // Se comparan de ocho en ocho: es lo que mas se repite
        var n = b.N - 5;
        if (_lineX.Length < n + 8) (_lineX, _lineY, _lineZ) = (new float[n + 8], new float[n + 8], new float[n + 8]);
        for (var j = 0; j < n + 8; j++)
        {
            var p = j < n ? b.P[j + 3] : new Vector3(1e3f);
            (_lineX[j], _lineY[j], _lineZ[j]) = (p.X, p.Y, p.Z);
        }
        var most = Vector256.Create(room * room);
        for (var i = 3; i < a.N - 2; i++)
            for (var from = 0; from < n; from += 8)
            {
                var x = Vector256.Create(_lineX, from) - Vector256.Create(a.P[i].X);
                var y = Vector256.Create(_lineY, from) - Vector256.Create(a.P[i].Y);
                var z = Vector256.Create(_lineZ, from) - Vector256.Create(a.P[i].Z);
                var near = Vector256.LessThan(x * x + y * y + z * z, most).ExtractMostSignificantBits();
                for (; near != 0; near &= near - 1)
                {
                    var at = from + BitOperations.TrailingZeroCount(near);
                    var j = at + 3;
                    var d = b.P[j] - a.P[i];
                    var l = d.LengthSquared();
                    if (l >= room * room || l < 1e-12f) continue;
                    l = MathF.Sqrt(l);
                    d *= (room - l) * 0.3f / l;
                    a.P[i] -= d;
                    b.P[j] += d;
                    (_lineX[at], _lineY[at], _lineZ[at]) = (b.P[j].X, b.P[j].Y, b.P[j].Z);
                    a.Held[i] = b.Held[j] = true;
                }
            }
    }
    private float[] _lineX = Array.Empty<float>(), _lineY = Array.Empty<float>(), _lineZ = Array.Empty<float>();

    // La cadena de una por delante o por detras de la chapa de otra, segun el orden
    private void Over(Plate chain, Plate wall, int side)
    {
        var back = Quaternion.Conjugate(wall.Q);
        var normal = Turn(Vector3.UnitX, wall.Q) * side;
        var room = wall.Half.X + _bead;
        for (var i = 3; i < chain.N - 2; i++)
        {
            // Las del agujero van metidas entre las dos chapas
            if (Math.Abs(i - chain.Bead) < 2 + chain.Wide) continue;
            var at = Turn(chain.P[i] - wall.X, back);
            float y = (at.Y - wall.Hole.Y) / wall.Half.Y, z = at.Z / wall.Half.Z;
            if (y * y * y * y + z * z * z * z > 1) continue;
            var deep = room - at.X * side;
            if (deep <= 0 || deep > Lost) continue;
            var arm = chain.P[i] - wall.X;
            var push = normal * (MathF.Min(deep, 0.0004f) * 0.6f / (1 / BeadMass + Weight(wall, arm, normal)));
            chain.P[i] += push / BeadMass;
            Push(wall, arm, -push);
            chain.Held[i] = true;
        }
    }

    // La chapa b va delante de la a, en el orden en que estan ensartadas
    private void Apart(Plate a, Plate b)
    {
        var facing = Against(b, a, 1) | Against(a, b, -1);
        if (facing) return;
        // Separadas de lado tambien guardan el orden: si no, al juntarse otra vez una pasaba a traves de la otra
        var normal = Turn(Vector3.UnitX, a.Q) + Turn(Vector3.UnitX, b.Q);
        var l = normal.Length();
        if (l < 0.5f) return;
        normal /= l;
        var off = a.Half.X + b.Half.X + _thick - Vector3.Dot(b.X - a.X, normal);
        if (off <= 0) return;
        normal *= MathF.Min(off, 0.0003f * _size) * 0.3f;
        a.X -= normal;
        b.X += normal;
    }

    // Dice si se tapan
    private bool Against(Plate a, Plate wall, int side)
    {
        var back = Quaternion.Conjugate(wall.Q);
        var normal = Turn(Vector3.UnitX, wall.Q) * side;
        var room = a.Half.X + wall.Half.X + _thick;
        var facing = false;
        foreach (var corner in a.Rim)
        {
            var arm = Turn(corner, a.Q);
            var at = Turn(a.X + arm - wall.X, back);
            float y = (at.Y - wall.Hole.Y) / wall.Half.Y, z = at.Z / wall.Half.Z;
            // Chapa redondeada
            if (y * y * y * y + z * z * z * z > 1) continue;
            facing = true;
            var deep = room - at.X * side;
            if (deep <= 0 || deep > Lost) continue;
            var other = arm + a.X - wall.X;
            float wa = Weight(a, arm, normal), wb = Weight(wall, other, normal);
            // Si se ha colado mucho, sale poco a poco y sin latigazo
            var push = normal * (MathF.Min(deep, 0.0004f) * 0.6f / (wa + wb));
            Push(a, arm, push);
            Push(wall, other, -push);
            a.Rubs = wall.Rubs = true;
        }
        return facing;
    }

    private void Collide(Quaternion weapon)
    {
        if (Obstacles.Count == 0) return;
        var back = Quaternion.Conjugate(weapon);
        foreach (var t in _tags)
        {
            if (!t.On) continue;
            for (var i = 1; i < t.N; i++)
            {
                if (!Deep(Turn(t.P[i], back) + Offset, _bead, out var n, out var deep)) continue;
                t.P[i] += Turn(n, weapon) * deep;
                t.Held[i] = true;
            }
            foreach (var corner in t.Rim)
            {
                var arm = Turn(corner, t.Q);
                if (!Deep(Turn(t.X + arm, back) + Offset, t.Half.X, out var n, out var deep)) continue;
                n = Turn(n, weapon);
                Push(t, arm, n * (deep * 0.8f / Weight(t, arm, n)));
                t.Touched = true;
                t.Out = n;
            }
        }
    }

    // La cadena se resiste a retorcerse: sin esto, en un giro rapido se daban todas la vuelta a la vez y la de atras
    // aparecia delante. Es un muelle y no un tope, para que el arma y la mano puedan con el
    private void Untwist(Plate t, Quaternion weapon)
    {
        if (_together < 2) return;
        var up = t.Root - At(t);
        var l = up.Length();
        if (l < 1e-5f) return;
        up /= l;
        // Hacia donde miraria una cadena sin retorcer: como al colgarla, llevado por el camino mas corto hasta donde cuelga ahora.
        // Asi hay una cara buena este donde este el soporte, y no solo cuando esta en un costado
        Vector3 was = Turn(_hungUp, weapon), front = Turn(_hungFace, weapon);
        var same = 1 + Vector3.Dot(was, up);
        if (same < 0.15f) return;                // justo al reves de como colgaba: cualquiera vale
        front -= (was + up) * (Vector3.Dot(front, up) / same);
        var clear = MathF.Min(1, same);
        var face = Turn(Vector3.UnitX, t.Q);
        var angle = MathF.Atan2(Vector3.Dot(Vector3.Cross(face, front), up), Vector3.Dot(face, front));
        var over = MathF.Abs(angle) - 0.5f;
        if (over <= 0) return;
        var spin = Vector3.Dot(t.W, up);
        t.W += up * ((MathF.Sign(angle) * MathF.Min(over, 1.2f) * Twist * clear - spin * 14) * Step);
    }

    // Van en la misma argolla: si una se aleja de las demas, tiran de ella. Separadas acababan cruzandose
    private void Gather()
    {
        for (var i = 0; i < _tags.Length; i++)
            for (var j = i + 1; j < _tags.Length; j++)
            {
                Plate a = _tags[i], b = _tags[j];
                if (!a.On || !b.On) continue;
                var d = b.X - a.X;
                var l = d.Length();
                var far = l - 0.014f * _size;
                if (far <= 0) continue;
                d *= MathF.Min(far * Bond, 5 * _size) * Step / l;
                // Y se frena lo que una se mueve respecto a la otra
                d += (b.V - a.V) * (3 * Step);
                a.V += d;
                b.V -= d;
            }
    }

    private Vector3 _hungUp = Vector3.UnitZ, _hungFace = Vector3.UnitX;   // recien colgadas: hacia la argolla y hacia donde miran, vistas desde el arma

    private void Remember(Quaternion weapon)
    {
        Vector3 up = Vector3.Zero, face = Vector3.Zero;
        foreach (var t in _tags)
        {
            if (!t.On) continue;
            up += Vector3.Normalize(t.Root - At(t));
            face += Turn(Vector3.UnitX, t.Q);
        }
        if (up.LengthSquared() < 0.01f) return;
        up = Vector3.Normalize(up);
        face -= up * Vector3.Dot(face, up);
        if (face.LengthSquared() < 0.01f) return;
        var back = Quaternion.Conjugate(weapon);
        (_hungUp, _hungFace) = (Turn(up, back), Turn(Vector3.Normalize(face), back));
    }

    // Por encima de la argolla y hacia el arma no hay sitio: por ahi saltaban al otro lado
    private void Bar(Quaternion weapon)
    {
        var front = Turn(Front, weapon);
        var high = Vector3.Dot(front, Down);
        if (high < -0.5f) return;
        foreach (var t in _tags)
        {
            if (!t.On) continue;
            var into = -Vector3.Dot(t.X, front);
            var above = -Vector3.Dot(t.X, Down);
            if (into <= 0 || above <= 0) continue;
            t.X += front * MathF.Min(into, 0.0006f * _size);
            t.Touched = true;
            t.Out = front;
        }
    }

    // Antes de mover nada. Apoyada en la mano, la chapa se frena: la tela no rebota
    private void Lean(Plate t)
    {
        t.Leans = false;
        if (_touchable == 0) return;
        for (var i = 1; i < t.N; i++)
            if (Touch(t.P[i], _bead, true, out var give))
            {
                t.Old[i] = Vector3.Lerp(t.Old[i], t.P[i], Cloth);
                t.P[i] += give * (Step * Step);
            }
        Vector3 move = Vector3.Zero, spin = Vector3.Zero;
        var count = 0;
        foreach (var corner in t.Rim)
        {
            var arm = Turn(corner, t.Q);
            if (!Touch(t.X + arm, t.Half.X, false, out var give)) continue;
            move += give;
            spin += Vector3.Cross(arm, give);
            count++;
        }
        if (count == 0) return;
        t.Leans = true;
        var share = 1f / MathF.Max(count, 3);
        t.V += move * (share * Step);
        t.W += Turn(Turn(spin, Quaternion.Conjugate(t.Q)) * t.InvI, t.Q) * (share * Step * TagMass);
    }

    // Una vez por paso: donde esta cada dedo, y solo los que quedan cerca
    private void PlaceHands(Quaternion weapon)
    {
        _touchable = 0;
        var reach = Reach;
        foreach (var f in Hands)
        {
            if (_touchable == _hand.Length) break;
            Vector3 a = Turn(f.A - Offset, weapon), b = Turn(f.B - Offset, weapon);
            if (Closest(a, b, Vector3.Zero).Length() > reach + f.R) continue;
            // Si la mano tapa el soporte, las cadenas salen de dentro de ella y no pueden chocar
            _hand[_touchable++] = (a, b, f.R, Closest(a, b, Vector3.Zero).Length() < f.R + 0.003f);
        }
    }
    private readonly (Vector3 A, Vector3 B, float R, bool Covers)[] _hand = new (Vector3, Vector3, float, bool)[20];
    private Finger[] _handsAt = Array.Empty<Finger>();
    private int _touchable;

    private bool HandsMoved()
    {
        if (_handsAt.Length != Hands.Length) return true;
        for (var i = 0; i < Hands.Length; i++)
            if ((Vector3.DistanceSquared(Hands[i].A, _handsAt[i].A) > 1e-6f || Vector3.DistanceSquared(Hands[i].B, _handsAt[i].B) > 1e-6f)
                && Vector3.Distance(Closest(Hands[i].A, Hands[i].B, Offset), Offset) < Reach + Hands[i].R) return true;
        return false;
    }

    // La mano es blanda: empuja como un muelle, mas cuanto mas se hunde, y contra el arma o la cadena tensa cede ella.
    // Con un empujon rigido, una chapa pillada entre el brazo y el arma rebotaba de uno a otro sin parar.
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
            var l = away.Length();
            if (radius + f.R - l <= worst || l < 1e-5f) continue;
            worst = radius + f.R - l;
            push = away * (MathF.Min(worst * Flesh, 12) / l);
        }
        return worst > 0;
    }

    private static Vector3 Closest(Vector3 a, Vector3 b, Vector3 p)
    {
        var d = b - a;
        var l = d.LengthSquared();
        return l < 1e-10f ? a : a + d * Math.Clamp(Vector3.Dot(p - a, d) / l, 0, 1);
    }

    private bool Deep(Vector3 p, float radius, out Vector3 normal, out float deep)
    {
        normal = Vector3.Zero;
        deep = 0;
        foreach (var o in Obstacles)
        {
            var back = Quaternion.Conjugate(o.Rotation);
            var q = Turn(p - o.Position, back) / o.Scale;
            var d = radius - o.Shape.Distance(q) * o.Scale;
            if (d <= deep) continue;
            var n = o.Shape.Normal(q);
            if (n == Vector3.Zero) continue;
            normal = Turn(n, o.Rotation);
            deep = d;
        }
        return deep > 0;
    }

    // Sustituye a otro que ya colgaba: lo que se ve va de una postura a la otra, sin salto
    public void Follow(Bunch old)
    {
        if (!old._started || !old.Fine()) return;
        for (var i = 0; i < _tags.Length; i++)
        {
            _was[i] = _tags[i].On && old._tags[i].On && _tags[i].N == old._tags[i].N ? (Vector3[])old.BeadAt[i].Clone() : null;
            _wasAt[i] = old.TagAt[i];
            _wasTurn[i] = old.TagTurn[i];
        }
        _blend = 1;
        Show();
    }

    // Volver a colgarlas las dejaria donde ya estan: no hacia falta
    public bool Same(Bunch fresh)
    {
        for (var i = 0; i < _tags.Length; i++)
        {
            if (_tags[i].On != fresh._tags[i].On) return false;
            if (_tags[i].On && (Vector3.Distance(TagAt[i], fresh.TagAt[i]) > 0.012f * _size || MathF.Abs(Quaternion.Dot(TagTurn[i], fresh.TagTurn[i])) < 0.9f)) return false;
        }
        _caught = 0;
        return true;
    }
    private readonly Vector3[][] _was;
    private readonly Vector3[] _wasAt;
    private readonly Quaternion[] _wasTurn;
    private float _blend;                        // de 1, como estaba el otro, a 0

    private void Blend()
    {
        var old = _blend * _blend * (3 - 2 * _blend);
        for (var i = 0; i < _tags.Length; i++)
        {
            if (_was[i] == null) continue;
            var hole = new Vector3(0, 0, _tags[i].Hole.Z);
            var to = TagAt[i] + Turn(hole, TagTurn[i]);
            var from = _wasAt[i] + Turn(hole, _wasTurn[i]);
            TagTurn[i] = Quaternion.Normalize(Quaternion.Slerp(TagTurn[i], _wasTurn[i], old));
            TagAt[i] = Vector3.Lerp(to, from, old) - Turn(hole, TagTurn[i]);
            for (var k = 0; k < _tags[i].N; k++) BeadAt[i][k] = Vector3.Lerp(BeadAt[i][k], _was[i][k], old);
        }
    }

    private void Show()
    {
        var back = Quaternion.Conjugate(_weapon);
        for (var i = 0; i < _tags.Length; i++)
        {
            var t = _tags[i];
            for (var k = 0; k < t.N; k++) BeadAt[i][k] = Turn(t.P[k], back);
            TagTurn[i] = Quaternion.Normalize(back * t.Q);
            // El centro del dibujo no es el de gravedad
            TagAt[i] = Turn(t.X + Turn(new Vector3(0, t.Hole.Y, 0), t.Q), back);
        }
        if (_blend > 0) Blend();
    }

    private static float Weight(Plate t, Vector3 arm, Vector3 n)
    {
        var c = Turn(Vector3.Cross(arm, n), Quaternion.Conjugate(t.Q));
        return 1 / TagMass + Vector3.Dot(c * c, t.InvI);
    }

    private static void Push(Plate t, Vector3 arm, Vector3 push)
    {
        t.X += push / TagMass;
        var c = Turn(Vector3.Cross(arm, push), Quaternion.Conjugate(t.Q)) * t.InvI;
        t.Q = Turned(t.Q, Turn(c, t.Q));
    }

    // Vector3.Transform redondea a cero los numeros muy pequenos, y los empujones de cada paso lo son:
    // con ella las chapas se quedaban torcidas en el aire
    private static Vector3 Turn(Vector3 v, Quaternion q)
    {
        var axis = new Vector3(q.X, q.Y, q.Z);
        var t = Vector3.Cross(axis, v) * 2;
        return v + t * q.W + Vector3.Cross(axis, t);
    }

    private static Quaternion Turned(Quaternion q, Vector3 by) =>
        Quaternion.Normalize(q + new Quaternion(by * 0.5f, 0) * q);

    private static Vector3 Limit(Vector3 v, float most)
    {
        var l = v.Length();
        return l > most ? v * (most / l) : v;
    }

    private static Vector3 Across(Vector3 v) =>
        Vector3.Normalize(Vector3.Cross(v, MathF.Abs(v.X) < 0.7f ? Vector3.UnitX : Vector3.UnitZ));

    // Giro que lleva X a front y Z a up, que ya son perpendiculares
    private static Quaternion Facing(Vector3 front, Vector3 up)
    {
        var side = Vector3.Cross(up, front);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(
            front.X, front.Y, front.Z, 0, side.X, side.Y, side.Z, 0, up.X, up.Y, up.Z, 0, 0, 0, 0, 1)));
    }
}
