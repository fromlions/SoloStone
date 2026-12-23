using System;
using UnityEngine;

// Flat pieces of light over the draft screen: the best pick's edge (NativeDraftFlag) and the target lines (NativeDraftMarks).
internal static class NativeDraftLight
{
    internal static Renderer Quad(string name, Transform parent, Material material)
    {
        var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
        UnityEngine.Object.Destroy(quad.GetComponent<Collider>());
        quad.name = name;
        quad.transform.SetParent(parent, true);
        quad.transform.eulerAngles = new Vector3(90, 0, 0);
        var drawn = quad.GetComponent<Renderer>();
        drawn.sharedMaterial = material;
        return drawn;
    }

    internal static Material Material(Texture2D picture, Color color)
    {
        var shader = Shader.Find("Hero/Particle/Particle Additive") ?? throw new InvalidOperationException("No shader for the draft lights.");
        var material = new Material(shader) { mainTexture = picture, hideFlags = HideFlags.HideAndDontSave };
        material.SetColor("_Color", color);
        return material;
    }

    // brightness: 0 to 1 for a pixel, counted from the lower left.
    internal static Texture2D Picture(int width, int height, Func<int, int, float> brightness)
    {
        var pixels = new Color[width * height];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                float bright = brightness(x, y);
                pixels[y * width + x] = new Color(bright, bright, bright, bright);
            }
        var picture = new Texture2D(width, height, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
        picture.SetPixels(pixels); picture.Apply();
        return picture;
    }
}
