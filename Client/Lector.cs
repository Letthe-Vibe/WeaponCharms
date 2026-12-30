using System;
using System.Runtime.InteropServices;
using UnityEngine;

// Lee los triangulos de una malla que el juego solo guarda en la tarjeta grafica
public static class Lector
{
    private const int Width = 2048;

    // Nueve numeros por triangulo, en las coordenadas de la malla
    public static float[] Read(Mesh mesh, Material mat, out int missing)
    {
        var corners = 0;
        for (var i = 0; i < mesh.subMeshCount; i++) corners += (int)mesh.GetIndexCount(i);
        missing = corners;
        var result = new float[corners * 3];
        if (corners == 0) return result;
        var height = (corners + Width - 1) / Width;
        var rt = RenderTexture.GetTemporary(Width, height, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
        var before = RenderTexture.active;
        Texture2D tex = null;
        try
        {
            RenderTexture.active = rt;
            GL.Clear(false, true, new Color(0, 0, 0, 0));
            var first = 0;
            for (var i = 0; i < mesh.subMeshCount; i++)
            {
                mat.SetVector("_Lector", new Vector4(first, Width, height, 0));
                if (!mat.SetPass(0)) throw new Exception("el shader no se puede usar");
                Graphics.DrawMeshNow(mesh, Matrix4x4.identity, i);
                first += (int)mesh.GetIndexCount(i);
            }
            tex = new Texture2D(Width, height, TextureFormat.RGBAFloat, false, true);
            tex.ReadPixels(new Rect(0, 0, Width, height), 0, 0, false);
            var px = MemoryMarshal.Cast<byte, float>(Bytes(tex));
            for (var i = 0; i + 3 < px.Length; i += 4)
            {
                var n = (int)px[i + 3] - 1;
                if (n < 0 || n >= corners) continue;
                result[n * 3] = px[i]; result[n * 3 + 1] = px[i + 1]; result[n * 3 + 2] = px[i + 2];
                missing--;
            }
            return result;
        }
        finally
        {
            RenderTexture.active = before;
            RenderTexture.ReleaseTemporary(rt);
            if (tex != null) UnityEngine.Object.DestroyImmediate(tex);
        }
    }

#if UNITY_EDITOR
    private static Span<byte> Bytes(Texture2D t) => t.GetRawTextureData();
#else
    private static Span<byte> Bytes(Texture2D t) => ((byte[])t.GetRawTextureData()).AsSpan();
#endif
}
