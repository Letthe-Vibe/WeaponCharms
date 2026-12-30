using System;

namespace WeaponCharms.Client;

// Donde va cada cosa del menu y como se comporta el charm pegado. Sin nada del juego, para poder probarlo aparte
public readonly record struct Box(float X, float Y, float W, float H)
{
    public float Right => X + W;
    public float Bottom => Y + H;
    public bool Has(float x, float y) => x >= X && x < Right && y >= Y && y < Bottom;
    public bool Touches(Box o) => X < o.Right && o.X < Right && Y < o.Bottom && o.Y < Bottom;
}

public sealed class Layout
{
    public const int Rows = 4;
    public readonly float S;                     // tamano respecto a una pantalla de 1080 lineas
    public readonly Box Hint, Cancel, Done, Keys;

    // button: sitio del boton de entrar, que se sabe libre
    public Layout(float w, float h, Box button)
    {
        S = MathF.Min(h / 1080, w / 1440);
        Hint = new Box(w / 2 - 380 * S, 20 * S, 760 * S, 36 * S);
        float each = 190 * S, gap = 12 * S;
        var x = Math.Clamp(button.X, 24 * S, w - 24 * S - 2 * each - gap);
        Cancel = new Box(x, button.Y, each, button.H);
        Done = new Box(x + each + gap, button.Y, each, button.H);
        var tall = (Rows * 32 + 20) * S;
        Keys = new Box(24 * S, h - 24 * S - tall, 350 * S, tall);
        // En pantallas estrechas se pone encima de los botones
        if (Keys.Touches(Cancel) || Keys.Touches(Done)) Keys = Keys with { Y = Cancel.Y - 12 * S - tall };
    }

}

// Lo ultimo que se pego. Despues de pegar se queda quieto hasta que el raton se aparta, para poder verlo
public sealed class Pinned<T> where T : struct
{
    private float _x, _y;
    public T? Value { get; private set; }
    public bool Resting { get; private set; }

    public void Pin(T value, float x, float y)
    {
        Value = value;
        (_x, _y) = (x, y);
        Resting = true;
    }

    // Mismo sitio, otro giro
    public void Change(T value) => Value = value;

    public void Clear()
    {
        Value = null;
        Resting = false;
    }

    public void Move(float x, float y, float slack)
    {
        if ((x - _x) * (x - _x) + (y - _y) * (y - _y) > slack * slack) Resting = false;
    }
}
