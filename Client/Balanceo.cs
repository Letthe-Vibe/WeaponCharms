using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using NQ = System.Numerics.Quaternion;
using NV = System.Numerics.Vector3;

namespace WeaponCharms.Client;

// Cada fotograma mueve los llaveros que cuelgan de un arma visible
public class SwingDriver : MonoBehaviour
{
    private readonly Dictionary<IntPtr, Hanging> _hanging = new();
    private int _errors, _logged;
    private float _idle;

    public SwingDriver(IntPtr ptr) : base(ptr) { }

    // Despues de que el juego haya movido el arma
    public void LateUpdate()
    {
        Scan.Steady = true;
        try { Swing(); }
        finally { Scan.Steady = false; }
    }

    private void Swing()
    {
        Loose.Step();
        if (_errors >= 5) return;
        try
        {
            Tags.Look();
            DressedTag.Sweep();
            HangingTags.Late();
            Hanging.Late();
            Bodies.Step();
            _idle -= Time.deltaTime;
            var prepare = _idle <= 0;
            if (prepare) _idle = 0.25f;
            var bones = Plugin.Bones;
            for (var i = bones.Count - 1; i >= 0; i--)
            {
                var bone = bones[i];
                if (bone == null)
                {
                    bones.RemoveAt(i);
                    continue;
                }
                // Las copias para iconos ya estan colocadas: no se mueven
                if (Plugin.IsPhoto(bone))
                {
                    _hanging.Remove(bone.Pointer);
                    continue;
                }
                var guest = Plugin.GuestOf(bone);
                if (guest is { Far: true })
                {
                    if (_hanging.TryGetValue(bone.Pointer, out var away)) away.Pause();
                    continue;
                }
                var seen = bone.gameObject.activeInHierarchy;
                _hanging.TryGetValue(bone.Pointer, out var h);
                var charm = bone.childCount > 0 ? bone.GetChild(0) : null;
                var tags = Tags.Any(bone);
                if (h != null && (h.Bone == null || !h.OnWeapon || (seen || charm != null || tags) && !h.Holds(charm)))
                {
                    h.Release();
                    _hanging.Remove(bone.Pointer);
                    h = null;
                }
                if (charm == null && !tags || !seen && !prepare)
                {
                    h?.Pause();
                    continue;
                }
                if (h == null)
                {
                    if (!tags) Loose.ForPhoto(charm);
                    h = tags ? HangingTags.Create(bone) : Hanging.Create(bone, charm);
                    if (h == null) continue;
                    h.Guest = guest != null;
                    _hanging[bone.Pointer] = h;
                }
                try
                {
                    if (seen) h.Update(Time.deltaTime);
                    else
                    {
                        // Arma guardada: se adelanta el trabajo para cuando la saques
                        h.Pause();
                        h.Prepare();
                    }
                }
                catch (Exception e)
                {
                    // Solo se olvida este llavero; en el siguiente fotograma empieza de nuevo
                    _hanging.Remove(bone.Pointer);
                    if (h is HangingTags) HangingTags.Failed();
                    else h.Hide(false);
                    if (_logged++ < 5) Plugin.L.LogError(e);
                }
            }
            if (_hanging.Count > bones.Count) Clean();
        }
        catch (Exception e)
        {
            Plugin.L.LogError(e);
            if (++_errors == 5) Plugin.L.LogWarning("Balanceo desactivado por errores repetidos");
        }
    }

    internal static void Settle(Transform bone, bool now)
    {
        if (Tags.Any(bone)) HangingTags.ForPhoto(bone, now);
        else if (bone.childCount > 0) Hanging.Create(bone, bone.GetChild(0))?.Settle(now);
    }

    private static SwingDriver _me;

    public void Awake() => _me = this;

    // Un disparo con esta arma. Dice cuantos charms lo han notado
    internal static int Shot(string weapon, float strength)
    {
        var count = 0;
        if (_me == null || !Plugin.Swing.Value) return 0;
        foreach (var h in _me._hanging.Values)
            if (h.Bone != null && h.Bone.gameObject.activeInHierarchy && Plugin.MountAt(h.Bone)?.ItemId == weapon)
            {
                h.Shot(strength);
                count++;
            }
        return count;
    }

    private void Clean()
    {
        var dead = new List<IntPtr>();
        foreach (var (key, h) in _hanging)
            if (h.Bone == null)
            {
                h.Release();
                dead.Add(key);
            }
        foreach (var key in dead) _hanging.Remove(key);
    }
}

internal class Hanging
{
    internal Transform Bone;
    internal bool Guest;                 // la lleva un PMC
    private Transform _charm;
    protected Transform _weapon;
    private Transform[] _pieces;
    private NQ[] _restLocal;             // giro original de cada pieza respecto a la anterior
    protected ISwing _chain;
    private Chain _figure;               // la misma, si es un charm
    private (NV[] Joints, NV Center, NV Half, string Name) _mould;     // las medidas del charm
    private Task _starting;              // se esta colgando en otro hilo: hasta que acabe no se toca la cadena
    private float _startedFor;
    private bool _atOnce;
    private NV _lastAnchor;
    protected float _size;
    private NQ _frame = NQ.Identity;     // de los ejes del modelo a los del punto del que cuelga
    protected bool _still = true;
    protected float _look;
    protected Body _body;
    protected Transform _magazine;
    private string _key, _bodyKey, _bodyGun;
    protected Renderer[] _drawn;
    protected bool _hidden;
    protected bool _patient;             // puede esperar a que la forma del arma se calcule en segundo plano
    private bool _met, _placing;
    private int _same, _waited, _lost;
    private Hands _hands;
    private Finger[] _fingers;
    private float _handsLook;

    internal virtual bool Holds(Transform charm) => charm != null && _charm != null && charm.Pointer == _charm.Pointer;

    // El juego reutiliza los soportes: puede haber pasado a otra arma con el mismo llavero
    internal virtual bool OnWeapon => _weapon != null && Bone.IsChildOf(_weapon);

    // De cada pieza cuelga la siguiente. De la figura ya no cuelga nada: lo que lleve dentro es parte de ella
    internal static Transform Next(Transform piece) => piece.name == "FIGURA" || piece.childCount == 0 ? null : piece.GetChild(0);

    internal static Hanging Create(Transform bone, Transform charm)
    {
        var model = charm.Find("modelo");
        var piece = model == null ? null : model.Find("ANILLA");
        // Sin arma (por ejemplo, al inspeccionar solo el soporte) se queda quieto
        var weapon = Frame(bone);
        if (piece == null || weapon == null) return null;
        var pieces = new List<Transform>();
        while (piece != null)
        {
            pieces.Add(piece);
            piece = Next(piece);
        }
        if (pieces.Count < 3) return null;
        var h = new Hanging { Bone = bone, _charm = charm, _weapon = weapon, _patient = true, _pieces = pieces.ToArray(), _restLocal = new NQ[pieces.Count] };
        for (var i = 0; i < h._pieces.Length; i++) h._restLocal[i] = NQ.Identity;
        // El juego reutiliza los modelos: puede venir con la postura de una foto
        h._drawn = charm.GetComponentsInChildren<Renderer>(true);
        h.Rest();
        h.Draw(true);
        return h;
    }

    protected static Transform Frame(Transform bone)
    {
        var weapon = bone.parent;
        while (weapon != null && weapon.name != AttachPatch.Frame) weapon = weapon.parent;
        return weapon;
    }

    // Donde esta la anilla en el modelo: el centro del agujero de la argolla. Al moverse, se aparta de ahi
    protected static readonly Vector3 Home = new(Holder.HoleAt.X, Holder.HoleAt.Y, Holder.HoleAt.Z);
    protected virtual Vector3 HomeAt => _pieces[0].parent.TransformPoint(Home);

    protected virtual void Build()
    {
        Rest();
        _size = Size();
        var joints = new NV[_pieces.Length];
        for (var i = 0; i < joints.Length; i++) joints[i] = Local(_pieces[i].position);
        var figure = _pieces[^1];
        var mesh = figure.GetComponent<MeshFilter>().sharedMesh;
        var box = mesh.bounds;
        var center = Local(figure.TransformPoint(box.center));
        _frame = NQ.Normalize(N(Quaternion.Inverse(Bone.rotation) * _pieces[0].parent.rotation));
        _mould = (joints, center, N(box.extents) * _size, $"{_charm.name} {mesh.name} {mesh.vertexCount}");
        _starting = null;
        _chain = _figure = Cast();
        _look = 0;
    }

    private Chain Cast() => new(_mould.Joints, _mould.Center, _mould.Half, 0.00114f * _size, _frame, _size)
        { Offset = _mould.Joints[0], Solid = Plugin.Collide.Value, FigureWeight = Plugin.Figure.Value };

    // El tamano lo pone el punto del soporte y lo hereda todo lo que cuelga de el
    protected float Size() => Bone.lossyScale.x / Mathf.Max(1e-4f, _weapon.lossyScale.x);

    // Todo se calcula visto desde el soporte, que puede estar girado, y con las medidas del arma
    protected NV Local(Vector3 world) => N(Quaternion.Inverse(Bone.rotation) * (world - Bone.position)) / Mathf.Max(0.01f, Mathf.Abs(_weapon.lossyScale.x));

    internal virtual void Update(float dt)
    {
        if (!Plugin.Swing.Value)
        {
            Pause();
            return;
        }
        if (_chain == null || Mathf.Abs(_size - Size()) > 1e-4f) Build();
        if (_starting != null)
        {
            _startedFor += dt;
            if (!_starting.IsCompleted)
            {
                Hide(true);
                return;
            }
            var done = _starting;
            _starting = null;
            if (done.IsFaulted) throw done.Exception;
            dt = MathF.Min(_startedFor, 0.3f);
        }
        // Al cambiar la posicion con F12 cambia el punto del que cuelga
        var home = HomeAt;
        _chain.Offset = Local(home);
        _chain.Inertia = Mathf.Clamp(Plugin.Force.Value, 0f, 4f);
        _chain.Gravity = Mathf.Clamp(Plugin.Weight.Value, 0.5f, 30f);
        Tune();
        _chain.Damping = Mathf.Clamp(Plugin.Brake.Value, 0f, 20f);

        if (!Meet())
        {
            Hide(true);
            return;
        }
        // Al soltar el soporte en su sitio, la forma nueva se necesita ya
        if (_placing && !MenuDriver.Placing)
        {
            FindNow();
            // Pasa de golpe a otro sitio: empieza ya quieto, sin el latigazo del salto
            _chain.Reset();
            _atOnce = true;
        }
        _placing = MenuDriver.Placing;
        _look -= dt;
        if (_look <= 0) FindBody();
        Obstacles();
        Grip(dt);

        var scale = Mathf.Max(0.01f, Mathf.Abs(_weapon.lossyScale.x));
        Move(N(home) / scale, N(Bone.rotation), dt);
        _still = false;
        Hide(_starting != null);
    }

    protected virtual void Tune()
    {
        _figure.Solid = Plugin.Collide.Value;
        _figure.FigureWeight = Plugin.Figure.Value;
    }

    protected virtual void Move(NV anchor, NQ turn, float dt)
    {
        var jump = NV.Distance(anchor, _lastAnchor) > 1;
        _lastAnchor = anchor;
        if (_figure.Ready && !jump && dt <= 0.5f || _atOnce)
        {
            _atOnce = false;
            Show(_figure.Update(anchor, turn, dt), _figure.Shift);
            return;
        }
        // Colgarlo desde cero, en otro hilo: se deja de ver uno o dos fotogramas en vez de parar el juego
        var chain = _figure;
        chain.Reset();
        _startedFor = 0;
        _starting = Task.Run(() => { chain.Update(anchor, turn, 1 / 60f); });
        Foresee();
    }

    protected void Obstacles()
    {
        _chain.Obstacles.Clear();
        if (Plugin.Collide.Value && _body != null)
        {
            _chain.Obstacles.Add(Put(_body.Fixed, new Pose { Rotation = NQ.Identity }));
            if (_body.Magazine != null && _magazine != null && _magazine.gameObject.activeInHierarchy)
                _chain.Obstacles.Add(Put(_body.Magazine, Pose.Moved(_body.MagazineAt, Bodies.Where(_magazine, _weapon))));
        }
    }

    private void Show(NQ[] turns, NV moved)
    {
        // Los giros vienen respecto al soporte; cada pieza necesita el suyo respecto a la anterior
        var last = NQ.Identity;
        for (var i = 0; i < _pieces.Length; i++)
        {
            _pieces[i].localRotation = U(NQ.Conjugate(_frame) * NQ.Conjugate(last) * turns[i] * _frame * _restLocal[i]);
            last = turns[i];
        }
        var shift = NV.Transform(moved, NQ.Conjugate(_frame)) / _size;
        _pieces[0].localPosition = Home + new Vector3(shift.X, shift.Y, shift.Z);
    }

    // Una postura quieta ya calculada
    private sealed record Calm(NQ[] Turns, NV Shift);

    private static readonly Dictionary<string, Task<Calm>> Known = new();
    private static readonly List<Hanging> Waiting = new();
    private string _posed;
    private int _tries;

    // Para la foto del icono: lo deja ya colgando y quieto. El juego monta la copia pieza a pieza y avisa varias veces:
    // hasta que va a hacer la foto (now) solo se encarga, y se calcula una vez
    internal void Settle(bool now)
    {
        Waiting.RemoveAll(w => w.Bone == null || w.Bone.Pointer == Bone.Pointer);
        if (!Calmed(now)) Waiting.Add(this);
    }

    // Lo que quedo encargado y no ha llegado a tener foto
    internal static void Late()
    {
        for (var i = Waiting.Count - 1; i >= 0; i--)
        {
            var w = Waiting[i];
            try
            {
                if (w.Bone != null && w._charm != null && w._charm.parent == w.Bone && w.OnWeapon && Plugin.IsPhoto(w.Bone) && !w.Calmed(false)) continue;
            }
            catch (Exception e) { Plugin.L.LogError(e); }
            Waiting.RemoveAt(i);
        }
    }

    private bool Calmed(bool now)
    {
        if (_figure == null) Build();
        var body = "-";
        if (Plugin.Collide.Value)
        {
            var center = N(_weapon.InverseTransformPoint(Bone.position));
            var key = KeyAt(center, out _, out _);
            _body = now ? Bodies.Now(key, _weapon, center, _figure.Reach, true) : Bodies.Find(key);
            // Con la forma del arma aun sin calcular no merece la pena adelantar nada
            if (_body == null && !now && _tries++ < 60) return false;
            _magazine = _body?.Magazine == null ? null : Bodies.Magazine(_weapon);
            if (_body != null) body = key;
        }
        Obstacles();
        var mount = NQ.Normalize(N(Quaternion.Inverse(_weapon.rotation) * Bone.rotation));
        var posture = Posture(mount, body);
        if (_posed == posture) return true;
        var task = Hung(posture, mount);
        if (!now && !task.IsCompleted) return false;
        var calm = task.GetAwaiter().GetResult();
        _posed = posture;
        Show(calm.Turns, calm.Shift);
        return true;
    }

    private string Posture(NQ mount, string body) =>
        $"{_mould.Name} {_mould.Joints.Length} {_mould.Half:F3} {_size:F3} {mount.X:F3} {mount.Y:F3} {mount.Z:F3} {mount.W:F3} {Plugin.Collide.Value} {Plugin.Figure.Value:F2} {_body?.Redone} {body}";

    private Task<Calm> Hung(string key, NQ mount)
    {
        if (Known.TryGetValue(key, out var calm) && !calm.IsFaulted) return calm;
        if (Known.Count > 60) Known.Clear();
        // Una cadena aparte, que nadie mas toca
        var chain = Cast();
        chain.Obstacles.AddRange(_chain.Obstacles);
        return Known[key] = Task.Run(() =>
        {
            var turns = chain.Settle(mount);
            return new Calm(turns, chain.Shift);
        });
    }

    // El juego va a querer un icono nuevo del arma: su postura se adelanta ya
    private void Foresee()
    {
        if (_body == null || Guest) return;
        var mount = NQ.Normalize(N(Quaternion.Inverse(_weapon.rotation) * Bone.rotation));
        Hung(Posture(mount, KeyAt(N(_weapon.InverseTransformPoint(Bone.position)), out _, out _)), mount);
    }

    protected string KeyAt(NV center, out string gun, out bool loaded)
    {
        var (outline, magazine) = Plugin.Outline(Bone, _weapon);
        gun = Bodies.Key(outline, center, _chain.Reach);
        loaded = magazine != null;
        return gun + " " + magazine;
    }

    // La forma del arma alrededor del soporte. Mientras se calcula una nueva, sigue valiendo la anterior
    private void FindBody()
    {
        _look = 0.5f;
        // Mientras se coloca con el raton cambia sin parar: vamos detras, con la ultima que haya
        if (MenuDriver.Placing) _look = 0.1f;
        var center = N(_weapon.InverseTransformPoint(Bone.position));
        var key = KeyAt(center, out var gun, out var loaded);
        // Al recargar el arma se queda un momento sin cargador: el resto no cambia
        if (!loaded && _body != null && gun == _bodyGun)
        {
            _magazine = null;
            return;
        }
        if (key != _key && !MenuDriver.Placing)
        {
            // Esperamos a verlo dos veces igual, por si el soporte aun se esta moviendo
            _key = key;
            _look = 0.1f;
            return;
        }
        _key = key;
        var again = key == _bodyKey;
        if (again)
        {
            // El cargador nuevo es otro objeto aunque sea del mismo tipo
            if (_body.Magazine != null) _magazine = Bodies.Magazine(_weapon);
            // Otro llavero de la misma arma pudo haberla mejorado
            var last = Bodies.Find(key);
            if (last != null && last != _body)
            {
                Use(key, gun, last);
                return;
            }
            if (!Bodies.Worse(_body, _weapon, center, _chain.Reach)) return;
            _look = 0.1f;
        }
        var body = Bodies.Get(key, _weapon, center, _chain.Reach, again, Guest);
        if (body == null) _look = 0.1f;
        else if (body != _body) Use(key, gun, body);
    }

    private void Use(string key, string gun, Body body)
    {
        _body = body;
        _bodyKey = _key = key;
        _bodyGun = gun;
        if (!Guest) Bodies.Own(key);
        _chain.Unstick();
        _magazine = body.Magazine == null ? null : Bodies.Magazine(_weapon);
    }

    // Con el arma guardada: deja encargada su forma en segundo plano
    internal virtual void Prepare()
    {
        if (!Plugin.Swing.Value || !Plugin.Collide.Value) return;
        if (_chain == null) Build();
        var center = N(_weapon.InverseTransformPoint(Bone.position));
        var key = KeyAt(center, out _, out _);
        if (key == _key) Bodies.Get(key, _weapon, center, _chain.Reach, false, Guest);
        _key = key;
    }

    // Recien aparecido: no se ensena hasta tener la forma del arma, y asi sale ya apoyado.
    // Son unos pocos fotogramas, los que tarda el juego en dejar el soporte en su sitio
    private bool Meet()
    {
        // El soporte de un PMC aun no tiene su sitio: ensenarlo ahora seria verlo saltar despues
        if (!_met && Guest && Plugin.GuestOf(Bone) is { State: MountState.None, Hopeless: false } && ++_lost < 1800) return false;
        if (_met || !Plugin.Collide.Value) return _met = true;
        var key = KeyAt(N(_weapon.InverseTransformPoint(Bone.position)), out _, out _);
        _same = key == _key ? _same + 1 : 0;
        _key = key;
        // Si ya se conoce, sale en el primer fotograma
        if ((Guest || _patient) && Bodies.Find(key) == null)
        {
            // La de un PMC se calcula en segundo plano, sin parar el juego; mientras, no se ve
            if (_same >= 2) Bodies.Get(key, _weapon, N(_weapon.InverseTransformPoint(Bone.position)), _chain.Reach, false, Guest);
            if (++_waited < (Guest ? 600 : 90)) return false;
            return _met = true;
        }
        if (Bodies.Find(key) == null && _same < 2 && ++_waited < 10) return false;
        _met = true;
        FindNow();
        return true;
    }

    private void FindNow()
    {
        var center = N(_weapon.InverseTransformPoint(Bone.position));
        var key = KeyAt(center, out var gun, out _);
        if (key == _bodyKey) return;
        // Si falla se sigue sin colision, como si el arma no estuviera
        var body = Bodies.Now(key, _weapon, center, _chain.Reach, false);
        if (body != null) Use(key, gun, body);
    }

    // Las manos de quien lleva el arma. De un PMC, solo de cerca: de lejos no se distinguen
    private const float SeeHands = 8;

    private void Grip(float dt)
    {
        _handsLook -= dt;
        if (_handsLook <= 0)
        {
            _handsLook = 0.5f;
            var player = Plugin.Collide.Value ? Stow.Carrier(Plugin.MountAt(Bone)?.Item) : null;
            if (player != null && Guest && Camera.main is { } camera && (camera.transform.position - Bone.position).sqrMagnitude > SeeHands * SeeHands) player = null;
            if (_hands != null && !_hands.Fits(player)) LetGo();
            if (_hands == null && player != null) _hands = Hands.Of(player, _weapon, Bone);
        }
        if (_hands == null)
        {
            _chain.Hands = Array.Empty<Finger>();
            return;
        }
        var turn = N(Quaternion.Inverse(Bone.rotation) * _weapon.rotation);
        _chain.Hands = _hands.Seen(Local(_weapon.position), turn, ref _fingers);
    }

    private void LetGo()
    {
        _hands?.Drop();
        _hands = null;
        if (_chain != null) _chain.Hands = Array.Empty<Finger>();
    }

    internal void Shot(float strength)
    {
        if (_chain == null || _still || _hidden) return;
        // El golpe va en los ejes del arma; el soporte puede estar girado
        var kick = WeaponCharms.Client.Shot.Kick(strength, UnityEngine.Random.Range(-1f, 1f), UnityEngine.Random.Range(-1f, 1f));
        // Hacia fuera del lado en el que esta, no contra el arma
        var outward = _weapon.InverseTransformDirection(-Bone.right).x;
        if (outward > 0) kick.X = -kick.X;
        var force = Mathf.Clamp(Plugin.Force.Value / 0.73f, 0, 2);
        _chain.Jolt(NV.Transform(kick * force, N(Quaternion.Inverse(Bone.rotation) * _weapon.rotation)));
    }

    internal void Hide(bool hide)
    {
        if (_hidden != hide) Draw(!hide);
    }

    protected virtual void Draw(bool visible)
    {
        _hidden = !visible;
        foreach (var part in _drawn)
            if (part != null) part.forceRenderingOff = !visible;
    }

    // Coloca una forma del arma en los ejes del soporte
    private Placed Put(Shape shape, Pose moved)
    {
        var turn = N(Quaternion.Inverse(Bone.rotation) * _weapon.rotation);
        return new Placed { Shape = shape, Position = Local(_weapon.position) + NV.Transform(moved.Position, turn), Rotation = NQ.Normalize(turn * moved.Rotation), Scale = 1 };
    }

    protected virtual void Rest()
    {
        for (var i = 0; i < _pieces.Length; i++)
            if (_pieces[i] != null) _pieces[i].localRotation = U(_restLocal[i]);
        if (_pieces[0] != null) _pieces[0].localPosition = Home;
    }

    internal void Pause()
    {
        Hide(false);
        if (_still) return;
        _still = true;
        // La que se esta colgando en otro hilo se abandona: la proxima vez se hace otra
        if (_starting != null) (_starting, _chain, _figure) = (null, null, null);
        LetGo();
        _handsLook = 0;
        _chain?.Reset();
        Rest();
    }

    // El llavero ya no cuelga de aqui: lo dejamos recto
    internal void Release()
    {
        _still = false;
        Pause();
    }

    protected static NV N(Vector3 v) => new(v.x, v.y, v.z);
    protected static NQ N(Quaternion q) => new(q.x, q.y, q.z, q.w);
    private static Quaternion U(NQ q) => new(q.X, q.Y, q.Z, q.W);
}
