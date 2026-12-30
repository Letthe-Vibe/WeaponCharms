using System;

namespace WeaponCharms.Client;

// Cuentas del zoom al colocar el charm: acerca hacia donde apunta el raton y nunca se sale de la vista entera.
// Sin nada de Unity, para poder probarlo aparte
public sealed class Lens
{
    public const float Most = 3f, Notch = 1.15f;     // Most: 200 % mas grande que el tope del juego
    private const float Whole = 0.9f;                // con este aumento, o menos, se ve el arma centrada

    private readonly float _slope, _start, _least, _depth;

    // Cuanto se ve ahora respecto al tope del juego, y cuanto se ha apartado la camara
    public float Power { get; private set; }
    public float X { get; private set; }
    public float Y { get; private set; }

    // fov: el de la camara, en grados; depth: a que distancia esta el arma; start: aumento que ya habia al entrar
    public Lens(float fov, float depth, float start)
    {
        _slope = MathF.Tan(fov * MathF.PI / 360);
        _depth = depth;
        _start = Power = Math.Clamp(start, 0.05f, Most);
        _least = MathF.Min(_start, 0.5f);
    }

    public float Fov => 360 / MathF.PI * MathF.Atan(Slope(Power));

    // Lo que se ve hacia arriba desde el centro, a un metro
    private float Slope(float power) => _slope * _start / power;

    // x, y: el raton, de -1 a 1 desde el centro de la pantalla
    public void Zoom(float notches, float x, float y, float aspect)
    {
        var before = Slope(Power) * _depth;
        Power = Math.Clamp(Power * MathF.Pow(Notch, notches), _least, Most);
        var now = Slope(Power) * _depth;
        // Lo que habia bajo el raton sigue bajo el raton
        var room = MathF.Max(0, Slope(Whole) * _depth - now);
        X = Math.Clamp(X + x * aspect * (before - now), -room * aspect, room * aspect);
        Y = Math.Clamp(Y + y * (before - now), -room, room);
    }
}
