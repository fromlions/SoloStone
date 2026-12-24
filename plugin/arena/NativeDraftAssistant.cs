using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

// Ratings on the Arena draft screen, as flags (NativeDraftFlag) on the heroes, the offered cards, the deck and the mana curve, and behind
// the class name on the portrait. Hovering a rating or an offered card explains it in the client's tooltip; hovering any card lights its
// partners in the deck list. The title plate chooses when ratings show (NativeDraftRatingsMenu). Numbers: DraftValues; words: DraftAdviceText.
// A draft pool is rated when data/arena/draft-values has files for it; other drafts stay as they are. The assistant only reads
// the run and never picks. It fails closed on its own: an error turns only the assistant off for the session.
internal static class NativeDraftAssistant
{
    private enum Stage { None, Heroes, Cards, Ready }

    private static readonly FieldInfo Choices = AccessTools.Field(typeof(DraftDisplay), "m_choices");
    private static readonly FieldInfo ChoiceActor = AccessTools.Field(typeof(DraftDisplay).GetNestedType("DraftChoice", BindingFlags.NonPublic), "m_actor");
    private static readonly FieldInfo Labels = AccessTools.Field(typeof(DraftDisplay), "m_currentLabels");
    private static readonly FieldInfo TooltipActor = AccessTools.Field(typeof(TooltipPanelManager), "m_actor");
    private static readonly MethodInfo AddTooltip = AccessTools.Method(typeof(TooltipPanelManager), "SetupTooltipPanel", new[] { typeof(string), typeof(string) });
    private static readonly Dictionary<string, DraftValues> values = new Dictionary<string, DraftValues>(StringComparer.Ordinal);
    private static readonly Dictionary<string, NativeDraftFlag> flags = new Dictionary<string, NativeDraftFlag>(StringComparer.Ordinal);
    // The hero banners that show a rating, and what gives each its class name back.
    private static readonly Dictionary<HeroLabel, Action> rated = new Dictionary<HeroLabel, Action>();
    private static readonly List<DeckTrayDeckTileVisual> lit = new List<DeckTrayDeckTileVisual>();
    private static ConfigEntry<DraftAdviceMode> mode;
    private static ManualLogSource log;
    private static bool failed;
    // The mode of the last read, and whether that draft has no ratings at all.
    private static DraftAdviceMode readFor;
    private static bool unrated;

    // Current screen state.
    private static DraftDisplay display;
    private static NativeDraftRatingsMenu menu;
    private static bool menuAsked;
    private static Stage stage;
    // The ids on offer (heroes or cards): others are a new offer. Null: not looked yet.
    private static string[] offerIds;
    // A card of this offer was picked (AfterPick only).
    private static bool taken;
    private static float nextIdleRead, nextBarsRead, nextDraw, movingUntil, revealUntil, lastOffer;
    private static readonly List<KeyValuePair<string, Actor>> onScreen = new List<KeyValuePair<string, Actor>>();
    // Where everything the ratings hang on was when last looked at, and what was shown.
    private static List<Vector3> places = new List<Vector3>(), placesNow = new List<Vector3>();
    // The mana curve on the screen, left to right.
    private static List<MeshRenderer> bars = new List<MeshRenderer>();
    private static Component title;
    private static IReadOnlyList<CardAdvice> advice = Array.Empty<CardAdvice>();
    // Per offered card: the drafted cards it goes with.
    private static IReadOnlyList<string>[] partners = new IReadOnlyList<string>[0];
    private static double?[] heroes = new double?[0];
    private static double? classWins, curve;
    private static DraftValues data;
    private static IReadOnlyList<string> deck = Array.Empty<string>();
    private static DeckReview review;
    private static Component classLabel;
    private static NativeDraftNote classNote;
    private static NativeDraftMarks marks;
    private static NativeDraftHelp help;
    // The phone's rating panel beside the card under the pointer.
    private static TooltipPanel beside;
    // The hero under the pointer, by place; -1: none.
    private static int heroPointed = -1;
    private static readonly HashSet<PegUIElement> heroesHeard = new HashSet<PegUIElement>();
    private static readonly HashSet<DeckTrayCardListContent> heard = new HashSet<DeckTrayCardListContent>();

    // Where a hero's banner changes colour, worst to best, by the wins of the class out of 100.
    private static readonly double[] ClassSteps = { 46, 49, 52, 55 };
    // How long the offered cards stay with their scores after a pick (AfterPick only).
    private const float RevealSeconds = 1.3f;
    private const float IdleReadSeconds = .5f, BarsReadSeconds = .25f;
    // A screen that stands still is drawn only this often; after a change every frame for a moment, because the client lays out text late.
    private const float StillDrawSeconds = .25f, SettleSeconds = .5f;
    // The next cards take a second, the first ones longer, and they arrive one by one: the menu and the ratings of the deck stay
    // meanwhile.
    private const float NextOfferSeconds = 6f;
    // Farther than this from the middle, a screen is waiting off to the side.
    private const float OffScreen = 30f;
    // Offsets to the top edge of a flag, in world units. Title offsets start at the plate's middle. Curve offsets start at the
    // bars' upper right corner (TrayCurve: above their middle) and scale with the bars; the card overlap scales with the card.
    private const float CardWidth = 13.6f, BarsHeight = 10.18f;
    private const float Lift = .3f, CardOverlap = .3f, BesideGap = .6f;
    // The phone's smaller rating panel against the client's own, and where a panel starts: under the card's mana cost, in shares of its
    // height.
    private const float BesideScale = .72f, BesideDrop = .22f;
    private static readonly Vector3 DesktopTitle = new Vector3(17.2f, 1, -3.65f), DesktopReady = new Vector3(23.26f, 1, -21.2f),
        PhoneTitle = new Vector3(25.85f, 1, -6.46f), PhoneReady = new Vector3(16.6f, 1, -37.42f),
        CurveCorner = new Vector3(1.51f, 0, 1.51f), TrayCorner = new Vector3(1.45f, 0, 2.33f);
    // From the top edge of a flag to the upper left corner of its tooltip.
    private static readonly Vector3 CardNote = new Vector3(4.6f, 2, 0), ClassNote = new Vector3(1f, 2, 8f);
    private static readonly Vector3 DeckNote = new Vector3(4f, 2, 0), PhoneDeckNote = new Vector3(-30f, 2, -6f),
        MarksNote = new Vector3(-10f, 2, 0), CurveNote = new Vector3(4f, 2, 0), TrayNote = new Vector3(-37f, 2, 0), PhoneReadyNote = new Vector3(-13f, 2, 27f),
        TrayMarksNote = new Vector3(-26f, 2, 4f);
    // Width of the ornaments behind a number: the wreath of the win record and the crystal of the hero power.
    private const float WreathWidth = 7.6f, CrystalWidth = 5f;
    // The crystal fills its corner, which is larger in the phone's deck view.
    private const float CrystalSize = .49f, CrystalDigits = 1.72f, TrayCrystal = .665f;
    // The phone layout has room for larger numbers.
    private const float PhoneCard = 1.3f, PhoneDeck = 1.26f, PhoneReadyDeck = 1.35f, PhoneOverlap = 1.1f;
    private static bool Phone => UniversalInputManager.UsePhoneUI;

    // After a pick the scores show on the offered cards for a moment: NativeArena holds the next offer until then.
    internal static bool Revealing => !failed && Time.realtimeSinceStartup < revealUntil;

    internal static void Initialize(Harmony harmony, ManualLogSource logger, ConfigFile file)
    {
        log = logger;
        mode = file.Bind("Arena", "DraftRatings", DraftAdviceMode.Off,
            "When an Arena draft shows its ratings (Classic only for now): Always, Hover (point at a card), AfterPick (choose first, then see), "
            + "DeckOnly (only the deck's rating), AfterDraft (only the finished deck's rating) or Off. Also in the draft screen's title.");
        try
        {
            harmony.Patch(AccessTools.Method(typeof(DraftManager), "MakeChoice"), prefix: new HarmonyMethod(typeof(NativeDraftAssistant), nameof(OneChoice)));
            harmony.Patch(AccessTools.Method(typeof(TooltipPanelManager), "SetUpPanels"), prefix: new HarmonyMethod(typeof(NativeDraftAssistant), nameof(ExplainHovered)));
            harmony.Patch(AccessTools.Method(typeof(TooltipPanelManager), "HideKeywordHelp"), postfix: new HarmonyMethod(typeof(NativeDraftAssistant), nameof(StopExplaining)));
        }
        catch (Exception error) { Fail(error); }
    }

    internal static PegUIElement MenuButton => menu?.Button;

    // During the reveal the client would show a second clicked card as the chosen one.
    private static bool OneChoice() => !Revealing;

    private static void Fail(Exception error)
    {
        failed = true;
        log?.LogWarning("DRAFT_ASSISTANT off for the session: " + error);
        // What failed may fail again here, and must not stop the rest or reach NativeArena.
        Attempt(() => { foreach (var tile in lit) if (tile != null) tile.SetHighlight(false); });
        foreach (var restore in rated.Values) Attempt(restore);
        Attempt(() => RateClass(false));
        Attempt(Forget);
    }

    private static void Attempt(Action step)
    {
        try { step(); }
        catch (Exception error) { log?.LogWarning("DRAFT_ASSISTANT clean-up: " + error.Message); }
    }

    private static void Forget()
    {
        foreach (var flag in flags.Values) flag.Destroy();
        flags.Clear(); lit.Clear(); rated.Clear(); bars.Clear(); heard.Clear(); heroesHeard.Clear();
        menu?.Destroy();
        menu = null; menuAsked = false; title = null;
        classNote?.Destroy();
        classNote = null; classLabel = null;
        marks?.Destroy();
        marks = null;
        CloseBeside();
        help?.Close();
        help = null;
        offerIds = null; taken = false; heroPointed = -1;
        nextBarsRead = nextDraw = revealUntil = 0;
        Read(Stage.None, null, null);
    }

    // Called every frame by NativeArena. Reads the view only when the offer changed, or every IdleReadSeconds while no card is rated, and
    // draws every frame only while something moves.
    internal static void Update(Func<ArenaView> view)
    {
        if (failed || mode == null) return;
        try
        {
            var current = DraftDisplay.Get();
            // Not !=: to Unity a closed draft screen equals none, and would not be cleaned up until the next draft.
            if (!ReferenceEquals(current, display)) { display = current; Forget(); }
            if (display == null) return;
            var offers = OffersOnScreen();
            if (offers.Count > 0 && stage != Stage.None) lastOffer = Time.realtimeSinceStartup;
            bool other = !SameOffer(offers);
            if (other || mode.Value != readFor || Waiting(offers.Count > 0) && Time.realtimeSinceStartup >= nextIdleRead)
            {
                nextIdleRead = Time.realtimeSinceStartup + IdleReadSeconds;
                var now = view();
                Read(StageOf(now, offers), now, offers);
                if (other)
                {
                    taken = false;
                    CloseBeside();
                    offerIds = offers.Select(offer => offer.Key).ToArray();
                    movingUntil = Time.realtimeSinceStartup + SettleSeconds;
                }
                if (stage != Stage.None && (title == null || !title.gameObject.activeInHierarchy || title.name != TitleName))
                {
                    // Each screen has a title of its own, and the menu lives on it.
                    title = Title();
                    menu?.Destroy();
                    menu = null; menuAsked = false;
                }
            }
            if (help != null && help.Alive) help.Draw();
            if (!Moving(offers) && Time.realtimeSinceStartup < nextDraw) return;
            nextDraw = Time.realtimeSinceStartup + StillDrawSeconds;
            Menu();
            Listen(offers);
            Draw(offers, mode.Value);
        }
        catch (Exception error) { Fail(error); }
    }

    // The run can change without a new offer: only then is it read again on a clock. With ratings off there is just the menu to show.
    private static bool Waiting(bool offered) => mode.Value == DraftAdviceMode.Off ? offered != (stage != Stage.None) && !unrated
        : advice.Count == 0 && !(offered && unrated);

    private static bool SameOffer(List<KeyValuePair<string, Actor>> offers)
    {
        if (offerIds == null || offerIds.Length != offers.Count) return false;
        for (int i = 0; i < offerIds.Length; i++) if (offerIds[i] != offers[i].Key) return false;
        return true;
    }

    // Something the ratings hang on moved, a flag is not ready, or the screen shows something else since the last frames.
    private static bool Moving(List<KeyValuePair<string, Actor>> offers)
    {
        placesNow.Clear();
        placesNow.Add(new Vector3((int)stage, (int)mode.Value, taken ? 1 : 0));
        placesNow.Add(new Vector3(Screen.width, Screen.height, menu == null ? 0 : 1));
        if (title != null) placesNow.Add(title.transform.position);
        foreach (var offer in offers)
        {
            placesNow.Add(offer.Value.transform.position);
            placesNow.Add(offer.Value.transform.lossyScale);
        }
        if (bars.Count > 0 && bars[0] != null)
        {
            placesNow.Add(bars[0].transform.position);
            placesNow.Add(new Vector3(bars[0].gameObject.activeInHierarchy ? 1 : 0, 0, 0));
        }
        bool moved = placesNow.Count != places.Count || menu != null && menu.Open
            || stage == Stage.Heroes && mode.Value == DraftAdviceMode.Always && rated.Count < heroes.Count(wins => wins != null);
        for (int i = 0; !moved && i < places.Count; i++) moved = (placesNow[i] - places[i]).sqrMagnitude > 1e-6f;
        foreach (var flag in flags.Values) moved |= flag.Busy;
        var before = places; places = placesNow; placesNow = before;
        if (moved) movingUntil = Time.realtimeSinceStartup + SettleSeconds;
        return Time.realtimeSinceStartup < movingUntil;
    }

    // A card was picked: in AfterPick the ratings of this offer show until its cards are gone.
    internal static void Picked()
    {
        if (failed || mode == null || display == null || stage != Stage.Cards || mode.Value != DraftAdviceMode.AfterPick) return;
        taken = true;
        revealUntil = Time.realtimeSinceStartup + RevealSeconds;
    }

    // ---- What is on the screen.

    // The offered heroes or cards that can be chosen now, in slot order: id and actor.
    private static List<KeyValuePair<string, Actor>> OffersOnScreen()
    {
        onScreen.Clear();
        if (!(Choices.GetValue(display) is IEnumerable choices)) return onScreen;
        foreach (object choice in choices)
            if (ChoiceActor.GetValue(choice) is Actor actor && actor != null && actor.IsShown()
                && actor.GetCollider() is Collider body && body != null && body.enabled)
                onScreen.Add(new KeyValuePair<string, Actor>(actor.GetEntityDef()?.GetCardId(), actor));
        return onScreen;
    }

    private static Stage StageOf(ArenaView view, List<KeyValuePair<string, Actor>> offers)
    {
        if (offers.Count == 0 && view.Phase == ArenaPhase.Ready) return mode.Value == DraftAdviceMode.Off ? Stage.None : Stage.Ready;
        if (view.Phase == ArenaPhase.Drafting)
            return AllOffered(view, offers) || (stage == Stage.Cards || stage == Stage.Heroes) && Time.realtimeSinceStartup < lastOffer + NextOfferSeconds ? Stage.Cards : Stage.None;
        // A hero in close-up is not on offer: the stage stays.
        return view.Phase == ArenaPhase.ChoosingHero && (offers.Count == view.HeroOffers.Count || stage == Stage.Heroes) ? Stage.Heroes : Stage.None;
    }

    // All cards of the pick can be chosen.
    private static bool AllOffered(ArenaView view, List<KeyValuePair<string, Actor>> offers) => offers.Select(offer => offer.Key).SequenceEqual(view.Offers);

    private static void Read(Stage next, ArenaView view, List<KeyValuePair<string, Actor>> offers)
    {
        data = next == Stage.Cards || next == Stage.Ready ? Values(view.Mode, view.HeroCardId) : null;
        heroes = next == Stage.Heroes ? view.HeroOffers.Select(id => Values(view.Mode, id)?.ClassWins).ToArray() : new double?[0];
        stage = data != null || heroes.Any(wins => wins != null) ? next : Stage.None;
        unrated = next != Stage.None && stage == Stage.None;
        bool rates = (readFor = mode == null ? DraftAdviceMode.Off : mode.Value) != DraftAdviceMode.Off;
        advice = rates && stage == Stage.Cards && AllOffered(view, offers) ? data.Advise(view.Deck, view.Offers) : Array.Empty<CardAdvice>();
        partners = advice.Count == 0 ? new IReadOnlyList<string>[0] : view.Offers.Select(id => data.Partners(id, view.Deck)).ToArray();
        classWins = data?.ClassWins;
        curve = rates ? data?.Curve(view.Deck) * 100 : null;
        review = rates ? data?.Review(view.Deck) : null;
        deck = data == null ? Array.Empty<string>() : view.Deck;
    }

    // Null when this draft pool has no ratings.
    private static DraftValues Values(ArenaMode pool, string hero)
    {
        string name = pool.ToString().ToLowerInvariant() + "-" + GameUtils.GetTagClassFromCardId(hero);
        if (values.TryGetValue(name, out var data)) return data;
        using (var stream = typeof(NativeDraftAssistant).Assembly.GetManifestResourceStream("SoloStone.DraftValues." + name + ".json"))
        {
            if (stream == null) return values[name] = null;
            // Without the strict check of EmbeddedJson: it is slow, three classes load in one frame, and the progression suite has done it.
            using (var reader = new StreamReader(stream)) return values[name] = DraftValues.Read(MiniJSON.Json.Deserialize(reader.ReadToEnd()));
        }
    }

    private static string TitleName => stage == Stage.Heroes ? "HeroHeader" : stage == Stage.Cards ? "DraftHeader" : Phone ? "TitleText" : "ChooseHeroHeaderText";

    // The words on the title plate of the screen that shows, by the names the client's own layouts give them.
    private static Component Title()
    {
        string under = stage != Stage.Ready ? null : Phone ? "ArenaMidRunRecord_Backer" : "MidRunContainer";
        return Resources.FindObjectsOfTypeAll(ProfileFormKit.TextType).Cast<Component>()
            .FirstOrDefault(text => text.name == TitleName && text.gameObject.activeInHierarchy && (under == null || text.transform.parent.name == under));
    }

    private static void Menu()
    {
        bool active = stage == Stage.Cards || stage == Stage.Heroes;
        if (menu != null && menu.Alive)
        {
            try { menu.Show(active, mode.Value); }
            catch (Exception error) { menu.Destroy(); menu = null; NoMenu(error); }
        }
        else if (active && title != null && !menuAsked)
        {
            menuAsked = true;
            var asked = title;
            NativeDraftRatingsMenu.Load(display, title, mode.Value, Choose, OpenHelp, made => { if (asked == title && !failed) menu = made; else made.Destroy(); }, NoMenu);
        }
    }

    private static void OpenHelp()
    {
        try { help?.Close(); help = new NativeDraftHelp(display, Wreath); }
        catch (Exception error) { help = null; NoMenu(error); }
    }

    private static void NoMenu(Exception error) => log?.LogWarning("DRAFT_ASSISTANT menu unavailable: " + error.Message);

    private static void Choose(DraftAdviceMode choice)
    {
        try { mode.Value = choice; log?.LogInfo("DRAFT_ASSISTANT mode=" + mode.Value + " applies=now"); }
        catch (Exception error) { log?.LogWarning("DRAFT_ASSISTANT mode not saved: " + error.Message); }
        menu?.Select(mode.Value);
    }

    // ---- The flags.

    private static void Draw(List<KeyValuePair<string, Actor>> offers, DraftAdviceMode when)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        if (stage == Stage.Heroes) RateHeroes(when);
        if (stage == Stage.Cards && (when == DraftAdviceMode.Always || when == DraftAdviceMode.AfterPick))
            foreach (var card in advice.Where(card => card.Slot < offers.Count))
            {
                bool hidden = when == DraftAdviceMode.AfterPick && !taken;
                Bounds body = offers[card.Slot].Value.GetMeshRenderer().bounds;
                float size = body.size.x / CardWidth;
                var edge = new Vector3(body.center.x, body.max.y + Lift, body.min.z + (Phone ? PhoneOverlap : CardOverlap) * size);
                var flag = Flag(used, "offer" + card.Slot, true);
                flag.Show(edge, Phone ? size * PhoneCard : size,
                    hidden ? "?" : DraftAdviceText.Score(card), hidden ? 0 : card.Tier, "", NativeDraftFlag.OnWood, !hidden && card.Rank == 1);
                flag.Explain(CardNote * size, () => hidden ? DraftAdviceText.HiddenTitle : DraftAdviceText.Headline(card), () => DraftAdviceText.Meaning(card, hidden), body.min.z);
            }
        if (stage == Stage.Cards) RateClass(DraftAdviceText.RatesCards(when), when != DraftAdviceMode.Hover);
        else classNote?.Hide();
        if ((stage == Stage.Cards || stage == Stage.Ready) && DraftAdviceText.RatesDeck(when, stage == Stage.Ready)) DrawDeck(used, when);
        if (!used.Contains("marks")) marks?.Hide();
        foreach (var flag in flags) if (!used.Contains(flag.Key)) flag.Value.Hide();
    }

    // The banner under each hero shows the class's win rate instead of the class name; On Hover only while the pointer is on the
    // hero, and After Pick not at all: then it waits for the portrait (RateClass).
    private static void RateHeroes(DraftAdviceMode when)
    {
        if (!(Labels.GetValue(display) is List<HeroLabel> labels)) return;
        foreach (var label in labels.Where(label => label != null))
        {
            // The client adds its banners as they load, not in the order of the heroes.
            int slot = display.m_heroLabelBones.IndexOf(label.transform.parent);
            bool show = when == DraftAdviceMode.Always || when == DraftAdviceMode.Hover && slot == heroPointed;
            if (rated.TryGetValue(label, out var restore))
            {
                if (show) continue;
                restore();
                rated.Remove(label);
            }
            else if (show && slot >= 0 && slot < heroes.Length && heroes[slot] is double wins
                && NativeDraftFlag.Rate(label, DraftAdviceText.Number(wins), Tier(wins, ClassSteps)) is Action undo) rated.Add(label, undo);
        }
    }

    // Anchored to the client's own objects, so the flags stay in place when the window is resized.
    private static void DrawDeck(HashSet<string> used, DraftAdviceMode when)
    {
        bool ready = stage == Stage.Ready;
        // The screen between matches waits beside the landing page until it slides in.
        if (title == null || ready && Mathf.Abs(title.transform.position.x) > OffScreen) return;
        Vector3 plate = !ready && menu != null ? menu.Plate : title.transform.position;
        // The first cards say too little about a deck or a curve.
        bool enough = deck.Count >= DraftAdviceText.Enough;
        if (enough && review?.Beats is double beats)
        {
            Flag(used, "deck").Wear(Wreath, WreathWidth);
            Vector3 beside = ready ? (Phone ? PhoneReady : DesktopReady) : (Phone ? PhoneTitle : DesktopTitle);
            Flag(used, "deck", plate + beside, !Phone ? 1 : ready ? PhoneReadyDeck : PhoneDeck, beats * 100, LocalUiText.Get("arena.draft.deck", "Deck"),
                Phone && ready ? NativeDraftFlag.OnMarble : NativeDraftFlag.OnWood)
                .Explain(!Phone ? DeckNote : ready ? PhoneReadyNote : PhoneDeckNote,
                    () => DraftAdviceText.DeckTitle(review), () => DraftAdviceText.DeckMeaning + "\n" + DraftAdviceText.Deck(review, Name));
        }
        if (!DraftAdviceText.RatesCards(when)) return;
        // The mana curve on the screen: the phone's is in the deck view that slides over the cards.
        if (Time.realtimeSinceStartup >= nextBarsRead || bars.Any(bar => bar == null))
        {
            nextBarsRead = Time.realtimeSinceStartup + BarsReadSeconds;
            bars = Bars(plate.x);
        }
        if (bars.Count > 0 && bars[0].gameObject.activeInHierarchy && curve is double share)
        {
            if (!ready && data?.UsualCosts != null)
            {
                used.Add("marks");
                if (marks == null) marks = new NativeDraftMarks(display);
                marks.Show(bars, data.UsualCosts, (Phone ? TrayMarksNote : MarksNote) * (bars[0].bounds.size.z / BarsHeight));
            }
            if (!enough) return;
            Bounds first = bars[0].bounds;
            float size = first.size.z / BarsHeight;
            // Small, in the corner between the last bar and the edge of the box around the bars. In the phone's deck view it takes the place of the
            // rivet in that corner.
            bool tray = Phone && !ready;
            float right = bars[bars.Count - 1].bounds.max.x;
            var corner = new Vector3(right, first.max.y + 1, first.max.z);
            string key = tray ? "curve-tray" : "curve";
            Flag(used, key).Wear(Crystal, CrystalWidth, CrystalDigits);
            Flag(used, key, corner + (tray ? TrayCorner : CurveCorner) * size, size * (tray ? TrayCrystal : CrystalSize), share, "", NativeDraftFlag.OnMarble)
                .Explain((tray ? TrayNote : Phone ? PhoneReadyNote : CurveNote) * size, () => DraftAdviceText.CurveTitle(share),
                    () => DraftAdviceText.CurveMeaning + "\n" + DraftAdviceText.Curve(review, share, ready));
        }
    }

    private static Renderer Wreath() => display.GetComponentsInChildren<Transform>(true)
        .FirstOrDefault(part => part.name == "winsBacker")?.GetComponentInChildren<MeshRenderer>(true);
    private static Renderer Crystal() => Portrait()?.GetComponentsInChildren<MeshRenderer>(true).FirstOrDefault(part => part.name == "Gem_Mana");

    // The chosen hero's name and power. The phone's is in the deck view, and the client keeps no reference to it.
    private static Component Portrait() => display.m_chosenHeroPowerPuck != null ? display.m_chosenHeroPowerPuck
        : display.GetComponentsInChildren<Transform>(true).FirstOrDefault(part => part.name == "Arena_HeroPowerPuckDisplay" && part.parent.name == "ViewDeckTray");

    // The class name on the portrait: "MAGE (57)". The client writes the bare name again for every new hero.
    // number: false when it shows only in the tooltip.
    private static void RateClass(bool show, bool number = true)
    {
        if (display == null) return;
        // A label that was never found was never changed.
        if (classLabel == null && !show) return;
        if (classLabel == null) classLabel = Portrait()?.GetComponentsInChildren(ProfileFormKit.TextType, true).FirstOrDefault(text => text.name == "ClassLabel");
        if (classLabel == null) return;
        string words = ProfileFormKit.TextOf(classLabel);
        if (string.IsNullOrEmpty(words)) return;
        int at = words.LastIndexOf(" (", StringComparison.Ordinal);
        string name = at < 0 ? words : words.Substring(0, at), wanted = show && number && classWins is double wins ? name + " (" + DraftAdviceText.Number(wins) + ")" : name;
        if (words != wanted) ProfileFormKit.SetText(classLabel, wanted);
        var drawn = classLabel.GetComponentsInChildren<MeshRenderer>(false).FirstOrDefault(part => part.bounds.size.x > 0);
        if (!show || drawn == null || !(classWins is double rate)) { classNote?.Hide(); return; }
        if (classNote == null)
        {
            var area = new GameObject("SoloStoneClassNote") { layer = classLabel.gameObject.layer };
            area.transform.SetParent(display.transform, false);
            classNote = new NativeDraftNote(area);
        }
        Bounds over = drawn.bounds;
        classNote.Place(over, new Vector3(over.max.x, over.max.y, over.max.z) + ClassNote, () => DraftAdviceText.ClassTitle(rate), () => DraftAdviceText.ClassMeaning);
    }

    private static List<MeshRenderer> Bars(float middle) => display.m_manaCurveWidgets.Where(part => part != null)
        // The landing page has a curve of its own, hidden behind this screen.
        .SelectMany(part => part.GetComponentsInChildren<DraftManaCurve>(false)).Where(part => part.gameObject.activeInHierarchy)
        .Select(part => part.GetComponentsInChildren<MeshRenderer>(false).Where(bar => bar.name == "ManaCostBar_mesh").OrderBy(bar => bar.bounds.center.x).ToList())
        .FirstOrDefault(row => row.Count > 0 && Mathf.Abs(row[0].bounds.center.x - middle) < OffScreen) ?? new List<MeshRenderer>();

    // Only the offered cards change all at once, so only their flags roll.
    private static NativeDraftFlag Flag(HashSet<string> used, string key, bool rolls = false)
    {
        used.Add(key);
        if (!flags.TryGetValue(key, out var flag) || !flag.Alive) flags[key] = flag = new NativeDraftFlag(display, "SoloStoneDraftFlag-" + key, rolls);
        return flag;
    }

    private static NativeDraftFlag Flag(HashSet<string> used, string key, Vector3 top, float scale, double value, string line, Color ink)
    {
        var flag = Flag(used, key);
        flag.Show(top, scale, DraftAdviceText.Number(value), 0, line, ink);
        return flag;
    }

    private static string Name(string id) => DefLoader.Get()?.GetEntityDef(id)?.GetName() ?? id;

    private static int Tier(double value, double[] steps) => DraftValues.Tiers - steps.Count(step => value >= step);

    // ---- The hovered card.

    // The client is about to explain the keywords of this card.
    private static void ExplainHovered(TooltipPanelManager __instance)
    {
        if (failed || stage != Stage.Cards || display == null || mode.Value != DraftAdviceMode.Always && mode.Value != DraftAdviceMode.Hover) return;
        try
        {
            object hovered = TooltipActor.GetValue(__instance);
            int slot = OffersOnScreen().FindIndex(offer => ReferenceEquals(offer.Value, hovered));
            if (slot < 0) return;
            // The pointer can rest where a card appears before its offer was read.
            var card = advice.FirstOrDefault(row => row.Slot == slot);
            if (card == null) return;
            Light(partners[slot]);
            string body = DraftAdviceText.Body(card, partners[slot], Name);
            // The phone has no room to push the keywords down: there the rating goes to the other side of the card. The client puts the
            // keywords at the right of a card, and at the left of the last one.
            if (Phone) ShowBeside((Actor)hovered, slot == advice.Count - 1, DraftAdviceText.Headline(card), body);
            else AddTooltip.Invoke(__instance, new object[] { DraftAdviceText.Headline(card), body });
        }
        catch (Exception error) { Fail(error); }
    }

    // On the phone: a rating beside a card, at its left or right.
    private static void ShowBeside(Actor card, bool right, string title, string text)
    {
        CloseBeside();
        int layer = card.gameObject.layer;
        beside = NativeDraftNote.Panel(title, text, layer);
        var camera = CameraUtils.FindFirstByLayerMask(1 << layer);
        if (beside == null || camera == null) { CloseBeside(); return; }
        beside.SetScale(TooltipPanel.FORGE_SCALE * BesideScale);
        Bounds body = card.GetMeshRenderer().bounds, shown = NativeDraftNote.Shown(beside);
        float left = right ? body.max.x + BesideGap : body.min.x - BesideGap - shown.size.x;
        beside.transform.position += new Vector3(left, body.max.y + 1, body.max.z - body.size.z * BesideDrop) - new Vector3(shown.min.x, shown.min.y, shown.max.z);
        // Rather over the edge of its card than off the screen. On a wider screen the client covers what is outside 16:9.
        shown = NativeDraftNote.Shown(beside);
        float from = camera.WorldToScreenPoint(shown.min).x, to = camera.WorldToScreenPoint(shown.max).x;
        float wall = Mathf.Max(0, (camera.pixelWidth - camera.pixelHeight * 16f / 9) / 2);
        float over = Mathf.Max(wall - from, to - camera.pixelWidth + wall, 0) * shown.size.x / (to - from);
        beside.transform.position += new Vector3(right ? -over : over, 0, 0);
    }

    private static void CloseBeside()
    {
        if (beside != null) UnityEngine.Object.Destroy(beside.gameObject);
        beside = null;
    }

    // A drafted card under the pointer lights its partners too, and a hero shows its rating.
    private static void Listen(List<KeyValuePair<string, Actor>> offers)
    {
        if (stage == Stage.Heroes)
            for (int i = 0; i < offers.Count; i++)
            {
                int slot = i;
                var hero = offers[i].Value.GetCollider().GetComponentInParent<PegUIElement>();
                if (hero == null || !heroesHeard.Add(hero)) continue;
                hero.AddEventListener(UIEventType.ROLLOVER, _ => PointHero(slot));
                hero.AddEventListener(UIEventType.ROLLOUT, _ => PointHero(-1));
            }
        if (data == null) return;
        foreach (var tray in display.m_draftDeckTrays)
        {
            var cards = tray == null ? null : tray.GetCardsContent();
            if (cards == null || !heard.Add(cards)) continue;
            cards.RegisterCardTileOverListener(ExplainDrafted);
            cards.RegisterCardTileOutListener(_ => StopExplaining());
        }
    }

    private static void PointHero(int slot)
    {
        heroPointed = slot;
        nextDraw = 0;
    }

    private static void ExplainDrafted(DeckTrayDeckTileVisual tile)
    {
        if (failed || data == null || tile == null || !DraftAdviceText.RatesCards(mode.Value)) return;
        try
        {
            string id = tile.GetCardID();
            Light(data.Partners(id, deck.Where(other => other != id)));
        }
        catch (Exception error) { Fail(error); }
    }

    private static void StopExplaining()
    {
        if (failed || lit.Count == 0 && beside == null) return;
        try { CloseBeside(); Light(Array.Empty<string>()); }
        catch (Exception error) { Fail(error); }
    }

    // The drafted cards that go with the hovered card light up in the deck list, as they do under the pointer.
    private static void Light(IReadOnlyList<string> cards)
    {
        foreach (var tile in lit) if (tile != null) tile.SetHighlight(false);
        lit.Clear();
        foreach (string id in cards)
            foreach (var tray in display.m_draftDeckTrays)
                if (tray != null && tray.GetCardsContent()?.GetCardTileVisual(id) is DeckTrayDeckTileVisual tile && tile != null)
                {
                    tile.SetHighlight(true);
                    lit.Add(tile);
                }
    }
}
