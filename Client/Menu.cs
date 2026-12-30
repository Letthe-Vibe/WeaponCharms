using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using EFT.InputSystem;
using EFT.InventoryLogic;
using EFT.UI.WeaponModding;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using SPTushonka.Reflection.Il2Cpp;
using SPTushonka.Reflection.Patching;
using UnityEngine;
using NV = System.Numerics.Vector3;

namespace WeaponCharms.Client;

// Lee la superficie de un arma visible, una pieza por fotograma para no dar tirones
internal sealed class Scan
{
    private const int MaxStored = 3_000_000;     // esquinas guardadas entre armas
    private static readonly Dictionary<string, NV[]> Stored = new();
    private static int _stored;
    private static AssetBundleCreateRequest _request;
    private static Material _mat;
    internal static Material GhostMaterial { get; private set; }
    private static bool _broken;

    private readonly Queue<(MeshFilter Filter, string Path, bool Body)> _todo = new();
    private readonly Transform _frame;
    private readonly int _total;
    private readonly bool _folds;

    internal readonly Surface Surface = new();
    internal bool Done => _todo.Count == 0 || _broken;
    internal static bool Broken => _broken;
    internal int Percent => _total == 0 ? 100 : 100 * (_total - _todo.Count) / _total;
    internal Transform Frame => _frame;
    internal bool Alive => _frame != null;
    internal bool Gentle;                // reparte tambien lo que ya estaba leido

    internal Scan(Transform frame, Func<MeshFilter, string, bool> use = null, bool folds = false)
    {
        _folds = folds;
        _frame = frame;
        foreach (var piece in Pieces(frame))
            if (use == null || use(piece.Filter, piece.Path)) _todo.Enqueue(piece);
        _total = _todo.Count;
    }

    // Lo que se ve del arma, sin el soporte ni las versiones de lejos
    internal static List<(MeshFilter Filter, string Path, bool Body)> Pieces(Transform frame) => Pieces(frame, out _);

    // seen: el juego la esta dibujando. Un arma guardada tiene sus piezas ocultas, pero son las mismas
    internal static List<(MeshFilter Filter, string Path, bool Body)> Pieces(Transform frame, out bool seen)
    {
        var all = new List<(MeshFilter, string, bool)>();
        var drawn = new List<(MeshFilter, string, bool)>();
        foreach (var filter in frame.GetComponentsInChildren<MeshFilter>(true))
        {
            if (filter.sharedMesh == null) continue;
            var renderer = filter.GetComponent<MeshRenderer>();
            if (renderer == null) continue;
            var path = "";
            var body = true;
            var use = true;
            for (var t = filter.transform; t != null && t != frame; t = t.parent)
            {
                var name = t.name;
                if (name == AttachPatch.MountSlot || name == Ghost.Name || !t.gameObject.activeSelf) use = false;
                if (name.StartsWith("mod_")) body = false;
                path = name + "/" + path;
            }
            if (use && !Surface.IsFar(path + filter.sharedMesh.name))
            {
                all.Add((filter, path, body));
                if (renderer.enabled) drawn.Add((filter, path, body));
            }
        }
        seen = drawn.Count > 0 && drawn.Count * 2 >= all.Count;
        return seen ? drawn : all;
    }

    internal void Step()
    {
        if (Done || !Ready()) return;
        // Las piezas ya leidas antes salen casi gratis: seguimos hasta leer una nueva
        var done = 0;
        while (_todo.Count > 0)
        {
            var (filter, path, body) = _todo.Dequeue();
            var mesh = filter == null ? null : filter.sharedMesh;
            if (mesh == null || _frame == null) continue;
            var key = mesh.name + "|" + mesh.vertexCount;
            var known = Stored.TryGetValue(key, out var points);
            if (!known)
            {
                var data = Lector.Read(mesh, _mat, out var missing);
                points = missing > 0 ? Array.Empty<NV>() : System.Runtime.InteropServices.MemoryMarshal.Cast<float, NV>(data).ToArray();
                if (missing > 0) Plugin.L.LogWarning($"No se pudo leer {mesh.name}");
                if (_stored > MaxStored)
                {
                    Stored.Clear();
                    _stored = 0;
                }
                Stored[key] = points;
                _stored += points.Length;
            }
            if (points.Length > 0) Surface.Add(path, ToFrame(points, filter.transform), Surface.IsMoving(path, _folds), body);
            done += points.Length;
            if (!known || Gentle && done > 30000) return;
        }
    }

    // Todo de una vez, sin repartirlo entre fotogramas
    internal bool Finish()
    {
        // Pedir el paquete antes de tiempo obliga al juego a terminar de cargarlo
        if (!Ready() && !_broken && _request != null) _ = _request.assetBundle;
        if (!Ready()) return false;
        while (!Done) Step();
        return Alive;
    }

    private NV[] ToFrame(NV[] points, Transform from)
    {
        NV To(float x, float y, float z)
        {
            var p = _frame.InverseTransformPoint(from.TransformPoint(new Vector3(x, y, z)));
            return new NV(p.x, p.y, p.z);
        }
        var o = To(0, 0, 0);
        NV i = To(1, 0, 0) - o, j = To(0, 1, 0) - o, k = To(0, 0, 1) - o;
        var result = new NV[points.Length];
        for (var n = 0; n < points.Length; n++) result[n] = o + i * points[n].X + j * points[n].Y + k * points[n].Z;
        return result;
    }

    private static bool Ready()
    {
        if (_mat != null) return true;
        if (_broken) return false;
        _request ??= AssetBundle.LoadFromFileAsync(Path.Combine(Plugin.Folder, "lector.bundle"));
        if (!_request.isDone) return false;
        var bundle = _request.assetBundle;
        var shader = bundle == null ? null : bundle.LoadAsset("assets/lector/lector.shader")?.TryCast<Shader>();
        if (shader == null || !shader.isSupported)
        {
            _broken = true;
            Plugin.L.LogError("No se puede leer la superficie de las armas: falta lector.bundle o no es compatible");
            return false;
        }
        _mat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        // Sin el, el fantasma se ve como el charm normal
        var ghost = bundle.LoadAsset("assets/lector/fantasma.shader")?.TryCast<Shader>();
        if (ghost != null && ghost.isSupported) GhostMaterial = new Material(ghost) { hideFlags = HideFlags.HideAndDontSave };
        else Plugin.L.LogWarning("Falta el material del charm fantasma");
        return true;
    }
}

// El menu para colocar el soporte, dentro de la pantalla de modificar el arma
public class MenuDriver : MonoBehaviour
{
    private const float Turn = 15 * Mathf.Deg2Rad;
    private static readonly Color Good = new(0.25f, 1f, 0.3f), Bad = new(1f, 0.2f, 0.15f);

    internal static WeaponModdingScreen Screen;
    internal static bool Placing { get; private set; }
    private static MenuDriver _me;

    private Mount _mount, _last;
    // El juego recoge el charm al cerrar la pantalla: hay que acordarse de cual se toco para dejarlo limpio
    private readonly List<MeshRenderer> _tinted = new(), _unseen = new();
    private Scan _scan;
    private Spot _spot;
    private bool _touching, _dragged, _pressed;
    private int _pressedButton;
    private float _twist, _lost, _look, _check;
    private Vector3 _pressedAt;
    private Ghost _ghost;
    private int _pinFrame;
    private Box _button;
    private Layout _layout;
    private bool _hasButton;

    // Lo pegado en esta visita al menu; no se guarda hasta pulsar LISTO
    private readonly Pinned<(Spot Spot, NV At, NV Normal)> _pin = new();
    private string _id;
    private float _began;
    private Pose _start;                 // donde estaba al entrar
    private Box? _mark;                  // circulo que senala un sitio del arma
    private float _markAlpha;
    private int _errors;

    // Busqueda del sitio inicial
    private Mount _auto;
    private Scan _autoScan;
    private IEnumerator<Spot?> _search;
    private Task<Spot?> _pick;           // para un PMC, en otro hilo
    private bool _autoGuest;

    public MenuDriver(IntPtr ptr) : base(ptr) { }

    public void Awake() => _me = this;

    public void Update()
    {
        if (_errors >= 5) return;
        try
        {
            Lang.Update();
            Wheel.Update();
            Menu();
            if (Placing) return;
            Stow.Update();
            Recheck();
            FindFirstSpot();
        }
        catch (Exception e)
        {
            Plugin.L.LogError(e);
            try { Stop(false); } catch (Exception) { Placing = false; }
            _auto = null;
            if (++_errors == 5) Plugin.L.LogWarning("Menu de colocacion desactivado por errores repetidos");
        }
    }

    private void Menu()
    {
        _hasButton = false;
        if (Screen == null || !Screen.gameObject.activeInHierarchy)
        {
            // Se salio de la pantalla sin cancelar: lo pegado vale
            if (Placing) Finish();
            _mount = null;
            return;
        }
        // Al cambiar una pieza el juego vuelve a crear el arma
        _look -= Time.unscaledDeltaTime;
        if (_look <= 0 || _mount == null || _mount.Bone == null)
        {
            _look = 0.25f;
            var now = Shown();
            if (Placing && now != null && now.ItemId != _id) Stop(false);
            if (now != _mount)
            {
                if (Placing)
                {
                    ShowCharm(true);
                    Tint(null);
                }
                _mount = now;
                _scan = null;
                if (Placing && now != null && _pin.Value is { } kept) Haunt(kept.Spot.Pose);
            }
        }
        var mouse = Input.mousePosition;
        _button = ButtonRect();
        _layout = new Layout(UnityEngine.Screen.width, UnityEngine.Screen.height, _button);
        _mark = null;
        var on = Button(mouse);
        if (Input.GetMouseButtonDown(0))
        {
            _pressed = true;
            _dragged = false;
            _pressedAt = mouse;
            _pressedButton = on;
        }
        if (_pressed && (mouse - _pressedAt).sqrMagnitude > 36) _dragged = true;
        var click = Input.GetMouseButtonUp(0) && _pressed && !_dragged;
        if (Input.GetMouseButtonUp(0)) _pressed = false;

        if (!Placing)
        {
            // En una incursion la base se queda donde esta
            _hasButton = _mount != null && !Scan.Broken && !EFT.InGameStatus.InRaid;
            if (!_hasButton || on == 0) return;
            // Al pasar por el boton se senala de que se esta hablando
            MarkCharm();
            if (click && _pressedButton == on) Begin();
            return;
        }
        _hasButton = true;
        // CANCELAR aparece donde estaba el boton de entrar: un doble clic no debe pulsarlo
        var pushed = click && _pressedButton == on && Time.unscaledTime - _began > 0.5f ? on : 0;
        if (Input.GetMouseButtonDown(1) || pushed == 1)
        {
            Stop(false);
            return;
        }
        if (pushed == 2)
        {
            Finish();
            return;
        }
        if (_mount == null)
        {
            _lost += Time.unscaledDeltaTime;
            if (_lost > 3) Stop(false);
            return;
        }
        _lost = 0;
        _last = _mount;
        Hud.Keep();
        _scan ??= new Scan(_mount.Frame, null, Plugin.Folds(_mount.Item));
        if (!_scan.Done)
        {
            _scan.Step();
            return;
        }
        if (Scan.Broken)
        {
            Stop(false);
            return;
        }
        _pin.Move(mouse.x, mouse.y, 24 * _layout.S);
        if (!Input.GetKey(KeyCode.LeftShift))
        {
            var wheel = Input.mouseScrollDelta.y;
            if (wheel != 0) Twist(wheel > 0 ? Turn : -Turn);
        }
        // Mientras arrastras giras el arma: el charm se queda donde esta
        if (!(_pressed && _dragged)) Follow(mouse, on != 0);
        if (!click || on != 0 || _pressedButton != 0 || !_touching || _spot.Fit != Fit.Good) return;
        _pin.Pin((_spot, _at, _normal), mouse.x, mouse.y);
        _pinFrame = Time.frameCount;
        _touching = false;
        Haunt(_spot.Pose);
    }

    // Deja un fantasma en lo ultimo que se pego
    private void Haunt(Pose pose)
    {
        _ghost?.Remove();
        _ghost = new Ghost(_mount, pose);
    }

    // El charm de verdad se esconde cuando ya basta con ver el fantasma
    private void ShowCharm(bool on)
    {
        if (on && _unseen.Count == 0) return;
        if (on)
        {
            foreach (var renderer in _unseen)
                if (renderer != null) renderer.forceRenderingOff = false;
            _unseen.Clear();
            return;
        }
        if (_mount == null || _mount.Bone == null) return;
        var known = _unseen.Count > 0;
        foreach (var renderer in _mount.Bone.GetComponentsInChildren<MeshRenderer>(true))
        {
            renderer.forceRenderingOff = true;
            if (!known) _unseen.Add(renderer);
        }
    }

    private NV _at, _normal;

    // 1: entrar o cancelar; 2: listo; 0: ninguno
    private int Button(Vector3 mouse)
    {
        float x = mouse.x, y = UnityEngine.Screen.height - mouse.y;
        if (!Placing) return _button.Has(x, y) ? 1 : 0;
        return _layout.Cancel.Has(x, y) ? 1 : _layout.Done.Has(x, y) ? 2 : 0;
    }

    // Recien pegado, la rueda gira lo pegado; si no, lo que lleva el raton
    private void Twist(float turn)
    {
        if (_pin is { Resting: true, Value: { } pin })
        {
            var turned = _scan.Surface.Test(pin.At, pin.Normal, _twist + turn, Plugin.Size);
            if (turned.Fit != Fit.Good) return;
            turned.Path = pin.Spot.Path;
            _pin.Change((turned, pin.At, pin.Normal));
            _ghost?.Put(turned.Pose);
        }
        _twist += turn;
    }

    private void Follow(Vector3 mouse, bool over)
    {
        _touching = false;
        var camera = Screen._weaponPreview.WeaponPreviewCamera;
        if (camera == null) return;
        if (_pin.Resting)
        {
            // Unos fotogramas de margen, los que tarda en aparecer el fantasma
            if (Time.frameCount - _pinFrame > 4) ShowCharm(false);
            return;
        }
        var ray = Aim(camera, mouse);
        var from = N(_mount.Frame.InverseTransformPoint(ray.origin));
        var to = N(_mount.Frame.InverseTransformPoint(ray.origin + ray.direction));
        if (over || !_scan.Surface.Pick(from, NV.Normalize(to - from), out var at, out var normal, out var part))
        {
            Home();
            return;
        }
        _touching = true;
        ShowCharm(true);
        (_at, _normal) = (at, normal);
        _spot = _scan.Surface.Test(at, normal, _twist, Plugin.Size);
        _spot.Path = part.Name;
        Plugin.Put(_mount.Bone, _spot.Pose);
        Tint(_spot.Fit == Fit.Good ? Good : Bad);
        MarkHome(camera);
    }

    // Fuera del arma: si ya hay fantasma basta con el; si no, el charm vuelve a su sitio
    private void Home()
    {
        if (_pin.Value != null)
        {
            ShowCharm(false);
            return;
        }
        Plugin.Place(_mount);
        Tint(null);
    }

    // Senala el sitio actual mientras el raton lleva el charm por otro lado
    private void MarkHome(Camera camera)
    {
        if (_pin.Value != null) return;
        var pose = _start;
        var world = _mount.Frame.TransformPoint(new Vector3(pose.Position.X, pose.Position.Y, pose.Position.Z));
        // Por la otra cara del arma no se ve
        var side = NV.Transform(-NV.UnitX, pose.Rotation);
        var away = _mount.Frame.TransformDirection(new Vector3(side.X, side.Y, side.Z));
        if (Vector3.Dot(away, camera.transform.position - world) <= 0) return;
        Mark(camera, world, 20 * _layout.S, 0.55f);
    }

    private void MarkCharm()
    {
        var camera = Screen._weaponPreview.WeaponPreviewCamera;
        if (camera == null || _mount == null) return;
        var some = false;
        var box = new Bounds();
        foreach (var renderer in _mount.Bone.GetComponentsInChildren<MeshRenderer>(false))
        {
            if (!some) box = renderer.bounds;
            else box.Encapsulate(renderer.bounds);
            some = true;
        }
        if (!some) return;
        Vector3 center = ToScreen(camera, box.center), edge = ToScreen(camera, box.center + camera.transform.up * box.extents.magnitude);
        var pulse = 1 + 0.06f * Mathf.Sin(Time.unscaledTime * 6);
        Mark(camera, box.center, Mathf.Clamp(Vector2.Distance(center, edge) * 1.25f, 34 * _layout.S, 260 * _layout.S) * pulse, 1);
    }

    private void Mark(Camera camera, Vector3 world, float radius, float alpha)
    {
        var at = ToScreen(camera, world);
        if (at.z <= 0) return;
        _mark = new Box(at.x - radius, UnityEngine.Screen.height - at.y - radius, 2 * radius, 2 * radius);
        _markAlpha = alpha;
    }

    private static Vector3 ToScreen(Camera camera, Vector3 world)
    {
        var at = camera.WorldToScreenPoint(world);
        var target = camera.targetTexture;
        return target == null ? at : new Vector3(at.x / target.width * UnityEngine.Screen.width, at.y / target.height * UnityEngine.Screen.height, at.z);
    }

    // Guarda lo pegado y sale
    private void Finish()
    {
        var mount = _mount ?? _last;
        if (mount == null || _pin.Value is not { } pin)
        {
            Stop(false);
            return;
        }
        var spot = pin.Spot;
        var holders = Plugin.Keep(Plugin.Chosen, mount, spot);
        Plugin.L.LogInfo($"Soporte sobre {(holders.Length == 0 ? "el cuerpo del arma" : string.Join('/', holders))}, colocado en ({spot.Pose.Position.X:F4} {spot.Pose.Position.Y:F4} {spot.Pose.Position.Z:F4}), desnivel {spot.Relief * 1000:F2} mm");
        Stop(true);
        WeaponIconPatch.Refresh(_id);
    }

    // Si la camara dibuja en una textura, el raton hay que pasarlo a la medida de esa textura
    private static Ray Aim(Camera camera, Vector3 mouse)
    {
        var target = camera.targetTexture;
        if (target != null)
            mouse = new Vector3(mouse.x / UnityEngine.Screen.width * target.width, mouse.y / UnityEngine.Screen.height * target.height, 0);
        return camera.ScreenPointToRay(mouse);
    }

    private void Begin()
    {
        Placing = true;
        _twist = 0;
        _lost = 0;
        _began = Time.unscaledTime;
        _id = _mount.ItemId;
        _last = _mount;
        _pin.Clear();
        Vector3 at = _mount.Bone.localPosition;
        var turn = _mount.Bone.localRotation;
        _start = new Pose { Position = N(at), Rotation = new System.Numerics.Quaternion(turn.x, turn.y, turn.z, turn.w) };
        _touching = false;
        _scan = null;
        Hud.Hide(Screen);
        Close.Begin(Screen._weaponPreview);
        var camera = Screen._weaponPreview.WeaponPreviewCamera;
        if (camera == null) return;
        var area = camera.pixelRect;
        Plugin.L.LogInfo($"Menu abierto. Pantalla {UnityEngine.Screen.width}x{UnityEngine.Screen.height}, camara ({area.x:F0} {area.y:F0} {area.width:F0} {area.height:F0}), textura {camera.targetTexture != null}");
    }

    private void Stop(bool placed)
    {
        Placing = false;
        Close.End();
        Hud.Show();
        _scan = null;
        _pin.Clear();
        _ghost?.Remove();
        _ghost = null;
        ShowCharm(true);
        Tint(null);
        var mount = _mount ?? _last;
        _last = null;
        if (mount == null) return;
        // Tanto si se coloco como si se cancelo, el sitio bueno es el guardado
        if (placed) Plugin.PlaceAll(mount.ItemId);
        else Plugin.Place(mount);
    }

    // Escape sale del menu, no de la pantalla
    internal static void Escape()
    {
        if (Placing && _me != null) _me.Stop(false);
    }

    private Mount Shown()
    {
        var preview = Screen._weaponPreview;
        if (preview == null) return null;
        Transform turner = preview.Rotator, shown = preview._positionedObject;
        foreach (var mount in Plugin.Mounts)
            if (mount.Bone != null && mount.Bone.childCount > 0 && mount.Bone.gameObject.activeInHierarchy
                && (turner != null && mount.Bone.IsChildOf(turner) || shown != null && mount.Bone.IsChildOf(shown))) return mount;
        return null;
    }

    private void Tint(Color? color)
    {
        if (color is not { } c)
        {
            // Aunque el charm ya no este en el arma
            foreach (var renderer in _tinted)
                if (renderer != null) renderer.SetPropertyBlock(new MaterialPropertyBlock());
            _tinted.Clear();
            return;
        }
        var known = _tinted.Count > 0;
        foreach (var renderer in _mount.Bone.GetComponentsInChildren<MeshRenderer>(true))
        {
            var block = new MaterialPropertyBlock();
            block.SetColor("_Color", c);
            renderer.SetPropertyBlock(block);
            if (!known) _tinted.Add(renderer);
        }
    }

    // Si se quita o se vuelve a poner la pieza que lo sujeta, el soporte cambia de sitio
    private void Recheck()
    {
        _check -= Time.unscaledDeltaTime;
        if (_check > 0) return;
        _check = 0.5f;
        Builds.Look();
        foreach (var mount in Plugin.Mounts)
        {
            Plugin.Watch(mount);
            if (mount.Bone == null || mount.Bone.childCount == 0 || !mount.Bone.gameObject.activeInHierarchy) continue;
            var before = mount.State;
            if (Plugin.Check(mount) == before) continue;
            Plugin.Place(mount);
            // El sitio encontrado tambien se perdio: hay que buscar otro
            if (mount.State == MountState.None) mount.Searched = false;
            if (Plugin.Fell(mount)) Plugin.L.LogInfo("Se quito la pieza donde estaba pegado el soporte");
        }
    }

    // Un arma con soporte y sin sitio elegido: buscamos uno plano, poco a poco
    private void FindFirstSpot()
    {
        if (_auto == null)
        {
            foreach (var mount in Plugin.Mounts)
            {
                if (mount.State != MountState.None || mount.Bone == null || mount.Bone.childCount == 0 || !mount.Bone.gameObject.activeInHierarchy) continue;
                // Si se acaba de quitar la pieza de debajo, primero se intenta guardar
                if (mount.Searched || Stow.IsLoose(mount.ItemId)) continue;
                mount.Searched = true;
                _auto = mount;
                _autoGuest = Plugin.IsForeign(mount);
                _autoScan = new Scan(mount.Frame, null, Plugin.Folds(mount.Item)) { Gentle = _autoGuest };
                _search = null;
                _pick = null;
                break;
            }
            return;
        }
        if (_auto.Bone == null || _auto.Frame == null)
        {
            _auto = null;
            return;
        }
        if (!_autoScan.Done)
        {
            _autoScan.Step();
            return;
        }
        if (_autoGuest)
        {
            FindForGuest();
            return;
        }
        _search ??= _autoScan.Surface.Search(Plugin.Size).GetEnumerator();
        for (var i = 0; i < 6; i++)
        {
            if (!_search.MoveNext())
            {
                Plugin.L.LogInfo("Sin sitio plano para empezar en esta arma");
                _auto = null;
                return;
            }
            if (_search.Current is not { } spot) continue;
            Plugin.Keep(Plugin.Found, _auto, spot);
            Plugin.PlaceAll(_auto.ItemId);
            WeaponIconPatch.Refresh(_auto.ItemId);
            Plugin.L.LogInfo($"Sitio inicial encontrado, desnivel {spot.Relief * 1000:F2} mm");
            _auto = null;
            return;
        }
    }

    // El arma de un PMC: un sitio y un giro al azar. Las cuentas van en otro hilo para no quitarle nada al juego
    private void FindForGuest()
    {
        if (_pick == null)
        {
            var surface = _autoScan.Surface;
            var size = Plugin.Size;
            // La misma arma da siempre el mismo sitio
            var seed = 17;
            foreach (var letter in _auto.ItemId) seed = unchecked(seed * 31 + letter);
            _pick = Task.Run(() => surface.Scatter(size, seed));
            return;
        }
        if (!_pick.IsCompleted) return;
        var (mount, pick) = (_auto, _pick);
        _auto = null;
        _pick = null;
        if (pick.IsFaulted) Plugin.L.LogError(pick.Exception);
        if (pick.IsFaulted || pick.Result is not { } spot)
        {
            mount.Hopeless = true;
            Plugin.Place(mount);
            return;
        }
        Plugin.Keep(Plugin.Found, mount, spot);
        Plugin.PlaceAll(mount.ItemId);
        if (_guests++ < 20) Plugin.L.LogInfo($"Sitio de un PMC: {spot.Path}, ({spot.Pose.Position.X:F3} {spot.Pose.Position.Y:F3} {spot.Pose.Position.Z:F3}), desnivel {spot.Relief * 1000:F2} mm");
    }

    private static int _guests;

    // A la derecha del boton de volver; si no se sabe donde esta, abajo en el centro
    private static Box ButtonRect()
    {
        float w = UnityEngine.Screen.width, h = UnityEngine.Screen.height, s = h / 1080f;
        var rect = new Box(w / 2 + 170 * s, h - 80 * s, 250 * s, 40 * s);
        var back = Screen._backButton == null ? null : Screen._backButton.transform.TryCast<RectTransform>();
        if (back == null) return rect;
        var corners = new Il2CppStructArray<Vector3>(4);
        back.GetWorldCorners(corners);
        Vector3 a = corners[0], b = corners[2];
        // Fuera de la pantalla o sin tamano: esas medidas no son pixeles
        if (b.x - a.x < 20 || b.y - a.y < 10 || a.x < 0 || a.y < 0 || b.x > w || b.y > h) return rect;
        rect = rect with { X = b.x + 24 * s, Y = h - (a.y + b.y) / 2 - rect.H / 2 };
        return rect.Right > w ? rect with { X = a.x - 24 * s - rect.W } : rect;
    }

    public void OnGUI()
    {
        if (!_hasButton || _errors >= 5 || _layout == null) return;
        try
        {
            var s = _layout.S;
            var mouse = Input.mousePosition;
            var on = Button(mouse);
            if (_mark is { } mark) Draw.Image(mark, Draw.Ring, new Color(Draw.Gold.r, Draw.Gold.g, Draw.Gold.b, _markAlpha));
            if (!Placing)
            {
                var fell = _mount != null && Plugin.Fell(_mount) && !Stow.IsLoose(_mount.ItemId);
                Draw.Button(_button, fell ? Lang.T("COLOCAR CHARM", "PLACE CHARM") : Lang.T("MOVER CHARM", "MOVE CHARM"), s, on == 1, false, true);
                if (!fell) return;
                Draw.Fill(_layout.Hint, Draw.Back);
                Draw.Text(_layout.Hint, Lang.T("Quitaste la pieza donde estaba el charm: colócalo de nuevo", "You removed the part the charm was on: place it again"), 18 * s, Draw.Gold);
                return;
            }
            // El marco: que se note que esto es otro modo
            Draw.Frame(new Box(0, 0, UnityEngine.Screen.width, UnityEngine.Screen.height), 4 * s, Draw.Gold);

            Draw.Fill(_layout.Keys, Draw.Back);
            Key(0, Lang.T("Clic", "Click"), Lang.T("Pegar", "Stick"));
            Key(1, Lang.T("Rueda", "Wheel"), Lang.T("Girar el charm", "Rotate charm"));
            Key(2, Lang.T("Arrastrar", "Drag"), Lang.T("Girar el arma", "Rotate weapon"));
            Key(3, Lang.T("Shift + rueda", "Shift + wheel"), "Zoom");

            Draw.Button(_layout.Cancel, Lang.T("CANCELAR", "CANCEL"), s, on == 1, false);
            Draw.Button(_layout.Done, Lang.T("LISTO", "DONE"), s, on == 2, _pin.Value != null);
        }
        catch (Exception e)
        {
            Plugin.L.LogError(e);
            _errors++;
        }
    }

    private void Key(int row, string key, string what)
    {
        var s = _layout.S;
        var at = new Box(_layout.Keys.X + 12 * s, _layout.Keys.Y + (12 + row * 32) * s, 138 * s, 28 * s);
        Draw.Frame(at, Mathf.Max(1, s), Draw.Line);
        Draw.Text(at, key, 16 * s, Draw.Ink);
        Draw.Text(new Box(at.Right + 14 * s, at.Y, 180 * s, at.H), what, 16 * s, Draw.Soft, TextAnchor.MiddleLeft);
    }

    private static NV N(Vector3 v) => new(v.x, v.y, v.z);
}

// Sabemos que pantalla esta abierta
public class ScreenPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.GetDeclaredMethods(typeof(WeaponModdingScreen))
        .Find(m => m.Name == nameof(WeaponModdingScreen.Show) && m.GetParameters().Length == 3);

    [PatchPostfix]
    public static void Postfix(WeaponModdingScreen __instance) => MenuDriver.Screen = __instance;
}

public class EscapePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(WeaponModdingScreen), nameof(WeaponModdingScreen.TranslateCommand));

    [PatchPrefix]
    public static bool Prefix(ECommand __0, ref InputNode.ETranslateResult __result)
    {
        if (!MenuDriver.Placing) return true;
        if (__0 == ECommand.Escape) MenuDriver.Escape();
        // Con la interfaz oculta, ninguna otra tecla debe cambiar de pantalla
        __result = InputNode.ETranslateResult.BlockAll;
        return false;
    }
}

// Al colocar, el zoom es el de Close; en lo demas, el del juego con algo mas de margen
public class ZoomPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(WeaponPreview), nameof(WeaponPreview.Zoom));

    private const float More = 1.5f;             // cuanto mas cerca que en el juego
    private static int _errors;
    private static bool _measuring;

    // Donde para el juego la camara con esta arma. La deja movida
    internal static float Limit(WeaponPreview preview, Camera camera)
    {
        _measuring = true;
        try
        {
            // Primero atras: puede estar ya mas cerca de lo que deja el juego
            for (var i = 0; i < 6; i++) preview.Zoom(-0.12f);
            var last = camera.transform.localPosition.z;
            for (var i = 0; i < 60; i++)
            {
                preview.Zoom(0.12f);
                var now = camera.transform.localPosition.z;
                if (now < last + 0.0001f) break;
                last = now;
            }
            return last;
        }
        finally { _measuring = false; }
    }

    [PatchPrefix]
    public static bool Prefix(WeaponPreview __instance, ref float __state)
    {
        __state = float.NaN;
        if (_measuring) return true;
        if (MenuDriver.Placing) return false;
        try
        {
            var camera = __instance.WeaponPreviewCamera;
            if (camera != null) __state = camera.transform.localPosition.z;
        }
        catch (Exception e) { Failed(e); }
        return true;
    }

    // El juego para la camara cuando el arma llena la pantalla, o en un tope fijo. Desde ahi dejamos acercarse
    // hasta que se vea un 50 % mas grande. El arma esta en el cero y la camara, detras, en negativo
    [PatchPostfix]
    public static void Postfix(WeaponPreview __instance, float __0, float __state)
    {
        if (_errors >= 5 || !(__0 > 0) || float.IsNaN(__state)) return;
        try
        {
            var camera = __instance.WeaponPreviewCamera;
            if (camera == null) return;
            var at = camera.transform.localPosition;
            var limit = at.z;
            if (limit >= 0 || limit >= __state + __0 - 0.0001f) return;
            at.z = Mathf.Max(limit, Mathf.Min(__state + __0, limit / More));
            camera.transform.localPosition = at;
        }
        catch (Exception e) { Failed(e); }
    }

    private static void Failed(Exception e)
    {
        if (++_errors <= 5) Plugin.L.LogError(e);
    }
}
