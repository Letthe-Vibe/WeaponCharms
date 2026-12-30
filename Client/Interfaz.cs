using System;
using System.Collections.Generic;
using EFT.UI;
using EFT.UI.WeaponModding;
using UnityEngine;

namespace WeaponCharms.Client;

// Esconde la interfaz del juego mientras se mueve el charm y la devuelve tal como estaba
internal static class Hud
{
    private static readonly List<(CanvasGroup Group, float Alpha, bool Interactable, bool Blocks)> Changed = new();
    private static readonly HashSet<IntPtr> Known = new();
    private static CanvasGroup _root;

    internal static void Hide(WeaponModdingScreen screen)
    {
        Show();
        var root = screen.transform;
        // Se arrastra el arma a traves de una zona invisible de la propia pantalla: esa tiene que seguir viva
        var keep = new HashSet<IntPtr>();
        var drags = new HashSet<IntPtr>();
        foreach (var drag in root.GetComponentsInChildren<DragTrigger>(true))
        {
            if (Inside(drag.transform, screen._slotsContainer) || Inside(drag.transform, screen._characteristics)) continue;
            drags.Add(drag.transform.Pointer);
            for (var t = drag.transform; t != null; t = t.parent)
            {
                keep.Add(t.Pointer);
                if (t.Pointer == root.Pointer) break;
            }
        }
        _root = Change(root.gameObject, 0, false, true);
        // Lo demas no debe poder pulsarse sin verse
        if (drags.Count > 0) Block(root, keep, drags);
        Off(screen._backButton);
        Off(screen._menu);
        Off(screen._slotsContainer);
        Off(screen._characteristics);
        Off(screen._allClassesToggle);
        if (screen.ModClassToggles != null)
            foreach (var toggle in screen.ModClassToggles) Off(toggle);

        // La barra de abajo es de otra pantalla. Si no se puede ocultar, lo demas funciona igual
        try
        {
            var common = MonoBehaviourSingleton<PreloaderUI>.Instance;
            if (common != null)
            {
                if (common.MenuTaskBar != null) Change(common.MenuTaskBar.gameObject, 0, false, false);
                if (common._bottomPanelBackground != null) Change(common._bottomPanelBackground, 0, false, false);
            }
        }
        catch (Exception e) { Plugin.L.LogWarning("No se pudo ocultar la barra de abajo: " + e.Message); }
        Plugin.L.LogInfo($"Interfaz oculta: {Changed.Count} partes, {drags.Count} zonas para girar el arma");
    }

    // El juego puede estar todavia haciendo aparecer la pantalla
    internal static void Keep()
    {
        if (_root != null && _root.alpha != 0) _root.alpha = 0;
    }

    internal static void Show()
    {
        foreach (var (group, alpha, interactable, blocks) in Changed)
        {
            // Pase lo que pase con una parte, las demas tienen que volver
            try
            {
                if (group == null) continue;
                group.alpha = alpha;
                group.interactable = interactable;
                group.blocksRaycasts = blocks;
            }
            catch (Exception e) { Plugin.L.LogWarning(e.Message); }
        }
        // Si se entro a medio aparecer, ya le toca verse entera
        if (_root != null) _root.alpha = 1;
        _root = null;
        Changed.Clear();
        Known.Clear();
    }

    private static void Block(Transform node, HashSet<IntPtr> keep, HashSet<IntPtr> drags)
    {
        for (var i = 0; i < node.childCount; i++)
        {
            var child = node.GetChild(i);
            if (drags.Contains(child.Pointer)) continue;
            if (keep.Contains(child.Pointer)) Block(child, keep, drags);
            // Los modelos en tres dimensiones no son interfaz
            else if (child.TryCast<RectTransform>() != null) Change(child.gameObject, 1, false, false);
        }
    }

    private static void Off(Component part)
    {
        if (part != null) Change(part.gameObject, 1, false, false);
    }

    private static bool Inside(Transform part, Component of) => of != null && part.IsChildOf(of.transform);

    private static CanvasGroup Change(GameObject part, float alpha, bool interactable, bool blocks)
    {
        var group = part.GetComponent<CanvasGroup>();
        if (group == null) group = part.AddComponent<CanvasGroup>();
        if (!Known.Add(group.Pointer)) return group;
        Changed.Add((group, group.alpha, group.interactable, group.blocksRaycasts));
        if (alpha < 1) group.alpha = alpha;
        group.interactable = interactable;
        group.blocksRaycasts = blocks;
        return group;
    }
}
