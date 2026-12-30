namespace WeaponCharms.Client;

public enum Todo { Nothing, Stow, Stowed, GiveUp }

// Decide cuando hay que guardar el soporte de un arma. Sin nada del juego, para poder probarlo aparte
public sealed class Watch
{
    private const float Patience = 0.6f, Retry = 2f;     // segundos
    private const int Most = 3;

    private bool _held, _moving;
    private float _loose, _wait;
    private int _tries;

    // La pieza que lo sujetaba ya no esta y aun no se ha resuelto
    public bool Loose { get; private set; }

    // hasMount: el arma lleva soporte; hasSpot: esta pegado en un sitio conocido; holds: la pieza de debajo sigue puesta
    public Todo Step(float dt, bool hasMount, bool hasSpot, bool holds)
    {
        if (!hasMount)
        {
            var stowed = _moving;
            Forget();
            return stowed ? Todo.Stowed : Todo.Nothing;
        }
        if (!hasSpot || holds)
        {
            Forget();
            _held = hasSpot;
            return Todo.Nothing;
        }
        // Solo cuenta si lo hemos visto sujeto: al poner un soporte en un arma que ya no tiene
        // la pieza de antes no hay nada que guardar
        if (!_held) return Todo.Nothing;
        Loose = true;
        _loose += dt;
        _wait -= dt;
        if (_loose < Patience || _wait > 0) return Todo.Nothing;
        if (_tries == Most)
        {
            Forget();
            return Todo.GiveUp;
        }
        _tries++;
        _wait = Retry;
        _moving = true;
        return Todo.Stow;
    }

    private void Forget()
    {
        _held = _moving = Loose = false;
        _loose = _wait = 0;
        _tries = 0;
    }
}
