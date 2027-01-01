using UnityEngine;

namespace WeaponCharms.Client;

// Copia translucida del soporte con su charm. Solo es un dibujo: no es un objeto del juego
internal sealed class Ghost
{
    internal const string Name = "fantasma_charm";
    private readonly GameObject _root;
    private readonly System.Collections.Generic.List<Mesh> _own = new();

    internal Ghost(Mount mount, Pose pose)
    {
        _root = new GameObject(Name) { layer = mount.Bone.gameObject.layer };
        _root.transform.SetParent(mount.Frame, false);
        Copy(mount.Bone, _root.transform, Scan.GhostMaterial);
        Put(pose);
    }

    internal void Put(Pose pose)
    {
        if (_root != null) Plugin.Put(_root.transform, pose);
    }

    internal void Remove()
    {
        foreach (var mesh in _own)
            if (mesh != null) Object.Destroy(mesh);
        _own.Clear();
        if (_root == null) return;
        _root.SetActive(false);
        Object.Destroy(_root);
    }

    private void Copy(Transform from, Transform to, Material material)
    {
        for (var i = 0; i < from.childCount; i++)
        {
            var child = from.GetChild(i);
            if (!child.gameObject.activeSelf) continue;
            // Con otro nombre, para que el juego no lo tome por una ranura de verdad
            var isHook = child.name == AttachPatch.CharmSlot;
            var copy = new GameObject(isHook ? "fantasma_gancho" : child.name) { layer = child.gameObject.layer }.transform;
            copy.SetParent(to, false);
            copy.localPosition = child.localPosition;
            copy.localRotation = child.localRotation;
            copy.localScale = child.localScale;
            var filter = child.GetComponent<MeshFilter>();
            var renderer = child.GetComponent<MeshRenderer>();
            if (filter != null && renderer != null && !DressedTag.Hides(renderer))
            {
                var mesh = filter.sharedMesh;
                // La cadena de un dogtag se redibuja sin parar: el fantasma se queda con como esta ahora
                if (child.name == DressedTag.ChainName) _own.Add(mesh = Object.Instantiate(mesh.Cast<Object>()).Cast<Mesh>());
                copy.gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
                // Un charm puede llevar varios materiales, uno por parte de la malla
                var skins = renderer.sharedMaterials;
                if (material != null) for (var k = 0; k < skins.Length; k++) skins[k] = material;
                copy.gameObject.AddComponent<MeshRenderer>().sharedMaterials = skins;
            }
            Copy(child, copy, material);
            // Cuelga y choca con el arma igual que el de verdad
            if (isHook) Plugin.Track(copy);
        }
    }
}
