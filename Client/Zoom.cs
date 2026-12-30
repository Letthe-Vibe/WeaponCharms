using System;
using EFT.UI;
using EFT.UI.WeaponModding;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace WeaponCharms.Client;

// El juego solo acerca el arma con la rueda al inspeccionarla. Aqui, tambien al modificarla y en la pantalla de montajes
internal static class Wheel
{
    private const float Step = 0.12f;            // lo mismo que avanza el juego con cada paso de rueda
    private static int _errors;

    internal static void Update()
    {
        if (_errors >= 5) return;
        try
        {
            var wheel = Input.mouseScrollDelta.y;
            if (wheel == 0) return;
            // Al colocar el charm, sola gira el charm y con Shift acerca, con un zoom propio
            if (MenuDriver.Placing)
            {
                if (Input.GetKey(KeyCode.LeftShift)) Close.Zoom(wheel);
                return;
            }
            if (MenuDriver.Screen is { } modding && modding != null && modding.gameObject.activeInHierarchy)
            {
                if (!Free(modding.transform)) return;
                Zoom(modding._weaponPreview, wheel);
                modding.UpdatePositions();
            }
            else if (Builds.Open && Free(Builds.Screen.transform))
            {
                Zoom(Builds.Screen._weaponPreview, wheel);
                Builds.Screen.UpdatePositions();
            }
        }
        catch (Exception e)
        {
            Plugin.L.LogError(e);
            _errors++;
        }
    }

    private static void Zoom(WeaponPreview preview, float wheel)
    {
        if (preview != null) preview.Zoom(Mathf.Clamp(wheel, -3, 3) * Step);
    }

    // El raton esta sobre la pantalla, y no sobre otra ventana ni una lista que se mueve con la rueda
    private static bool Free(Transform screen)
    {
        var events = EventSystem.current;
        if (events == null) return false;
        var hits = new Il2CppSystem.Collections.Generic.List<RaycastResult>();
        events.RaycastAll(new PointerEventData(events) { position = Input.mousePosition }, hits);
        if (hits.Count == 0) return true;
        var top = hits[0].gameObject;
        if (top == null) return true;
        return top.transform.IsChildOf(screen) && top.GetComponentInParent<ScrollRect>() == null;
    }
}

// El zoom de mientras se coloca el charm. Estrecha la vista en vez de mover la camara hacia el arma,
// asi no la atraviesa por mucho que se acerque. Al salir deja la camara como estaba
internal static class Close
{
    private static Camera _camera;
    private static Vector3 _at;
    private static float _fov;
    private static Lens _lens;

    internal static void Begin(WeaponPreview preview)
    {
        End();
        var camera = preview == null ? null : preview.WeaponPreviewCamera;
        if (camera == null || camera.orthographic) return;
        var at = camera.transform.localPosition;
        if (at.z >= -0.01f) return;
        var fov = camera.fieldOfView;
        var start = 1f;
        try
        {
            // El tope del juego depende del arma: se busca acercando sin dibujar nada, y se vuelve
            var limit = ZoomPatch.Limit(preview, camera);
            if (limit < 0) start = limit / at.z;
        }
        finally { camera.transform.localPosition = at; }
        (_camera, _at, _fov, _lens) = (camera, at, fov, new Lens(fov, -at.z, start));
    }

    internal static void Zoom(float wheel)
    {
        if (_lens == null || _camera == null) return;
        var mouse = Input.mousePosition;
        _lens.Zoom(Mathf.Clamp(wheel, -3, 3), 2 * mouse.x / Screen.width - 1, 2 * mouse.y / Screen.height - 1, _camera.aspect);
        _camera.fieldOfView = _lens.Fov;
        _camera.transform.localPosition = _at + _camera.transform.localRotation * new Vector3(_lens.X, _lens.Y, 0);
    }

    internal static void End()
    {
        if (_lens != null && _camera != null)
        {
            _camera.fieldOfView = _fov;
            _camera.transform.localPosition = _at;
        }
        _lens = null;
        _camera = null;
    }
}
