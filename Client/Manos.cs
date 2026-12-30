using System;
using System.Collections.Generic;
using System.Reflection;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;
using NQ = System.Numerics.Quaternion;
using NV = System.Numerics.Vector3;

namespace WeaponCharms.Client;

// Donde estan las manos de un jugador respecto a su arma, como palos redondeados: tres por dedo, cuatro para la palma
// y tres para la base del pulgar, la muneca y el antebrazo.
// Los grosores salen de medir los modelos de manos del juego, con guantes incluidos
internal sealed class Hands
{
    private const int PerHand = 22;
    private const float Reach = 0.33f;           // de la palma al soporte: mas lejos no llega ningun dedo
    private static readonly float[] Thick = { 0.013f, 0.012f, 0.010f }, Thumb = { 0.017f, 0.015f, 0.012f }, Little = { 0.011f, 0.011f, 0.0085f };
    private const float Palm = 0.016f, Tip = 0.029f, Heel = 0.022f, Wrist = 0.040f, Arm = 0.050f;

    private static readonly Dictionary<IntPtr, List<Hands>> All = new();
    private static readonly Finger[] Nobody = Array.Empty<Finger>();
    private static int _errors, _logs;

    private readonly Player _player;
    private readonly Transform _weapon, _bone;
    private readonly Transform[][] _joints = new Transform[2][];       // la palma y luego los dedos, de tres en tres
    private readonly Transform[][] _arms = new Transform[2][];         // de la muneca hacia el codo
    private readonly Finger[] _found = new Finger[2 * PerHand];
    private bool _near;
    private int _frame = -9;

    internal static bool Any => All.Count > 0 && _errors < 5;

    private Hands(Player player, Transform weapon, Transform bone)
    {
        (_player, _weapon, _bone) = (player, weapon, bone);
        var bones = player.PlayerBones;
        _joints[0] = Fingers(bones.LeftPalm);
        _joints[1] = Fingers(bones.RightPalm);
        _arms[0] = Forearm(bones.LeftPalm);
        _arms[1] = Forearm(bones.RightPalm);
        if (_logs++ < 3) Plugin.L.LogInfo($"Manos: {Count(0)} y {Count(1)} dedos, antebrazos {_arms[0].Length} y {_arms[1].Length}");
    }

    private int Count(int hand) => _joints[hand] == null ? 0 : (_joints[hand].Length - 1) / 3;

    private static Transform[] Fingers(Transform palm)
    {
        if (palm == null) return null;
        var all = new List<Transform> { palm };
        for (var i = 0; i < palm.childCount && all.Count < 16; i++)
        {
            var one = palm.GetChild(i);
            if (!one.name.Contains("Digit")) continue;
            var two = Next(one);
            var three = two == null ? null : Next(two);
            if (three == null) continue;
            all.Add(one);
            all.Add(two);
            all.Add(three);
        }
        return all.Count > 1 ? all.ToArray() : null;
    }

    // Los dos huesos del antebrazo mas cercanos a la muneca
    private static Transform[] Forearm(Transform palm)
    {
        var all = new List<Transform>();
        for (var bone = palm == null ? null : palm.parent; bone != null && all.Count < 2 && bone.name.Contains("Forearm"); bone = bone.parent) all.Add(bone);
        return all.ToArray();
    }

    private static Transform Next(Transform joint)
    {
        for (var i = 0; i < joint.childCount; i++)
            if (joint.GetChild(i).name.Contains("Digit")) return joint.GetChild(i);
        return null;
    }

    internal static Hands Of(Player player, Transform weapon, Transform bone)
    {
        var hands = new Hands(player, weapon, bone);
        if (hands._joints[0] == null && hands._joints[1] == null) return null;
        if (!All.TryGetValue(player.Pointer, out var list)) All[player.Pointer] = list = new List<Hands>();
        list.Add(hands);
        return hands;
    }

    internal bool Fits(Player player) => _player != null && player != null && _player.Pointer == player.Pointer;

    internal void Drop()
    {
        if (!All.TryGetValue(_player.Pointer, out var list)) return;
        list.Remove(this);
        if (list.Count == 0) All.Remove(_player.Pointer);
    }

    // El jugador ya ha terminado de colocar brazos y dedos en este fotograma
    internal static void Placed(Player player)
    {
        if (!All.TryGetValue(player.Pointer, out var list)) return;
        try
        {
            foreach (var hands in list) hands.Look();
        }
        catch (Exception e)
        {
            _errors++;
            Plugin.L.LogError(e);
        }
    }

    private void Look()
    {
        _near = false;
        // Colgada a la espalda o ya sin modelo
        if (_weapon == null || _bone == null || !_bone.gameObject.activeInHierarchy) return;
        _frame = Time.frameCount;
        var mount = _bone.position;
        for (var h = 0; h < 2; h++)
        {
            var joints = _joints[h];
            var from = h * PerHand;
            Array.Clear(_found, from, PerHand);
            if (joints == null || joints[0] == null) continue;
            var center = joints[0].position;
            if ((center - mount).sqrMagnitude > Reach * Reach) continue;
            _near = true;
            var palm = Weapon(center);
            var n = from;
            // El puno del guante y la manga
            var arm = _arms[h];
            var end = palm;
            for (var i = 0; i < arm.Length; i++)
            {
                if (arm[i] == null) break;
                var bone = Weapon(arm[i].position);
                _found[n++] = new Finger { A = end, B = bone, R = i == 0 ? Wrist : Arm };
                end = bone;
            }
            for (var i = 1; i + 2 < joints.Length; i += 3)
            {
                var which = joints[i].name;
                var digit = which.Length > 1 ? which[^2] : '0';
                var thick = digit == '1' ? Thumb : digit == '5' ? Little : Thick;
                NV a = Weapon(joints[i].position), b = Weapon(joints[i + 1].position), c = Weapon(joints[i + 2].position);
                // La punta sigue la direccion de la ultima falange
                var way = joints[i + 2].TransformPoint(joints[i + 2].localPosition);
                var tip = Weapon(way) - c;
                var long_ = tip.Length();
                tip = long_ > 1e-5f ? c + tip * ((Tip - thick[2]) / long_) : c;
                _found[n++] = new Finger { A = a, B = b, R = thick[0] };
                _found[n++] = new Finger { A = b, B = c, R = thick[1] };
                _found[n++] = new Finger { A = c, B = tip, R = thick[2] };
                if (n < from + PerHand) _found[n++] = new Finger { A = palm, B = a, R = digit == '1' ? Heel : Palm };
            }
        }
    }

    private NV Weapon(Vector3 at)
    {
        var p = _weapon.InverseTransformPoint(at);
        return new NV(p.x, p.y, p.z);
    }

    // Lo ultimo que se vio, pasado a los ejes del soporte
    internal Finger[] Seen(NV at, NQ turn, ref Finger[] into)
    {
        if (!_near || Time.frameCount - _frame > 2) return Nobody;
        if (into == null || into.Length != _found.Length) into = new Finger[_found.Length];
        for (var i = 0; i < _found.Length; i++)
        {
            var f = _found[i];
            // Hueco sin usar: lejos, que no toque nada
            into[i] = f.R == 0 ? new Finger { A = new NV(9), B = new NV(9) } : new Finger { A = at + NV.Transform(f.A, turn), B = at + NV.Transform(f.B, turn), R = f.R };
        }
        return into;
    }
}

// Al terminar el jugador su fotograma, con los dedos ya en su sitio
public class HandsPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Player), nameof(Player.LateUpdate));

    [PatchPostfix]
    public static void Postfix(Player __instance)
    {
        if (Hands.Any) Hands.Placed(__instance);
    }
}

// Cada disparo de cualquiera que lleve un charm en el arma
public class ShotPatch : ModulePatch
{
    private static int _errors, _logs;

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Player), nameof(Player.OnMakingShot));

    [PatchPostfix]
    public static void Postfix(Player __instance)
    {
        if (_errors >= 5) return;
        try
        {
            var weapon = __instance.HandsController?.Item?.TryCast<Weapon>();
            if (weapon == null || !Plugin.HasMount(weapon)) return;
            // Un subfusil empuja menos que una escopeta
            var strength = Mathf.Clamp(Mathf.Sqrt(weapon.Template.TryCast<WeaponTemplate>()?.RecoilForceUp / 120 ?? 1), 0.7f, 1.6f);
            var count = SwingDriver.Shot(weapon.Id.ToString(), strength);
            if (_logs++ < 3) Plugin.L.LogInfo($"Disparo: fuerza {strength:F2}, charms movidos {count}");
        }
        catch (Exception e)
        {
            _errors++;
            Plugin.L.LogError(e);
        }
    }
}
