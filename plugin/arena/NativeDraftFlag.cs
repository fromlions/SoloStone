using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Hearthstone.DataModels;
using Hearthstone.UI;
using UnityEngine;

// One rating of the draft assistant: the client's own class banner (the HeroLabel under each hero of a draft) with a number on it,
// coloured by how good the number is. It hangs wherever the caller puts its top. A rolling flag rolls down when it appears, up and down
// again when its number changes, and up when it goes; the others just change. An ornament of the client can take the banner's place.
internal sealed class NativeDraftFlag
{
    private static readonly FieldInfo ScoreText = AccessTools.Field(typeof(HeroLabel), "m_classText"), LineText = AccessTools.Field(typeof(HeroLabel), "m_nameText");
    private const string PlaqueName = "ClassNameBanner_ArenaMesh", ShadowName = "HP_Shadow", LineName = "HeroNameText";
    // World scale of a flag beside a card of normal width, and how much larger the client's two texts are drawn on it.
    private const float Size = 5.2f, ScoreSize = 2.6f, LineSize = 1.7f;
    // From the flag's top edge up to its own origin.
    private const float Rise = 1.9f;

    internal static readonly Color OnWood = Color.white, OnMarble = new Color(.22f, .16f, .20f);
    private static readonly Color[] Tiers = {
        new Color(.30f, .30f, .33f),   // not rated
        new Color(.80f, .50f, .05f),   // best
        new Color(.12f, .48f, .16f),
        new Color(.10f, .30f, .62f),
        new Color(.38f, .38f, .42f),
        new Color(.45f, .10f, .08f),   // worst
    };

    private readonly bool rolls;
    private readonly int layer;
    private readonly GameObject root;
    private NativeDraftNote note;
    private readonly HeroLabel label;
    private readonly Widget plate;
    private Transform score;
    private Renderer plaque, glow;
    // What it shows and what it should show.
    private string shown, wanted;
    // Top edge and scale, kept for rolling up.
    private Vector3 hung;
    private float width;
    // 0 rolled up .. 1 all the way down.
    private float open;
    private const float RollSeconds = .16f;

    // parent and layer: for a flag that is not on the draft screen itself.
    internal NativeDraftFlag(DraftDisplay display, string name, bool rolls, Transform parent = null, int layer = -1)
    {
        this.rolls = rolls; this.layer = layer;
        root = GameUtils.InstantiateGameObject(display.m_heroLabelPrefab) as GameObject ?? throw new InvalidOperationException("Draft flag did not load.");
        root.name = name;
        root.transform.SetParent(parent != null ? parent : display.transform, true);
        root.transform.eulerAngles = Vector3.zero;
        label = root.GetComponent<HeroLabel>();
        plate = root.GetComponentInChildren<Widget>(true);
    }

    // ---- An ornament in place of the banner.

    // From the flag's top down to the ornament's middle.
    private const float OrnamentDrop = 1.5f;
    private Renderer ornament;
    private float ornamentWidth;

    // find: any copy of the ornament on the client's screens, shown or not. The banner stays until there is one.
    // digits: how much larger than on a banner the number is.
    internal void Wear(Func<Renderer> find, float size, float digits = 1)
    {
        if (ornament != null || plaque == null) return;
        var source = find();
        if (source == null || !(source.GetComponent<MeshFilter>() is MeshFilter shape) || shape.sharedMesh == null) return;
        var copy = new GameObject("Ornament");
        copy.transform.SetParent(root.transform, false);
        copy.transform.rotation = source.transform.rotation;
        copy.AddComponent<MeshFilter>().sharedMesh = shape.sharedMesh;
        ornament = copy.AddComponent<MeshRenderer>();
        ornament.sharedMaterials = source.sharedMaterials;
        ornamentWidth = size;
        score.localScale *= digits;
        plaque.enabled = false;
        shown = null;
    }

    private void PlaceOrnament()
    {
        ornament.gameObject.layer = plaque.gameObject.layer;
        float wide = ornament.bounds.size.x;
        if (wide > 0 && Mathf.Abs(wide - ornamentWidth * width) > .01f) ornament.transform.localScale *= ornamentWidth * width / wide;
        // Its highest point stays under the number: the crystal is thick.
        Bounds now = ornament.bounds;
        ornament.transform.position += new Vector3(hung.x - now.center.x, plaque.bounds.max.y - now.max.y, hung.z - OrnamentDrop * width - now.center.z);
    }

    internal bool Alive => root != null;
    // Rolling, or waiting for the client to finish the banner.
    internal bool Busy => root != null && root.activeSelf && (shown != wanted || open > 0 && open < 1);
    internal void Destroy() { note?.Close(); if (root != null) UnityEngine.Object.Destroy(root); }

    // corner: from the flag's top to the upper left corner of its tooltip.
    // below: the area stays under this height, so that it takes no press meant for the card above it.
    internal void Explain(Vector3 corner, Func<string> title, Func<string> text, float below = float.MaxValue)
    {
        if (plaque == null) return;
        if (note == null) note = new NativeDraftNote(root);
        // The client moves a widget off its loading layer once it is ready.
        root.layer = plaque.gameObject.layer;
        Bounds over = (ornament != null ? ornament : plaque).bounds;
        over.max = new Vector3(over.max.x, over.max.y, Mathf.Min(over.max.z, below));
        note.Place(over, hung + corner, title, text);
    }

    // On every draw that does not show it: rolls up, then goes.
    internal void Hide()
    {
        if (root == null || !root.activeSelf) return;
        note?.Close();
        Roll(false);
        if (open <= 0) root.SetActive(false); else Hang();
    }

    // On every draw that shows it. top: the middle of the edge it hangs from. scale: 1 beside a card of normal width.
    internal void Show(Vector3 top, float scale, string number, int tier, string line, Color ink, bool best = false)
    {
        if (!root.activeSelf) { root.SetActive(true); open = 0; }
        hung = top; width = scale;
        string next = wanted = number + "|" + tier + "|" + line;
        if ((open <= 0 || !rolls) && shown != next && plate.IsReady) Write(number, tier, line, next);
        Roll(shown == next);
        // Everything is measured on the whole flag; only then is it rolled.
        float rolled = open;
        if (layer >= 0 && plaque != null && plaque.gameObject.layer != layer) ProfileFormKit.SetLayer(root, layer);
        open = 1; Hang();
        label.SetNameColor(ink);
        if (ornament != null) PlaceOrnament();
        Centre(top.z);
        Glow(best && shown == next);
        open = rolled; Hang();
    }

    private void Roll(bool down) => open = !rolls ? (down ? 1 : 0)
        : Mathf.Clamp01(open + (down ? 1 : -1) * Mathf.Min(Time.unscaledDeltaTime, .05f) / RollSeconds);

    // The upper edge stays where it is.
    private void Hang()
    {
        float length = Mathf.Max(.001f, Mathf.SmoothStep(0, 1, open));
        root.transform.position = hung + new Vector3(0, 0, Rise * width * length);
        root.transform.localScale = new Vector3(1, 1, length) * (Size * width);
    }

    private void Write(string number, int tier, string line, string state)
    {
        // The number's text belongs to the nested widget and is only known when that is ready (as DraftDisplay does it).
        if (score == null)
        {
            var text = plate.GetComponentInChildren(ScoreText.FieldType, true);
            ScoreText.SetValue(label, text);
            score = text.transform;
            score.localScale *= ScoreSize;
            root.transform.Find(LineName).localScale *= LineSize;
            var parts = plate.GetComponentsInChildren<MeshRenderer>(true);
            plaque = parts.First(part => part.name == PlaqueName);
            // The banner shows a hero power's shadow once it reacts to the pointer.
            foreach (var part in parts.Where(part => part.name == ShadowName)) part.enabled = false;
        }
        label.UpdateText(line, number);
        plate.BindDataModel(new ArenaClassBannerDataModel { Color = Tiers[tier], Text = number });
        shown = state;
    }

    // Puts a rating on a banner the client hung itself, in place of its word. Returns what puts the word back, or null while the
    // client has not filled the banner yet.
    internal static Action Rate(HeroLabel banner, string number, int tier)
    {
        var plate = banner.GetComponentInChildren<Widget>(true);
        if (plate == null || !plate.IsReady || !(ScoreText.GetValue(banner) is Component text) || text == null
            || !(plate.GetDataModel<ArenaClassBannerDataModel>() is ArenaClassBannerDataModel before)) return null;
        string line = ProfileFormKit.TextOf(LineText.GetValue(banner) as Component);
        Vector3 size = text.transform.localScale;
        banner.UpdateText(line, number);
        plate.BindDataModel(new ArenaClassBannerDataModel { Color = Tiers[tier], Text = number });
        text.transform.localScale = size * RatedSize;
        return () => {
            if (banner == null) return;
            banner.UpdateText(line, before.Text);
            plate.BindDataModel(before);
            text.transform.localScale = size;
        };
    }

    private const float RatedSize = 1.5f;

    // Centres the drawn digits on the visible part of the banner. The font leaves room above the digits (headroom: share of the
    // text's height), and the banner narrows to a point, so its lower part (low: share of its height) does not count.
    private void Centre(float edge)
    {
        if (score == null) return;
        var digits = score.GetComponentsInChildren<MeshRenderer>(false).FirstOrDefault(part => part.enabled && part.bounds.size.x > 0);
        if (digits == null) return;
        const float low = .42f, headroom = .11f;
        Bounds cloth = plaque.bounds, text = digits.bounds;
        var middle = ornament != null ? ornament.bounds.center + new Vector3(0, 0, text.size.z * headroom)
            : new Vector3(cloth.center.x, 0, (Mathf.Min(cloth.max.z, edge) + cloth.min.z + cloth.size.z * low) / 2);
        var off = new Vector3(middle.x - text.center.x, 0, middle.z - text.center.z);
        if (off.sqrMagnitude > .0004f) score.position += off;
    }

    // ---- The best pick's white edge, like the one the client gives a card under the pointer.

    // The banner's visible outline inside its mesh's bounds, in shares of the bounds' width with the middle at 0: straight sides and a
    // bottom that curves to a blunt point. The top runs on under the card.
    private const float HalfWidth = .419f, Middle = -.013f, Top = .309f, Corner = -.075f, Point = -.178f;
    // The picture reaches this far past the bounds, and the light this far past the outline (same unit).
    private const float Margin = .06f, Reach = .045f;
    // Shared by all flags.
    private static Material glowMaterial;

    private void Glow(bool on)
    {
        if (glow == null)
        {
            if (!on || plaque == null) return;
            if (glowMaterial == null) glowMaterial = NativeDraftLight.Material(GlowTexture(), Color.white);
            glow = NativeDraftLight.Quad("Glow", root.transform, glowMaterial);
        }
        if (glow.gameObject.activeSelf != on) glow.gameObject.SetActive(on);
        if (!on) return;
        // Over the banner's shadow, on the banner's layer: the client moves a widget off its loading layer once it is ready.
        Bounds cloth = plaque.bounds;
        Vector3 scale = root.transform.lossyScale;
        float side = cloth.size.x * (1 + 2 * Margin);
        glow.gameObject.layer = plaque.gameObject.layer;
        glow.transform.position = new Vector3(cloth.center.x, cloth.max.y + .02f, cloth.center.z);
        glow.transform.localScale = new Vector3(side / scale.x, side / scale.z, 1);
    }

    private static Texture2D GlowTexture()
    {
        const int size = 64, steps = 12;
        var outline = new List<Vector2> { new Vector2(Middle - HalfWidth, Top) };
        for (int i = 0; i <= steps; i++)
        {
            float across = 2f * i / steps - 1;
            outline.Add(new Vector2(Middle + across * HalfWidth, Mathf.Lerp(Point, Corner, across * across)));
        }
        outline.Add(new Vector2(Middle + HalfWidth, Top));
        return NativeDraftLight.Picture(size, size, (x, y) => {
            var at = new Vector2((x + .5f) / size - .5f, (y + .5f) / size - .5f) * (1 + 2 * Margin);
            float across = (at.x - Middle) / HalfWidth;
            bool inside = Mathf.Abs(across) < 1 && at.y > Mathf.Lerp(Point, Corner, across * across);
            if (at.y > Top || inside) return 0;
            float near = float.MaxValue;
            for (int i = 1; i < outline.Count; i++) near = Mathf.Min(near, Distance(at, outline[i - 1], outline[i]));
            return Mathf.Clamp01(1.35f * (1 - near / Reach));
        });
    }

    private static float Distance(Vector2 point, Vector2 from, Vector2 to)
    {
        Vector2 line = to - from;
        return (point - from - line * Mathf.Clamp01(Vector2.Dot(point - from, line) / line.sqrMagnitude)).magnitude;
    }
}
