using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// The draft screen's title plate as a dropdown that chooses when ratings show (DraftAdviceMode): the plate's own words name the choice,
// and the arrow and the list are the client's own dropdown from Options, copied from the raw prefab (ProfileFormKit loads it the same
// way). Without it the ratings still work and the choice can be made in the config.
internal sealed class NativeDraftRatingsMenu
{
    // Sizes and places on the title plate of each layout. The phone's plate is shorter for its words, so they move over for the arrow.
    private sealed class Layout { internal float ArrowRight, ArrowDown, ArrowWidth, PressWidth, PressHeight, ListWidth, ListDrop, WordsRight, HelpWidth; }
    private static readonly Layout Desktop = new Layout {
        ArrowRight = 7.6f, ArrowDown = -.23f, ArrowWidth = 2.35f, PressWidth = 17f, PressHeight = 2f, ListWidth = 13f, ListDrop = 2.05f, HelpWidth = 1.9f };
    private static readonly Layout Phone = new Layout {
        ArrowRight = 9.6f, ArrowDown = -.25f, ArrowWidth = 3.1f, PressWidth = 23f, PressHeight = 3f, ListWidth = 19.5f, ListDrop = 2.4f, WordsRight = -1.1f, HelpWidth = 2.9f };
    private const float Lift = 1f;
    // The list's border, against its width.
    private const float Border = .065f;
    private const string GlowName = "InfoButtonGlowQuad";
    // The render queue of the list's paper: after the numbers on the cards, which are drawn late.
    private const int AfterCards = 4000;

    private readonly Component title;
    private readonly string titleWords;
    private readonly Vector3 titleHome;
    private readonly Layout layout;
    private readonly DropdownControl menu;
    private readonly Renderer help;
    private bool arrowSized;
    // The list's own copies of its materials: freed with the menu.
    private readonly HashSet<Material> inks = new HashSet<Material>();

    // Asks for the prefab; made runs later, or failed when the menu cannot be built.
    internal static void Load(DraftDisplay display, Component title, DraftAdviceMode mode, Action<DraftAdviceMode> choose, Action explain,
        Action<NativeDraftRatingsMenu> made, Action<Exception> failed)
    {
        try
        {
            NativeRewardUI.LoadRaw(ProfileFormKit.OptionsPrefab, raw => {
                try { if (display != null && title != null) made(new NativeDraftRatingsMenu(raw, display, title, mode, choose, explain)); }
                catch (Exception error) { failed(error); }
            });
        }
        catch (Exception error) { failed(error); }
    }

    private NativeDraftRatingsMenu(GameObject raw, DraftDisplay display, Component title, DraftAdviceMode mode, Action<DraftAdviceMode> choose, Action explain)
    {
        var source = raw?.GetComponent<OptionsMenu>()?.m_graphicsRes ?? throw new InvalidOperationException("Options dropdown missing");
        this.title = title;
        titleWords = ProfileFormKit.TextOf(title);
        titleHome = title.transform.localPosition;
        layout = UniversalInputManager.UsePhoneUI ? Phone : Desktop;
        menu = UnityEngine.Object.Instantiate(source.gameObject, display.transform).GetComponent<DropdownControl>();
        try
        {
            menu.name = "SoloStoneDraftRatings";
            ProfileFormKit.SetLayer(menu.gameObject, title.gameObject.layer);
            menu.transform.rotation = source.transform.rotation;
            menu.setItemTextCallback(value => DraftAdviceText.ModeName((DraftAdviceMode)value));
            foreach (object choice in Enum.GetValues(typeof(DraftAdviceMode))) menu.addItem(choice);
            menu.setSelection(mode);
            menu.setItemChosenCallback((value, _) => choose((DraftAdviceMode)value));
            menu.gameObject.SetActive(true);
            // The plate is the box and its words are the choice: only the arrow and the list of the dropdown are drawn.
            foreach (var part in menu.GetComponents<Renderer>()) part.enabled = false;
            foreach (Component text in menu.GetComponentsInChildren(ProfileFormKit.TextType, true))
                if (!text.transform.IsChildOf(menu.m_menu.transform)) text.gameObject.SetActive(false);
            help = Help(display, explain);
            // One press area, the plate: two on top of each other keep taking the pointer from one another. It passes the pointer on, so
            // that the arrow lights up and sounds as the client's own buttons do.
            foreach (var part in menu.m_button.GetComponentsInChildren<Collider>(true)) part.enabled = false;
            menu.m_selectedItem.AddEventListener(UIEventType.ROLLOVER, _ => menu.m_button.TriggerOver());
            menu.m_selectedItem.AddEventListener(UIEventType.ROLLOUT, _ => menu.m_button.TriggerOut());
        }
        catch { UnityEngine.Object.Destroy(menu.gameObject); throw; }
    }

    // The round question mark of the Arena's landing page with its glow, copied onto the list. Null when the client has none.
    private Renderer Help(DraftDisplay display, Action open)
    {
        var source = display.transform.root.GetComponentsInChildren<MeshRenderer>(true).FirstOrDefault(part => part.name == "InfoButton_mesh");
        if (source == null || !NativeDraftHelp.Available(display)) return null;
        var copy = UnityEngine.Object.Instantiate(source.gameObject, menu.m_menu.transform);
        copy.name = "SoloStoneDraftHelpButton";
        copy.transform.rotation = source.transform.rotation;
        ProfileFormKit.SetLayer(copy, title.gameObject.layer);
        var glow = copy.transform.Find(GlowName);
        copy.AddComponent<BoxCollider>();
        var press = copy.AddComponent<PegUIElement>();
        press.AddEventListener(UIEventType.ROLLOVER, _ => { if (glow != null) glow.gameObject.SetActive(true); });
        press.AddEventListener(UIEventType.ROLLOUT, _ => { if (glow != null) glow.gameObject.SetActive(false); });
        press.AddEventListener(UIEventType.RELEASE, _ => {
            if (glow != null) glow.gameObject.SetActive(false);
            menu.onUserCancelled();
            open();
        });
        return copy.GetComponent<Renderer>();
    }

    // In the lower right corner of the list, inside its border.
    private void PlaceHelp(IEnumerable<Renderer> paper)
    {
        Bounds sheet = paper.Select(part => part.bounds).Aggregate((all, part) => { all.Encapsulate(part); return all; });
        float wide = help.bounds.size.x;
        if (wide > 0 && Mathf.Abs(wide - layout.HelpWidth) > .05f) help.transform.localScale *= layout.HelpWidth / wide;
        float inside = layout.HelpWidth / 2 + layout.ListWidth * Border;
        help.transform.position += new Vector3(sheet.max.x - inside, sheet.max.y + Lift, sheet.min.z + inside) - help.bounds.center;
    }

    private static bool IsLight(Component part) =>
        part.name.IndexOf("glow", StringComparison.OrdinalIgnoreCase) >= 0 || part.name.IndexOf("highlight", StringComparison.OrdinalIgnoreCase) >= 0;

    internal bool Alive => menu != null && title != null;
    internal PegUIElement Button => Alive ? menu.m_button : null;
    internal bool Open => Alive && menu.isMenuShown();
    // The middle of the title plate.
    internal Vector3 Plate => title.transform.parent.TransformPoint(titleHome);

    internal void Destroy()
    {
        if (title != null) { ProfileFormKit.SetText(title, titleWords); title.transform.localPosition = titleHome; }
        foreach (var ink in inks) UnityEngine.Object.Destroy(ink);
        if (menu != null) UnityEngine.Object.Destroy(menu.gameObject);
    }

    internal void Select(DraftAdviceMode mode) => menu.setSelection(mode);

    // On every draw, because the plate slides with the draft screen. Inactive: hides the menu and restores the title.
    internal void Show(bool active, DraftAdviceMode mode)
    {
        if (menu.gameObject.activeSelf != active) menu.gameObject.SetActive(active);
        string words = active ? DraftAdviceText.Title(mode) : titleWords;
        if (ProfileFormKit.TextOf(title) != words) ProfileFormKit.SetText(title, words);
        Vector3 plate = Plate;
        title.transform.position = plate + new Vector3(active ? layout.WordsRight : 0, 0, 0);
        if (!active) return;
        menu.transform.position = plate + new Vector3(0, Lift, 0);
        if (!arrowSized)
        {
            // Once, and without the light the client puts around a button under the pointer: that is wider.
            var arrow = menu.m_button.GetComponentsInChildren<MeshRenderer>(false).Where(part => !IsLight(part)).ToArray();
            float wide = arrow.Length == 0 ? 0 : arrow.Max(part => part.bounds.max.x) - arrow.Min(part => part.bounds.min.x);
            if (arrowSized = wide > 0) menu.m_button.transform.localScale *= layout.ArrowWidth / wide;
        }
        menu.m_button.transform.position = new Vector3(plate.x + layout.ArrowRight, menu.m_button.transform.position.y, plate.z + layout.ArrowDown);
        if (menu.m_selectedItem.GetComponent<BoxCollider>() is BoxCollider press && press != null)
        {
            // A press anywhere on the plate opens the list.
            Vector3 center = press.transform.InverseTransformPoint(plate + new Vector3(0, Lift, 0));
            Vector3 size = press.transform.InverseTransformVector(new Vector3(layout.PressWidth, .2f, layout.PressHeight));
            size = new Vector3(Mathf.Abs(size.x), Mathf.Abs(size.y), Mathf.Abs(size.z));
            if ((press.center - center).sqrMagnitude + (press.size - size).sqrMagnitude > 1e-6f) { press.center = center; press.size = size; }
        }
        if (menu.isMenuShown()) PlaceList(plate);
    }

    // The list hangs centred under the plate and ends above the cards.
    private void PlaceList(Vector3 plate)
    {
        Transform list = menu.m_menu.transform;
        var edge = list.GetComponentsInChildren<MeshRenderer>(false).First(part => part.name == "DropdownTop").bounds;
        if (Mathf.Abs(edge.size.x - layout.ListWidth) > .05f) { list.localScale *= layout.ListWidth / edge.size.x; return; }
        list.position += new Vector3(plate.x - edge.center.x, 0, plate.z - layout.ListDrop - edge.max.z);
        // Paper, then the bar behind a row, then its words. In one queue the client sorts them by distance, and the bars of the middle
        // rows end up behind the paper. Every frame, because SetRenderQue resets a part when it first shows.
        // The question mark comes last.
        var parts = list.GetComponentsInChildren<Renderer>(false);
        if (help != null) PlaceHelp(parts.Where(part => part.name.StartsWith("Dropdown", StringComparison.Ordinal)));
        foreach (var part in parts)
        {
            bool bar = part.name == "DropdownHighlight" || part.name == "DropdownSelected";
            int queue = AfterCards + (help != null && part.transform.IsChildOf(help.transform) ? (part == help ? 3 : part.name == GlowName ? 4 : 5)
                : bar ? 1 : part.name.StartsWith("Dropdown", StringComparison.Ordinal) ? 0 : 2);
            // The client gives a text a new material whenever it draws it again.
            var own = part.sharedMaterials;
            if (own.Any(ink => !inks.Contains(ink))) inks.UnionWith(own = part.materials);
            foreach (var ink in own) if (ink.renderQueue != queue) ink.renderQueue = queue;
        }
    }
}
