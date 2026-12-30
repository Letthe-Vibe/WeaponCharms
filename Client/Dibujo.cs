using System;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace WeaponCharms.Client;

// Piezas con las que se dibuja el menu
internal static class Draw
{
    internal static readonly Color Gold = new(0.85f, 0.69f, 0.29f), GoldInk = new(0.13f, 0.1f, 0.02f), Ink = new(0.86f, 0.85f, 0.78f),
        Soft = new(0.66f, 0.65f, 0.58f), Back = new(0.07f, 0.07f, 0.07f, 0.92f), Line = new(0.36f, 0.36f, 0.32f);

    private static GUIStyle _style;
    private static Texture2D _charm, _ring;

    // Anilla, enganche y figura
    internal static Texture2D Charm => _charm != null ? _charm : _charm = Make(64, (x, y) =>
    {
        var ring = MathF.Abs(MathF.Sqrt((x - 32) * (x - 32) + (y - 16) * (y - 16)) - 10) - 2.6f;
        var link = MathF.Max(MathF.Abs(x - 32) - 2.4f, MathF.Abs(y - 31) - 5);
        var figure = MathF.Max(MathF.Abs(x - 32) - 14, MathF.Abs(y - 47) - 13);
        return MathF.Min(ring, MathF.Min(link, figure));
    });

    internal static Texture2D Ring => _ring != null ? _ring : _ring = Make(128, (x, y) =>
    {
        float a = x - 64, b = y - 64;
        var dash = MathF.Abs(MathF.IEEERemainder(MathF.Atan2(b, a) / MathF.PI * 10, 1));
        return MathF.Max(MathF.Abs(MathF.Sqrt(a * a + b * b) - 59) - 2.2f, (dash - 0.32f) * 18);
    });

    // edge: distancia al borde del dibujo, negativa por dentro
    private static Texture2D Make(int size, Func<float, float, float> edge)
    {
        var pixels = new Il2CppStructArray<Color32>(size * size);
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
            pixels[(size - 1 - y) * size + x] = new Color32(255, 255, 255, (byte)(Math.Clamp(0.5f - edge(x + 0.5f, y + 0.5f), 0, 1) * 255));
        var texture = new Texture2D(size, size) { hideFlags = HideFlags.HideAndDontSave };
        texture.SetPixels32(pixels);
        texture.Apply();
        return texture;
    }

    internal static void Fill(Box at, Color color) => Image(at, Texture2D.whiteTexture, color);

    internal static void Image(Box at, Texture2D texture, Color color)
    {
        var before = GUI.color;
        GUI.color = color;
        GUI.DrawTexture(R(at), texture);
        GUI.color = before;
    }

    internal static void Frame(Box at, float thick, Color color)
    {
        Fill(at with { H = thick }, color);
        Fill(new Box(at.X, at.Bottom - thick, at.W, thick), color);
        Fill(at with { W = thick }, color);
        Fill(new Box(at.Right - thick, at.Y, thick, at.H), color);
    }

    internal static void Text(Box at, string text, float size, Color color, TextAnchor side = TextAnchor.MiddleCenter)
    {
        Prepare(size, side);
        _style.normal.textColor = color;
        GUI.Label(R(at), text, _style);
    }

    internal static float Width(string text, float size)
    {
        Prepare(size, TextAnchor.MiddleCenter);
        return _style.CalcSize(new GUIContent(text)).x;
    }

    internal static void Button(Box at, string text, float s, bool over, bool main, bool icon = false)
    {
        var solid = main || over;
        Fill(at, solid ? over ? Color.Lerp(Gold, Color.white, main ? 0.25f : 0) : Gold : Back);
        Frame(at, MathF.Max(1, 1.5f * s), main || over || icon ? Gold : Line);
        Label(at, text, 18 * s, solid ? GoldInk : icon ? Gold : Ink, icon);
    }

    // Texto centrado, con el dibujo del charm delante si se pide
    internal static void Label(Box at, string text, float size, Color color, bool icon)
    {
        if (!icon)
        {
            Text(at, text, size, color);
            return;
        }
        float side = size * 1.35f, gap = size * 0.4f, wide = Width(text, size);
        var x = at.X + (at.W - side - gap - wide) / 2;
        Image(new Box(x, at.Y + (at.H - side) / 2, side, side), Charm, color);
        Text(new Box(x + side + gap, at.Y, wide + 2, at.H), text, size, color, TextAnchor.MiddleLeft);
    }

    private static void Prepare(float size, TextAnchor side)
    {
        _style ??= new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, wordWrap = false };
        _style.alignment = side;
        _style.fontSize = Mathf.Max(9, Mathf.RoundToInt(size));
    }

    private static Rect R(Box b) => new(b.X, b.Y, b.W, b.H);
}
