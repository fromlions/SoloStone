using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// What each mode of the draft ratings shows, on one page of the Arena's own "How to Play" parchment: its frame, paper and lettering are
// copied from the landing page, and the examples are the draft's own flag and wreath. A press anywhere, or Back, closes it.
internal sealed class NativeDraftHelp
{
    // Shares of the paper's width, from its left edge.
    private const float Example = .115f, Name = .205f, Meaning = .47f, FlagWidth = .062f, WreathWidth = .076f, CrossWidth = .042f;
    // Shares of the paper's height, from its top: the first line, and the step to the next.
    private const float First = .125f, Step = .108f;
    // The window against the height of the screen, and the most of the screen's width it takes.
    private const float DesktopWidth = 1.05f, PhoneWidth = 1.5f, WidestShare = .94f;
    private const float SettleSeconds = 1, DrawSeconds = .1f;
    // The frame is drawn after ordinary lettering.
    private const int OverFrame = 1000;
    // World widths of a flag and a wreath at scale 1 (NativeDraftFlag).
    private const float FlagUnits = 5.9f, WreathUnits = 7.6f;

    private readonly GameObject root;
    private readonly Bounds paper;
    private readonly List<Action> lines = new List<Action>();
    private readonly List<NativeDraftFlag> examples = new List<NativeDraftFlag>();
    private float settled, next;
    // Its step on the Back button, until that has closed it.
    private Navigation.NavigateBackHandler back;

    private static Transform Slides(DraftDisplay display) => display.transform.root.GetComponentsInChildren<Transform>(true).FirstOrDefault(part => part.name == "ArenaFTUESlides"
        && part.Find("Backer/Header/TitleText") != null && part.Find("Slide1/ArenaFTUE_Backer") != null && part.Find("Slide1/PageText/PageTitle") != null);
    internal static bool Available(DraftDisplay display) => OverlayUI.Get() != null && Slides(display) != null;

    internal bool Alive => root != null;

    internal NativeDraftHelp(DraftDisplay display, Func<Renderer> wreath)
    {
        var slides = Slides(display);
        var overlay = OverlayUI.Get();
        root = new GameObject("SoloStoneDraftHelp");
        try
        {
            overlay.AddGameObject(root);
            int layer = LayerMask.NameToLayer("UI");
            var view = overlay.m_UICamera;
            var sheet = new GameObject("Sheet").transform;
            sheet.SetParent(root.transform, false);
            sheet.localRotation = slides.localRotation;
            var frame = UnityEngine.Object.Instantiate(slides.Find("Backer").gameObject, sheet, false);
            var page = UnityEngine.Object.Instantiate(slides.Find("Slide1/ArenaFTUE_Backer").gameObject, sheet, false);
            foreach (Transform picture in page.transform) UnityEngine.Object.Destroy(picture.gameObject);
            Component lettering = slides.Find("Slide1/PageText/PageTitle").GetComponent(ProfileFormKit.TextType);
            Component title = Fresh(frame.transform.Find("Header/TitleText").gameObject);
            ProfileFormKit.SetText(title, DraftAdviceText.HelpTitle);
            ProfileFormKit.DrawLater(title, OverFrame);

            float high = 2 * view.orthographicSize, wide = Mathf.Min(high * (UniversalInputManager.UsePhoneUI ? PhoneWidth : DesktopWidth), high * view.aspect * WidestShare);
            Bounds shown = Around(frame);
            sheet.localScale *= wide / shown.size.x;
            shown = Around(frame);
            Vector3 middle = view.transform.position;
            sheet.position += new Vector3(middle.x - shown.center.x, 0, middle.z - shown.center.z);
            paper = page.GetComponent<Renderer>().bounds;

            // The examples are sized in world units.
            var free = new GameObject("Examples").transform;
            free.SetParent(root.transform, false);
            Vector3 scale = root.transform.lossyScale;
            free.localScale = new Vector3(1 / scale.x, 1 / scale.y, 1 / scale.z);

            float top = Mathf.Max(paper.max.y, shown.max.y);
            int at = 0;
            void Words(string text, float column, int line, bool heading = false) =>
                lines.Add(Line(heading ? title : lettering, sheet, text, paper.min.x + paper.size.x * column, top + 1, Height(line)));
            void Row(DraftAdviceMode mode, Func<NativeDraftFlag, float, Action> example)
            {
                int line = at++;
                Words("<b>" + DraftAdviceText.ModeName(mode) + "</b>", Name, line);
                Words(DraftAdviceText.ModeMeaning(mode), Meaning, line);
                if (example == null) return;
                var flag = new NativeDraftFlag(display, "Example-" + mode, false, free, layer);
                examples.Add(flag);
                lines.Add(example(flag, Height(line)));
            }
            Func<NativeDraftFlag, float, Action> Flag(string number, int tier, bool best) => (flag, z) => {
                float size = paper.size.x * FlagWidth / FlagUnits;
                return () => flag.Show(new Vector3(paper.min.x + paper.size.x * Example, top + 1, z + 1.7f * size), size, number, tier, "", NativeDraftFlag.OnWood, best);
            };
            Func<NativeDraftFlag, float, Action> Wreath(string number) => (flag, z) => {
                float size = paper.size.x * WreathWidth / WreathUnits;
                return () => {
                    flag.Wear(wreath, WreathUnits);
                    flag.Show(new Vector3(paper.min.x + paper.size.x * Example, top + 1, z + 1.5f * size), size, number, 0, "", NativeDraftFlag.OnWood);
                };
            };
            Words(DraftAdviceText.HelpPicks, Example - FlagWidth / 2, at++, true);
            Row(DraftAdviceMode.Always, Flag("87", 2, false));
            Row(DraftAdviceMode.Hover, Flag("87", 2, true));
            Row(DraftAdviceMode.AfterPick, Flag("?", 0, false));
            Words(DraftAdviceText.HelpDeck, Example - FlagWidth / 2, at++, true);
            Row(DraftAdviceMode.DeckOnly, Wreath("64"));
            Row(DraftAdviceMode.AfterDraft, Wreath("?"));
            Row(DraftAdviceMode.Off, null);
            // The cross of a lost match.
            var lost = display.transform.root.GetComponentsInChildren<MeshRenderer>(true).FirstOrDefault(part => part.name == "X" && part.transform.parent.name == "lossCheckBox1");
            if (lost != null)
            {
                var cross = UnityEngine.Object.Instantiate(lost.gameObject, free, false);
                cross.SetActive(true);
                cross.transform.rotation = lost.transform.rotation;
                var drawn = cross.GetComponent<Renderer>();
                cross.transform.localScale *= paper.size.x * CrossWidth / drawn.bounds.size.x;
                cross.transform.position += new Vector3(paper.min.x + paper.size.x * Example, top + 1, Height(at - 1)) - drawn.bounds.center;
            }
            ProfileFormKit.SetLayer(root, layer);

            var blocker = CameraUtils.CreateInputBlocker(view, "SoloStoneDraftHelpBlocker", root.transform, root.transform, 10f);
            blocker.layer = layer;
            blocker.AddComponent<PegUIElement>().AddEventListener(UIEventType.RELEASE, _ => Navigation.GoBack());
            settled = Time.realtimeSinceStartup + SettleSeconds;
            Draw();
            Navigation.Push(back = () => { back = null; Close(); return true; });
        }
        catch { Close(); throw; }
    }

    // Again and again at first: the client finishes lettering and banners late, on a slow device much later.
    internal void Draw()
    {
        float now = Time.realtimeSinceStartup;
        if (now < next) return;
        next = now + DrawSeconds;
        if (examples.Any(example => example.Busy)) settled = now + SettleSeconds;
        else if (now > settled) return;
        foreach (var line in lines) line();
    }

    internal void Close()
    {
        // Closed without the Back button: its step must go too.
        if (back != null) Navigation.RemoveHandler(back);
        back = null;
        foreach (var example in examples) example.Destroy();
        if (root != null) UnityEngine.Object.Destroy(root);
    }

    private float Height(int line) => paper.max.z - paper.size.z * (First + Step * line);

    // Lettering that starts at a column and is centred on its line.
    private static Action Line(Component source, Transform sheet, string words, float left, float height, float middle)
    {
        var text = Fresh(UnityEngine.Object.Instantiate(source.gameObject, sheet, false));
        if (source.transform.IsChildOf(sheet))
        {
            // The title sits deeper in the frame, which has a size and a turn of its own.
            Vector3 size = source.transform.lossyScale, within = sheet.lossyScale;
            text.transform.localScale = new Vector3(size.x / within.x, size.y / within.y, size.z / within.z);
            text.transform.rotation = source.transform.rotation;
        }
        ProfileFormKit.SingleLine(text);
        ProfileFormKit.SetText(text, words);
        return () => {
            if (!(ProfileFormKit.RenderedBounds(text) is Bounds drawn)) return;
            var off = new Vector3(left - drawn.min.x, height - drawn.center.y, middle - drawn.center.z);
            if (off.sqrMagnitude > 1e-6f) text.transform.position += off;
        };
    }

    // A copied text still holds the letters its original drew.
    private static Component Fresh(GameObject copy)
    {
        foreach (var drawn in copy.GetComponentsInChildren<Renderer>(true)) UnityEngine.Object.DestroyImmediate(drawn.gameObject);
        return copy.GetComponent(ProfileFormKit.TextType);
    }

    private static Bounds Around(GameObject part) => ProfileFormKit.Around(part.GetComponentsInChildren<MeshRenderer>());
}
