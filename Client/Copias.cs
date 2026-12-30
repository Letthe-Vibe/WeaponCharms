using System;
using System.Collections.Generic;
using System.Linq;

namespace WeaponCharms.Client;

// Para dibujar un icono, el juego hace una copia del arma con otro identificador.
// Aqui se apunta de que arma es cada copia, comparando sus piezas. Sin nada de Unity, para poder probarlo aparte
public sealed class Copies
{
    private const double Expires = 60;
    private readonly List<(string Id, string Print, double At)> _drawing = new();
    private readonly Dictionary<string, string> _seen = new(), _from = new();

    // Todas las piezas del arma. El cargador no cuenta: hay vistas que lo quitan
    public static string Print<T>(T item, Func<T, IEnumerable<(string Name, T Piece)>> pieces, Func<T, string> template) where T : class =>
        template(item) + "(" + string.Join(",", pieces(item).Where(s => s.Piece != null && !s.Name.StartsWith("mod_magazine"))
            .OrderBy(s => s.Name, StringComparer.Ordinal).Select(s => s.Name + "=" + Print(s.Piece, pieces, template))) + ")";

    // Lo que cambia la forma del arma: sin cargador, balas ni soporte
    public static string Outline<T>(T item, Func<T, IEnumerable<(string Name, T Piece)>> pieces, Func<T, string> template, string mount) where T : class =>
        template(item) + "(" + string.Join(",", pieces(item)
            .Where(s => s.Piece != null && s.Name != mount && !s.Name.StartsWith("mod_magazine") && !s.Name.StartsWith("patron") && !s.Name.StartsWith("cartridges") && !s.Name.StartsWith("camora"))
            .OrderBy(s => s.Name, StringComparer.Ordinal).Select(s => s.Name + "=" + Outline(s.Piece, pieces, template, mount))) + ")";

    // El juego va a dibujar el icono de esta arma
    public void Drawing(string id, string print, double now)
    {
        _drawing.RemoveAll(d => d.Id == id || now - d.At > Expires);
        _drawing.Add((id, print, now));
        _seen[id] = print;
    }

    public void Seen(string id, string print) => _seen[id] = print;

    // De que arma es el modelo que se esta montando. Cada dibujo pedido vale para una sola copia
    public string Original(string id, string print, double now)
    {
        if (_seen.ContainsKey(id)) return id;
        var i = _drawing.FindIndex(d => d.Print == print && now - d.At <= Expires);
        if (i < 0) return id;
        var original = _drawing[i].Id;
        _drawing.RemoveAt(i);
        return original;
    }

    // Esta copia salio de esa arma, y lo sigue siendo aunque cambie de piezas. Dice si es algo nuevo
    public bool Link(string copy, string real)
    {
        if (From(real) is { } first) real = first;
        if (copy == real || _from.TryGetValue(copy, out var old) && old == real) return false;
        _from[copy] = real;
        return true;
    }

    // De que arma salio, o nada si no es una copia conocida
    public string From(string id)
    {
        string real = null;
        for (var i = 0; i < 8 && _from.TryGetValue(real ?? id, out var next); i++) real = next;
        return real;
    }

    // Otra arma con las mismas piezas y sitio elegido, para las copias de otras pantallas
    public string Twin(string id, string print, Func<string, bool> placed)
    {
        foreach (var (other, its) in _seen)
            if (other != id && its == print && placed(other)) return other;
        return null;
    }
}
