using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;

namespace WeaponCharms.Client;

// Donde esta pegado el soporte de un arma y sobre que pieza
public sealed class Place
{
    public Pose Pose;
    // Camino de piezas desde el arma hasta la que lo sujeta ("ranura=modelo"). Vacio = el cuerpo del arma
    public string[] Base = Array.Empty<string>();
}

// Guarda en un archivo de texto el sitio elegido en cada arma. Sin nada de Unity, para poder probarlo aparte
public sealed class Places
{
    private const int Most = 1000;
    private readonly string _file;
    private readonly List<string> _order = new();
    private readonly Dictionary<string, Place> _all = new();
    private readonly HashSet<string> _passing = new();   // armas de otros: solo valen hasta cerrar el juego

    public int Skipped { get; private set; }
    public int Count => _all.Count;

    public Places(string file) => _file = file;

    public bool TryGet(string weapon, out Place place) => _all.TryGetValue(weapon, out place);

    public void Load()
    {
        if (!File.Exists(_file)) return;
        foreach (var line in File.ReadAllLines(_file))
        {
            if (line.Length == 0 || line[0] == '#') continue;
            if (Parse(line, out var weapon, out var place)) Keep(weapon, place);
            else Skipped++;
        }
        // Un archivo danado no se pisa sin dejar copia
        if (Skipped > 0) File.Copy(_file, _file + ".danado", true);
    }

    public void Set(string weapon, Place place, bool save = true)
    {
        if (save) _passing.Remove(weapon);
        else _passing.Add(weapon);
        Keep(weapon, place);
        if (save) Save();
    }

    // Era de otro y ahora es del jugador: su sitio ya merece guardarse
    public void Own(string weapon)
    {
        if (_passing.Remove(weapon) && _all.ContainsKey(weapon)) Save();
    }

    public void Remove(string weapon)
    {
        if (!_all.Remove(weapon)) return;
        _order.Remove(weapon);
        if (!_passing.Remove(weapon)) Save();
    }

    private void Keep(string weapon, Place place)
    {
        _order.Remove(weapon);
        _order.Add(weapon);
        _all[weapon] = place;
        while (_order.Count > Most)
        {
            // Las de otros se olvidan antes que las del jugador
            var old = _order.Find(_passing.Contains) ?? _order[0];
            _all.Remove(old);
            _order.Remove(old);
            _passing.Remove(old);
        }
    }

    private void Save()
    {
        var lines = new List<string> { "# Sitio del soporte en cada arma. Lo escribe el mod: arma, posicion, giro y pieza que lo sujeta" };
        foreach (var weapon in _order)
        {
            if (_passing.Contains(weapon)) continue;
            var p = _all[weapon];
            Vector3 at = p.Pose.Position;
            var r = p.Pose.Rotation;
            lines.Add(string.Join('\t', weapon, Text(at.X, at.Y, at.Z), Text(r.X, r.Y, r.Z, r.W), string.Join('/', p.Base)));
        }
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        // Primero a un archivo aparte: si se corta a medias, el bueno sigue entero
        File.WriteAllLines(_file + ".tmp", lines);
        File.Move(_file + ".tmp", _file, true);
    }

    private static string Text(params float[] values) => string.Join(' ', values.Select(v => v.ToString("R", CultureInfo.InvariantCulture)));

    private static bool Parse(string line, out string weapon, out Place place)
    {
        weapon = null;
        place = null;
        var parts = line.Split('\t');
        if (parts.Length != 4 || parts[0].Length == 0 || !Numbers(parts[1], 3, out var p) || !Numbers(parts[2], 4, out var r)) return false;
        var turn = new Quaternion(r[0], r[1], r[2], r[3]);
        var at = new Vector3(p[0], p[1], p[2]);
        if (MathF.Abs(turn.Length() - 1) > 0.01f || at.Length() > 3) return false;
        weapon = parts[0];
        place = new Place
        {
            Pose = new Pose { Position = at, Rotation = Quaternion.Normalize(turn) },
            Base = parts[3].Length == 0 ? Array.Empty<string>() : parts[3].Split('/')
        };
        return true;
    }

    private static bool Numbers(string text, int count, out float[] values)
    {
        var parts = text.Split(' ');
        values = new float[count];
        if (parts.Length != count) return false;
        for (var i = 0; i < count; i++)
            if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]) || !float.IsFinite(values[i])) return false;
        return true;
    }

    // Junta el sitio con el numero de un icono. Se redondea a decimas de milimetro y da siempre lo mismo
    public static int Mix(int hash, Pose pose, float size)
    {
        // El numero inicial cambia cuando los iconos ya guardados dejan de valer
        hash ^= 0x0D01 ^ Holder.Look;
        var p = pose.Position * 10000;
        var r = pose.Rotation.W < 0 ? -pose.Rotation : pose.Rotation;
        unchecked
        {
            foreach (var v in new[] { p.X, p.Y, p.Z, r.X * 1000, r.Y * 1000, r.Z * 1000, size * 1000 }) hash = (hash ^ (int)MathF.Round(v)) * 16777619;
        }
        return hash;
    }

    // Que piezas del arma hay entre el cuerpo y un trozo del modelo. En el modelo, la ranura de una pieza
    // puede colgar de otra que no es su duena: por eso se busca tambien hacia atras.
    public static string[] Holders<T>(T weapon, string modelPath, Func<T, string, T> inSlot, Func<T, string> template) where T : class
    {
        var owners = new List<T> { weapon };
        var steps = new List<string>();
        foreach (var name in modelPath.Split('/'))
        {
            if (!name.StartsWith("mod_")) continue;
            for (var i = owners.Count - 1; i >= 0; i--)
            {
                var piece = inSlot(owners[i], name);
                if (piece == null) continue;
                owners.RemoveRange(i + 1, owners.Count - i - 1);
                steps.RemoveRange(i, steps.Count - i);
                owners.Add(piece);
                steps.Add(name + "=" + template(piece));
                break;
            }
        }
        return steps.ToArray();
    }

    // Sigue puesta la pieza donde se pego?
    public static bool Holds<T>(T weapon, string[] holders, Func<T, string, T> inSlot, Func<T, string> template) where T : class
    {
        var owner = weapon;
        foreach (var step in holders)
        {
            var cut = step.IndexOf('=');
            if (cut < 0) return false;
            owner = inSlot(owner, step[..cut]);
            if (owner == null || template(owner) != step[(cut + 1)..]) return false;
        }
        return true;
    }
}
