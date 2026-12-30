using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;

namespace WeaponCharms.Client;

// Convierte un trozo del arma en un campo de distancias, para que el llavero choque con el.
// Tarda decimas de segundo: se llama desde otro hilo y no toca nada del juego.
public static class Baker
{
    private const float None = 1e9f;

    // parts: triangulos, tres puntos cada uno. Se calcula un cubo alrededor de center
    private static readonly ParallelOptions Cores = new() { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };

    public static Shape Bake(IReadOnlyList<Vector3[]> parts, Vector3 center, float half, float cell)
    {
        var n = (int)MathF.Ceiling(2 * half / cell);
        n += n % 2;
        var low = center - new Vector3(n * cell / 2);
        var solid = new bool[n * n * n];
        var first = new int[n * n];
        var last = new int[n * n];
        foreach (var part in parts)
        {
            Array.Fill(first, int.MaxValue);
            Array.Fill(last, int.MinValue);
            var any = false;
            for (var i = 0; i + 2 < part.Length; i += 3) any |= Mark((part[i] - low) / cell, (part[i + 1] - low) / cell, (part[i + 2] - low) / cell, n, first, last);
            if (!any) continue;
            // Cada pieza es maciza de lado a lado: asi no importa si el modelo tiene huecos por dentro
            for (var c = 0; c < first.Length; c++)
                for (int x = Math.Max(0, first[c]), end = Math.Min(n - 1, last[c]); x <= end; x++) solid[x * n * n + c] = true;
        }

        float[] outside = null, inside = null;
        Parallel.Invoke(Cores, () => outside = Distances(solid, n, true), () => inside = Distances(solid, n, false));
        int half1 = n / 2, k = 0;
        var data = new sbyte[half1 * half1 * half1];
        for (var x = 0; x < n; x += 2)
        for (var y = 0; y < n; y += 2)
        for (var z = 0; z < n; z += 2)
        {
            var sum = 0f;
            for (var j = 0; j < 8; j++)
            {
                var at = ((x + (j & 1)) * n + y + (j >> 1 & 1)) * n + z + (j >> 2);
                sum += solid[at] ? 0.5f - inside[at] : outside[at] - 0.5f;
            }
            data[k++] = (sbyte)Math.Clamp(MathF.Round(sum / 8 * cell * 1e4f), -127, 127);
        }
        return new Shape(low + new Vector3(cell), 2 * cell, half1, data);
    }

    // Anota por que columnas de lado a lado pasa un triangulo, con puntos cada media celda
    private static bool Mark(Vector3 a, Vector3 b, Vector3 c, int n, int[] first, int[] last)
    {
        Vector3 lo = Vector3.Min(a, Vector3.Min(b, c)), hi = Vector3.Max(a, Vector3.Max(b, c));
        if (hi.Y < 0 || hi.Z < 0 || lo.Y >= n || lo.Z >= n) return false;
        var steps = Math.Max(1, (int)MathF.Ceiling(2 * MathF.Max(Vector3.Distance(a, b), MathF.Max(Vector3.Distance(b, c), Vector3.Distance(c, a)))));
        Vector3 u = (b - a) / steps, v = (c - a) / steps;
        for (var i = 0; i <= steps; i++)
        {
            var row = a + u * i;
            var count = steps - i;
            // De los triangulos grandes solo se recorre el tramo que cae dentro
            int from = 0, to = count;
            if (!Clip(row.Y, v.Y, n, ref from, ref to) || !Clip(row.Z, v.Z, n, ref from, ref to)) continue;
            for (var j = from; j <= to; j++)
            {
                var p = row + v * j;
                int y = (int)MathF.Floor(p.Y), z = (int)MathF.Floor(p.Z);
                if (y < 0 || z < 0 || y >= n || z >= n) continue;
                int x = (int)MathF.Floor(p.X), at = y * n + z;
                if (x < first[at]) first[at] = x;
                if (x > last[at]) last[at] = x;
            }
        }
        return true;
    }

    private static bool Clip(float start, float step, int n, ref int from, ref int to)
    {
        if (MathF.Abs(step) < 1e-6f) return start >= 0 && start < n;
        float a = -start / step, b = (n - start) / step;
        from = Math.Max(from, (int)MathF.Floor(Math.Clamp(MathF.Min(a, b), -1, 1e6f)));
        to = Math.Min(to, (int)MathF.Ceiling(Math.Clamp(MathF.Max(a, b), -1, 1e6f)));
        return from <= to;
    }

    // Distancia exacta, en celdas, a la celda mas cercana del tipo pedido (metodo de las parabolas, eje a eje)
    private static float[] Distances(bool[] solid, int n, bool to)
    {
        var d = new float[solid.Length];
        for (var i = 0; i < d.Length; i++) d[i] = solid[i] == to ? 0 : None;
        foreach (var stride in new[] { 1, n, n * n })
            // Cada linea va por su cuenta: se reparten entre varios nucleos
            Parallel.For(0, n, Cores, block =>
            {
                var line = new float[n];
                var spots = new int[n];
                var limits = new float[n + 1];
                for (var i = 0; i < n; i++)
                    Sweep(d, stride == 1 ? (block * n + i) * n : stride == n ? block * n * n + i : block * n + i, stride, n, line, spots, limits);
            });
        for (var i = 0; i < d.Length; i++) d[i] = MathF.Sqrt(MathF.Min(d[i], 1e6f));
        return d;
    }

    private static void Sweep(float[] d, int start, int stride, int n, float[] line, int[] spots, float[] limits)
    {
        var top = -1;
        for (var q = 0; q < n; q++)
        {
            var f = line[q] = d[start + q * stride];
            if (f >= None) continue;
            var s = -None;
            while (top >= 0)
            {
                var p = spots[top];
                s = (f + q * q - line[p] - p * p) / (2 * (q - p));
                if (s > limits[top]) break;
                top--;
                s = -None;
            }
            spots[++top] = q;
            limits[top] = s;
        }
        if (top < 0) return;
        limits[top + 1] = None;
        for (int q = 0, k = 0; q < n; q++)
        {
            while (limits[k + 1] < q) k++;
            var p = spots[k];
            d[start + q * stride] = (q - p) * (q - p) + line[p];
        }
    }
}
