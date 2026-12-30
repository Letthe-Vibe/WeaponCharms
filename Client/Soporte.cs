using System;
using System.Numerics;

namespace WeaponCharms.Client;

// Medidas del modelo, en metros y en sus propios ejes: X hacia el arma, Y a lo largo del canon, Z arriba.
// El origen es el centro del agujero de la argolla. Si cambia el modelo, la prueba "ani" avisa de que hay que revisarlas.
public static class Holder
{
    // Numero del modelo: al cambiar, el juego vuelve a dibujar los iconos que tenia guardados
    public const int Look = -746388987;

    // Sitio de la argolla en el modelo del charm
    public static readonly Vector3 HoleAt = new(-0.00397f, 0, 0);
    public const float Hole = 0.002f, Rim = 0.00327f, Half = 0.00094f;

    // La anilla: circulo del centro del alambre, y medio grosor a lo ancho y a lo largo
    public static readonly Vector3 RingCenter = new(-0.00037f, 0.000147f, -0.004215f);
    public static readonly Vector3 RingAxis = Vector3.Normalize(new Vector3(0.9833f, 0.1724f, -0.0577f));
    public const float RingRadius = 0.00417f, WireFlat = 0.00037f, WireSide = 0.00065f;

    // Mas alla de esto no toca nada
    public const float Far = 0.0068f;

    // Distancia a la argolla, la base y los refuerzos (negativa = dentro)
    public static float Distance(Vector3 p)
    {
        var r = MathF.Sqrt(p.X * p.X + p.Z * p.Z);
        // Argolla: redonda por fuera, recta donde se une a la base
        var flat = MathF.Max((p.X < 0 ? r : MathF.Abs(p.Z)) - Rim, Hole - r);
        var best = Join(flat, MathF.Abs(p.Y) - Half);

        // Todo lo demas es igual en las cuatro esquinas
        float y = MathF.Abs(p.Y), z = MathF.Abs(p.Z);
        // La base cuenta como maciza hacia dentro del arma: asi nada la cruza de lado a lado
        best = MathF.Min(best, Join(Join(y - 0.0035f, z - 0.0034f), 0.00343f - p.X));
        // Cada refuerzo de la X, con dos barras redondeadas
        var q = new Vector3(p.X, y, z);
        best = MathF.Min(best, Bar(q - LowFrom, LowTo) - LowHalf);
        return MathF.Min(best, Bar(q - HighFrom, HighTo) - HighHalf);
    }

    private const float LowHalf = 0.001016f, HighHalf = 0.001209f;
    private static readonly Vector3 LowFrom = new(0.003177f, 0.000643f, 0.001234f), LowTo = new(0.001474f, 0.002549f, -0.000317f);
    private static readonly Vector3 HighFrom = new(0.004065f, 0.000757f, 0.002217f), HighTo = new(0.000029f, 0.001976f, 0.000215f);

    private static float Bar(Vector3 q, Vector3 to) => (q - to * Math.Clamp(Vector3.Dot(q, to) / to.LengthSquared(), 0, 1)).Length();

    private static float Join(float a, float b)
    {
        float x = MathF.Max(a, 0), y = MathF.Max(b, 0);
        return MathF.Min(MathF.Max(a, b), 0) + MathF.Sqrt(x * x + y * y);
    }

    public static Vector3 Normal(Vector3 p)
    {
        const float h = 2e-5f;
        var n = new Vector3(
            Distance(p + new Vector3(h, 0, 0)) - Distance(p - new Vector3(h, 0, 0)),
            Distance(p + new Vector3(0, h, 0)) - Distance(p - new Vector3(0, h, 0)),
            Distance(p + new Vector3(0, 0, h)) - Distance(p - new Vector3(0, 0, h)));
        var l = n.Length();
        return l > 1e-9f ? n / l : Vector3.Zero;
    }

    // La anilla sigue pasando por la argolla? Corta el plano de la argolla en dos puntos: uno dentro y otro fuera
    public static bool Linked(Vector3 center, Vector3 u, Vector3 v)
    {
        const float middle = (Hole + Rim) / 2;
        float a = u.Y * RingRadius, b = v.Y * RingRadius, wide = MathF.Sqrt(a * a + b * b);
        if (MathF.Abs(center.Y) >= wide) return false;
        float phase = MathF.Atan2(b, a), open = MathF.Acos(-center.Y / wide);
        bool In(float t)
        {
            var p = center + (u * MathF.Cos(t) + v * MathF.Sin(t)) * RingRadius;
            return p.X * p.X + p.Z * p.Z < middle * middle;
        }
        return In(phase + open) != In(phase - open);
    }
}
