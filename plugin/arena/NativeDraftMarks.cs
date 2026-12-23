using System;
using System.Collections.Generic;
using UnityEngine;

// A faint line of light in each bar of the mana curve, at the number of cards an average finished deck has there. Pointing at the bars
// explains the lines.
internal sealed class NativeDraftMarks
{
    // The client's bars are full at ten cards (DraftManaCurve.MAX_CARDS).
    private const float FullBar = 10f;
    // Shares of a bar's height and width.
    private const float Thickness = .05f, Breadth = .86f;
    private static readonly Color Light = new Color(.20f, .62f, .60f);
    private static Material material;

    private readonly GameObject root;
    private readonly NativeDraftNote note;
    private readonly List<Transform> marks = new List<Transform>();

    internal NativeDraftMarks(DraftDisplay display)
    {
        root = new GameObject("SoloStoneDraftMarks");
        root.transform.SetParent(display.transform, false);
        note = new NativeDraftNote(root);
    }

    internal void Destroy() => note.Destroy();
    internal void Hide() { if (root != null) note.Hide(); }

    // bars: left to right; counts: cards per bar; corner: from the bars' upper left corner to that of the tooltip.
    internal void Show(IReadOnlyList<MeshRenderer> bars, IReadOnlyList<double> counts, Vector3 corner)
    {
        if (root == null || bars.Count != counts.Count) return;
        Bounds all = bars[0].bounds;
        all.Encapsulate(bars[bars.Count - 1].bounds);
        root.layer = bars[0].gameObject.layer;
        note.Place(all, new Vector3(all.min.x, all.max.y, all.max.z) + corner, () => DraftAdviceText.MarksTitle, () => DraftAdviceText.MarksMeaning);
        while (marks.Count < bars.Count) marks.Add(Mark());
        for (int i = 0; i < bars.Count; i++)
        {
            // Less than half a card is no target.
            marks[i].gameObject.SetActive(counts[i] >= .5);
            Bounds bar = bars[i].bounds;
            Vector3 scale = root.transform.lossyScale;
            float high = Mathf.Clamp01((float)counts[i] / FullBar);
            marks[i].gameObject.layer = bars[i].gameObject.layer;
            marks[i].position = new Vector3(bar.center.x, bar.max.y + .05f, bar.min.z + bar.size.z * high);
            marks[i].localScale = new Vector3(bar.size.x * Breadth / scale.x, bar.size.z * Thickness / scale.z, 1);
        }
    }

    private Transform Mark()
    {
        if (material == null) material = NativeDraftLight.Material(Line(), Light);
        return NativeDraftLight.Quad("Mark", root.transform, material).transform;
    }

    // Brightest in the middle of its height, and fading at both ends.
    private static Texture2D Line()
    {
        const int width = 32, height = 16;
        return NativeDraftLight.Picture(width, height, (x, y) => {
            float across = Mathf.Abs((x + .5f) / width * 2 - 1), up = Mathf.Abs((y + .5f) / height * 2 - 1);
            return Mathf.Clamp01(3 * (1 - across)) * (1 - up) * (1 - up);
        });
    }
}
