using System;
using System.Collections.Generic;
using EFT;
using UnityEngine;

namespace WeaponCharms.Client;

// Espanol si el juego esta en espanol; en cualquier otro idioma, ingles
internal static class Lang
{
    private static readonly List<Action> Listeners = new();
    private static bool _spanish = true, _known;
    private static float _next;

    internal static string T(string spanish, string english) => _spanish ? spanish : english;

    internal static void OnChange(Action update)
    {
        Listeners.Add(update);
        update();
    }

    // El jugador puede cambiarlo en los ajustes del juego sin reiniciar
    internal static void Update()
    {
        if (Time.unscaledTime < _next) return;
        _next = Time.unscaledTime + 1;
        string now;
        try { now = LocalizationManager._instance?._currentApplicationCulture; }
        catch (Exception e)
        {
            Plugin.L.LogWarning("No se pudo leer el idioma del juego: " + e.Message);
            _next = float.MaxValue;
            return;
        }
        if (string.IsNullOrEmpty(now)) return;
        var spanish = now.StartsWith("es", StringComparison.OrdinalIgnoreCase);
        if (_known && spanish == _spanish) return;
        _known = true;
        _spanish = spanish;
        Plugin.L.LogInfo($"Idioma del juego: {now}. Textos en {(spanish ? "espanol" : "ingles")}");
        foreach (var update in Listeners) update();
    }
}

// La ventana de F12 busca un objeto con este nombre exacto y copia estos campos cada vez que se abre.
// Asi se traduce lo que se ve sin cambiar el nombre guardado, que haria perder los ajustes
internal sealed class ConfigurationManagerAttributes
{
    public string DispName, Category, Description;
}
