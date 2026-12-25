using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using Hearthstone.UI;
using UnityEngine;

// Presents the already projected starter decks through Hearthstone's native loaner page.
// The copies come from NativeUIProbe so the deck IDs, card premiums, hero/coin/pet cosmetics and
// other CollectionDeck metadata match the ordinary Play tray.
internal static class NativeLoanerPicker
{
    private const int FirstTemplateId = NativeUIProjection.FirstStarterTemplateId, FirstCardId = 1790100000;
    private static ManualLogSource log;
    internal static bool Ready { get; private set; }
    private static bool projected;
    private static readonly Dictionary<int, CollectionDeck> decks = new Dictionary<int, CollectionDeck>();
    private static readonly Dictionary<int, DeckTemplateDbfRecord> templates = new Dictionary<int, DeckTemplateDbfRecord>();
    private static MethodInfo statusSetter, endSetter;
    private static FieldInfo loanerDecksField, loanerTemplatesField, paginationHintField, selectedField, timerOwner;
    private static int[] cachedSlots;
    private static PegasusShared.FormatType projectedFormat;

    private static bool paginationHintShown;
    private static Component highlighted;

    internal static void Initialize(ManualLogSource logger)
    {
        log = logger;
        Ready = false;
        var harmony = new Harmony("solostone.loaner.ui");
        try
        {
            statusSetter = AccessTools.PropertySetter(typeof(FreeDeckMgr), "Status") ?? throw new MissingMethodException("FreeDeckMgr", "set_Status");
            endSetter = AccessTools.PropertySetter(typeof(FreeDeckMgr), "TrialPeriodEndTime") ?? throw new MissingMethodException("FreeDeckMgr", "set_TrialPeriodEndTime");
            loanerDecksField = AccessTools.Field(typeof(FreeDeckMgr), "m_collectionLoanerDecks") ?? throw new MissingFieldException("FreeDeckMgr", "m_collectionLoanerDecks");
            loanerTemplatesField = AccessTools.Field(typeof(FreeDeckMgr), "m_loanerDeckTemplateMap") ?? throw new MissingFieldException("FreeDeckMgr", "m_loanerDeckTemplateMap");
            selectedField = AccessTools.Field(typeof(LoanerDeckDisplay), "m_currentlySelectedDeck")
                ?? throw new MissingFieldException("LoanerDeckDisplay", "m_currentlySelectedDeck");
            paginationHintField = AccessTools.Field(typeof(LoanerDeckDetailsController), "m_paginationFTUENotification")
                ?? throw new MissingFieldException("LoanerDeckDetailsController", "m_paginationFTUENotification");

            harmony.Patch(Required(typeof(Network), "SendFreeDeckChoice", new[] { typeof(int), typeof(bool) }),
                prefix: new HarmonyMethod(typeof(NativeLoanerPicker), nameof(NeverSend)));
            harmony.Patch(Required(typeof(FreeDeckMgr), "InitializeLoanerDeckData"),
                prefix: new HarmonyMethod(typeof(NativeLoanerPicker), nameof(LoanerDeckData)));
            harmony.Patch(Required(typeof(DeckPickerTrayDisplay), "Awake"),
                prefix: new HarmonyMethod(typeof(NativeLoanerPicker), nameof(BeforeTray)));
            harmony.Patch(Required(typeof(LoanerDeckDisplay), "Awake"),
                prefix: new HarmonyMethod(typeof(NativeLoanerPicker), nameof(BeforePicker)));
            harmony.Patch(Required(typeof(DeckPickerTrayDisplay), "GetLastChosenDeckId"),
                postfix: new HarmonyMethod(typeof(NativeLoanerPicker), nameof(PreferClassicLoaners)));
            harmony.Patch(Required(typeof(DeckPickerTrayDisplay), "SetupDeckPages", new[] { typeof(List<CollectionDeck>) }),
                prefix: new HarmonyMethod(typeof(NativeLoanerPicker), nameof(OrdinaryPages)));
            harmony.Patch(Required(typeof(DeckTrayDeckListContent), "GetActiveDecks"),
                postfix: new HarmonyMethod(typeof(NativeLoanerPicker), nameof(CollectionDecks)));
            harmony.Patch(Required(typeof(CollectionDeckTray), "OnDeckCountUpdated"),
                prefix: new HarmonyMethod(typeof(NativeLoanerPicker), nameof(CollectionCount)));
            harmony.Patch(Required(typeof(LoanerDeckDisplay), "ShowLoanerFTUENotification"),
                prefix: new HarmonyMethod(typeof(NativeLoanerPicker), nameof(SkipTrialHint)));
            harmony.Patch(Required(typeof(LoanerDeckDisplay), "TickDownEligibilityTimer"),
                prefix: new HarmonyMethod(typeof(NativeLoanerPicker), nameof(SuppressTimer)));
            harmony.Patch(Required(typeof(LoanerDeckDisplay), "ConfirmDeckSelection", new[] { typeof(string) }),
                prefix: new HarmonyMethod(typeof(NativeLoanerPicker), nameof(Confirm)));
            harmony.Patch(Required(typeof(LoanerDeckSelectButton), "OnDeckChoiceButtonClicked"),
                postfix: new HarmonyMethod(typeof(NativeLoanerPicker), nameof(SelectionChanged)));
            harmony.Patch(Required(typeof(LoanerDeckDetailsController), "ShowPaginationFTUENotification"),
                prefix: new HarmonyMethod(typeof(NativeLoanerPicker), nameof(PaginationHint)));

            // Awake can inline the native timer iterator body; suppress that path too.
            var timerIterator = typeof(LoanerDeckDisplay).GetNestedTypes(AccessTools.all)
                .FirstOrDefault(type => type.Name.StartsWith("<TickDownEligibilityTimer>", StringComparison.Ordinal))
                ?? throw new MissingMemberException("LoanerDeckDisplay", "<TickDownEligibilityTimer> iterator");
            timerOwner = AccessTools.Field(timerIterator, "<>4__this") ?? throw new MissingFieldException(timerIterator.Name, "<>4__this");
            harmony.Patch(Required(timerIterator, "MoveNext"), prefix: new HarmonyMethod(typeof(NativeLoanerPicker), nameof(RetailTimerStep)));
            Ready = true;
        }
        catch (Exception error) when (!(error is OutOfMemoryException))
        {
            log?.LogWarning("LOANER_PICKER patching failed: " + error.Message);
            try { harmony.UnpatchSelf(); }
            catch (Exception cleanup) { log?.LogWarning("LOANER_PICKER patch rollback: " + cleanup.Message); }
        }
    }

    private static MethodInfo Required(Type type, string name, Type[] args = null) =>
        (args == null ? AccessTools.Method(type, name) : AccessTools.Method(type, name, args))
        ?? throw new MissingMethodException(type.FullName, name);

    private static void Disable(string reason, Exception error)
    {
        if (Ready) log?.LogWarning("LOANER_PICKER native loaner presentation off (" + reason + "): " + error.Message);
        Ready = false;
        try { Withdraw(); } catch { }
    }

    private static void Sync(bool settingUpPages = false)
    {
        if (!Ready) return;
        try
        {
            if (!NativeUIProbe.IsPlayLoanerContext(true))
            {
                if (projected) Withdraw();
                return;
            }
            var manager = FreeDeckMgr.Get();
            if (manager == null)
            {
                if (settingUpPages) throw new InvalidOperationException("Loaner manager unavailable during page setup.");
                if (projected) Withdraw();
                return;
            }
            if (!BuildDecks()) { if (projected) Withdraw(); return; }
            var map = loanerDecksField.GetValue(manager) as Dictionary<int, CollectionDeck>;
            var templateMap = loanerTemplatesField.GetValue(manager) as Dictionary<int, DeckTemplateDbfRecord>;
            if (map == null || templateMap == null) throw new InvalidOperationException("FreeDeckMgr loaner maps are missing.");
            if (map.Count != decks.Count || templateMap.Count != templates.Count
                || decks.Any(pair => !map.TryGetValue(pair.Key, out var deck) || !ReferenceEquals(pair.Value, deck))
                || templates.Any(pair => !templateMap.TryGetValue(pair.Key, out var row) || !ReferenceEquals(pair.Value, row)))
            {
                // Selector widgets capture these maps and can finish loading after a format switch.
                // Publish snapshots so rebuilding or withdrawing the page never clears a pending lookup.
                loanerDecksField.SetValue(manager, new Dictionary<int, CollectionDeck>(decks));
                loanerTemplatesField.SetValue(manager, new Dictionary<int, DeckTemplateDbfRecord>(templates));
            }
            // The client adds LOANER_DECK_DISPLAY only in this state. It never expires here.
            endSetter.Invoke(manager, new object[] { (DateTime?)DateTime.UtcNow.AddYears(50) });
            statusSetter.Invoke(manager, new object[] { FreeDeckMgr.FreeDeckStatus.TRIAL_PERIOD });
            if (!projected || projectedFormat != NativeUIProbe.LocalDeckFormat)
            {
                projectedFormat = NativeUIProbe.LocalDeckFormat;
                log?.LogInfo("LOANER_PICKER ready format=" + projectedFormat + " decks=" + decks.Count);
            }
            projected = true;
        }
        catch (Exception error) { Disable("projection failed", error); }
    }

    // FreeDeckMgr outlives the Play scene. Hub, Collection and matches must see no starter page.
    internal static void LeavePlayIfNeeded()
    {
        if (!projected) return;
        try { if (!NativeUIProbe.IsPlayLoanerContext(true)) Withdraw(); }
        catch (Exception error) { Disable("leaving Play", error); }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void Withdraw()
    {
        projected = false;
        highlighted = null;
        cachedSlots = null;
        var manager = FreeDeckMgr.Get();
        if (manager == null || statusSetter == null) return;
        statusSetter.Invoke(manager, new object[] { FreeDeckMgr.FreeDeckStatus.UNKNOWN });
        endSetter?.Invoke(manager, new object[] { (DateTime?)null });
        loanerDecksField?.SetValue(manager, new Dictionary<int, CollectionDeck>());
        loanerTemplatesField?.SetValue(manager, new Dictionary<int, DeckTemplateDbfRecord>());
    }

    private static bool BuildDecks()
    {
        if (NativeUIProbe.LocalDeckFormat == PegasusShared.FormatType.FT_CLASSIC && !LocalDecks.ClassicLoanersReady)
            return false;
        int[] slots = NativeUIProbe.VisibleStarterSlots();
        if (slots.Length == 0) return false;
        if (cachedSlots != null && slots.SequenceEqual(cachedSlots)
            && templates.All(pair => ReferenceEquals(GameDbf.DeckTemplate.GetRecord(pair.Key), pair.Value))) return true;
        decks.Clear(); templates.Clear();
        foreach (int slot in slots)
        {
            LocalDeck starter = NativeUIProjection.StarterForSlot(slot);
            if (starter == null) throw new InvalidOperationException("Loaner slot unavailable: " + slot);
            string key = starter.Id;
            if (!NativeUIProbe.TryGetProjectedStarterDeck(key, out CollectionDeck deck) || deck == null)
                throw new InvalidOperationException("Projected starter is unavailable: " + key);
            int templateId = FirstTemplateId + slot;
            deck.DeckTemplateId = templateId;
            deck.TemplateSource = Assets.DeckTemplate.SourceType.LOANER;
            deck.MarkNetworkContentsLoaded();
            EnsureRows(templateId, FirstCardId + slot * 100, starter, deck);
            var template = GameDbf.DeckTemplate.GetRecord(templateId)
                ?? throw new InvalidOperationException("starter template row missing: " + templateId);
            decks.Add(templateId, deck);
            templates.Add(templateId, template);
        }
        cachedSlots = slots;
        return decks.Count != 0;
    }

    private static void EnsureRows(int templateId, int firstCard, LocalDeck source, CollectionDeck deck)
    {
        var cards = deck.GetCardsWithCardID().ToArray();
        if (cards.Length != 30) throw new InvalidOperationException("starter must project all 30 cards: " + source.Id);
        var nativeCards = cards.Select(card => {
            int db = GameUtils.TranslateCardIdToDbId(card);
            if (db <= 0 || GameDbf.Card.GetRecord(db) == null) throw new InvalidOperationException("Missing native starter card: " + card);
            return db;
        }).ToArray();
        int hero = GameUtils.TranslateCardIdToDbId(NativeUIProbe.NativeBaseHero(deck));
        int heroClass = (int)deck.GetClass();
        // DBF Deck/DeckCard links use the stable template slot; CollectionDeck.ID remains the
        // stable projected deck ID used by CollectionManager and selection.
        int deckId = templateId;
        if (GameDbf.Deck.GetRecord(deckId) == null)
            Add(Row("Deck", deckId, new Dictionary<string, object> {
                ["NAME"] = deck.Name, ["DESCRIPTION"] = source.Strategy, ["ALT_DESCRIPTION"] = source.Strategy,
                ["TOP_CARD_ID"] = firstCard, ["PRECON_CLASS"] = heroClass }));
        for (int i = 0; i < nativeCards.Length; i++)
            if (GameDbf.DeckCard.GetRecord(firstCard + i) == null)
                Add(Row("DeckCard", firstCard + i, new Dictionary<string, object> {
                    ["CARD_ID"] = nativeCards[i], ["DECK_ID"] = deckId, ["NEXT_CARD"] = i + 1 == nativeCards.Length ? 0 : firstCard + i + 1 }));
        if (GameDbf.DeckTemplate.GetRecord(templateId) == null)
        {
            var art = GameDbf.DeckTemplate.GetRecords().Where(row => NativeShopDecks.IsInstalledTemplate(row.ID) && !string.IsNullOrEmpty(row.DisplayTexture))
                .OrderByDescending(row => row.ClassId == heroClass).FirstOrDefault();
            Add(Row("DeckTemplate", templateId, new Dictionary<string, object> {
                ["CLASS_ID"] = heroClass, ["HERO_CARD_ID"] = hero, ["DECK_ID"] = deckId, ["SORT_ORDER"] = templateId - FirstTemplateId,
                ["DISPLAY_CARD_ID"] = hero, ["DISPLAY_TEXTURE"] = art?.DisplayTexture ?? "", ["FORMAT_TYPE"] = (int)deck.FormatType,
                ["SOURCE_TYPE"] = (int)Assets.DeckTemplate.SourceType.LOANER, ["IS_FREE_REWARD"] = true, ["IS_STARTER_DECK"] = false }));
        }
    }

    private static NativeShopDecks.Row Row(string table, int id, Dictionary<string, object> values) =>
        new NativeShopDecks.Row { Table = table, Id = id, Values = values };
    private static void Add(NativeShopDecks.Row row) => NativeShopDecks.AddSyntheticRow(row);

    private static bool NeverSend(int __0)
    {
        // A deferred click may arrive after switching formats. Synthetic choices never go online.
        return !NativeUIProjection.IsStarterTemplate(__0);
    }

    private static bool LoanerDeckData() => !projected;

    private static void BeforeTray()
    {
        // New profile, favorites or collection models since the last visit to Play.
        cachedSlots = null;
        Sync();
    }

    private static void BeforePicker() => Sync();

    // Switching formats normally only repaints the tray. The detail widget binds its class buttons
    // once in Awake, so crossing the Classic boundary needs a fresh tray and detail widget.
    internal static void ReloadForGroupChange()
    {
        if (Ready) ReloadPlay();
    }

    // Ordinary pages also need rebuilding when Classic controls fail during tray fallback.
    internal static void ReloadPlay()
    {
        if (!NativeUIProbe.IsPlayLoanerContext(true)) return;
        if (ClientChecks.LoanerBindingsAvailable && projected && projectedFormat != NativeUIProbe.LocalDeckFormat)
        {
            try { Withdraw(); }
            catch (Exception error) { Disable("switching groups", error); }
        }
        var scene = SceneMgr.Get();
        if (!scene.IsSceneLoaded() || scene.IsTransitionNowOrPending()) return;
        log?.LogInfo("LOANER_PICKER reloading Play for " + NativeUIProbe.LocalDeckFormat);
        scene.ReloadMode();
    }

    private static void PreferClassicLoaners(ref long __result)
    {
        if (!Ready || !projected || !NativeUIProbe.IsPlayLoanerContext(true)) return;
        __result = NativeUIProjection.InitialPlayDeck(__result,
            projectedFormat == PegasusShared.FormatType.FT_CLASSIC,
            SceneMgr.Get().GetPrevMode() == SceneMgr.Mode.TOURNAMENT);
        try
        {
            int templateId = NativeUIProjection.RememberedLoanerTemplateId(__result,
                decks.Select(pair => new KeyValuePair<int, long>(pair.Key, pair.Value.ID)));
            if (templateId != 0) NativeUIProbe.RememberLoanerTemplate(templateId);
        }
        catch (Exception error) { log?.LogWarning("LOANER_PICKER selection cache failed: " + error.Message); }
    }

    private static void OrdinaryPages(ref List<CollectionDeck> __0)
    {
        Sync(settingUpPages: true);
        if (__0 == null || !NativeUIProbe.IsPlayLoanerContext(true)) return;
        __0 = NativeUIProjection.FilterOrdinaryStarterDecks(__0, deck => deck?.ID ?? 0, LocalLadder.Profile,
            Ready, casual: NativeUIProjection.CasualPlayMode && NativeUIProbe.LocalDeckFormat != PegasusShared.FormatType.FT_CLASSIC);
    }

    // The manager retains the originals for selection and cosmetics, even after a claim.
    private static bool CollectionContext => NativeUIProbe.IsolatedLaunch && LocalLadder.Profile != null
        && SceneMgr.IsInitialized()
        && SceneMgr.Get().GetMode() == SceneMgr.Mode.COLLECTIONMANAGER;

    internal static bool PersonalCollection => Ready && CollectionContext;

    private static void CollectionDecks(ref List<CollectionDeck> __result)
    {
        if (__result != null && CollectionContext)
            __result = NativeUIProjection.FilterOrdinaryStarterDecks(__result, deck => deck?.ID ?? 0,
                LocalLadder.Profile, PersonalCollection, collection: true);
    }

    private static void CollectionCount(ref int __0)
    {
        if (PersonalCollection) __0 = LocalLadder.Profile.CustomDeckCount;
    }

    private static bool SkipTrialHint() => !projected;

    private static bool SuppressTimer(LoanerDeckDisplay __instance, ref IEnumerator __result)
    {
        if (!Ready || !projected) return true;
        __result = PermanentTimer(__instance);
        return false;
    }
    private static bool RetailTimerStep(object __instance, ref bool __result)
    {
        if (!Ready || !projected) return true;
        try
        {
            if (timerOwner?.GetValue(__instance) is LoanerDeckDisplay display && display != null)
            {
                if (display.LoanerDeckInfoDataModel != null) display.LoanerDeckInfoDataModel.RemainingDeckTrialTime = "∞";
                display.StartCoroutine(PermanentTimer(display));
            }
        }
        catch (Exception error) { log?.LogWarning("LOANER_PICKER timer label clear failed: " + error.Message); }
        __result = false;
        return false;
    }
    private static IEnumerator PermanentTimer(LoanerDeckDisplay display)
    {
        while (projected && display != null)
        {
            if (display.LoanerDeckInfoDataModel != null)
                display.LoanerDeckInfoDataModel.RemainingDeckTrialTime = "∞";
            yield return new WaitForSeconds(1f);
        }
    }

    // Page two can leave the previous selection glowing, even though the details have changed.
    // Only clear the old loaner button. The native widget owns the new selection and hover effects.
    private static void SelectionChanged(LoanerDeckSelectButton __instance, string __0)
    {
        if (!projected || __0 != "Selected" || __instance == null || __instance == highlighted) return;
        var previous = highlighted;
        highlighted = __instance;
        if (previous == null) return;
        foreach (var node in previous.GetComponentsInChildren<Transform>(true))
            if (node.parent?.name == "HighlightRoot" && (node.name == "Selected_Card_Plane" || node.name == "Highlight_Card_Plane"))
                node.gameObject.SetActive(false);
    }

    // The highlighted detail can differ from the tray selection. Never let the retail handler
    // save a choice or send a request, even if the local dialog fails.
    private static bool Confirm(LoanerDeckDisplay __instance, string __0)
    {
        if (!projected) return true;
        if (__0 != "ConfirmDeckChoice" && __0 != "ConfirmDeckChoiceAndBypassTrial") return false;
        try
        {
            var profile = LocalLadder.Profile;
            if (profile.PackRevealPending) { Notice("Finish the pending pack reveal first."); return false; }
            var starter = SelectedStarter(__instance);
            if (starter == null) { Notice("Select an available loaner first."); return false; }
            string blocker = NativeUIProbe.PersonalDeckBlocker();
            if (blocker != null) { Notice(blocker); return false; }
            string group = starter.IsClassic ? "Classic" : "Standard and Wild";
            var display = __instance;
            var popup = new AlertPopup.PopupInfo {
                m_id = "solostone-claim-starter",
                m_headerText = "Claim " + starter.Name + "?",
                m_text = "Get the missing cards and save this deck in My Decks? All " + group
                    + " loaners will be removed from Play for this profile. This choice is permanent.",
                m_responseDisplay = AlertPopup.ResponseDisplay.CONFIRM_CANCEL,
                m_confirmText = "CLAIM", m_cancelText = NativeStrings.Get("GLOBAL_CANCEL", "Cancel").ToUpperInvariant(),
                m_keyboardEscIsCancel = true,
                m_responseCallback = (response, _) => {
                    if (response == AlertPopup.Response.CONFIRM) Claim(display, profile, starter);
                }
            };
            if (DialogManager.Get().ShowUniquePopup(popup))
                log?.LogInfo("LOANER_PICKER confirming " + starter.Id);
        }
        catch (Exception error) { log?.LogWarning("LOANER_PICKER confirmation failed: " + error.Message); }
        return false;
    }

    private static LocalDeck SelectedStarter(LoanerDeckDisplay display)
    {
        if (!projected || display == null || !NativeUIProbe.IsPlayLoanerContext(true)
            || !(selectedField.GetValue(display) is DeckTemplateDbfRecord selected)
            || !templates.TryGetValue(selected.ID, out var template) || !ReferenceEquals(selected, template)) return null;
        var starter = NativeUIProjection.StarterForSlot(selected.ID - FirstTemplateId);
        return starter != null && starter.IsClassic == (NativeUIProbe.LocalDeckFormat == PegasusShared.FormatType.FT_CLASSIC)
            && !LocalLadder.Profile.IsLoanerHidden(starter.Id) ? starter : null;
    }

    private static void Claim(LoanerDeckDisplay display, LocalProfile profile, LocalDeck starter)
    {
        bool saved = false;
        try
        {
            if (!ReferenceEquals(profile, LocalLadder.Profile) || SelectedStarter(display)?.Id != starter.Id) return;
            var copy = profile.ClaimStarter(starter.Id);
            saved = true;
            log?.LogInfo("LOANER_PICKER claimed " + starter.Id + " deck=" + copy.Id);
            Withdraw();
            NativeUIProbe.ProjectClaimedStarter(copy);
            SceneMgr.Get().ReloadMode();
        }
        catch (Exception error)
        {
            log?.LogWarning("LOANER_PICKER claim failed: " + error.Message);
            Notice(saved ? "Your deck was saved. Restart SoloStone to refresh My Decks."
                : "Your choice was not saved. " + error.Message);
        }
    }

    private static void Notice(string text)
    {
        try { DialogManager.Get()?.ShowPopup(new AlertPopup.PopupInfo {
            m_headerText = "Loaner Decks", m_text = text, m_responseDisplay = AlertPopup.ResponseDisplay.OK }); }
        catch (Exception error) { log?.LogWarning("LOANER_PICKER notice: " + error.Message); }
    }

    private static bool PaginationHint(LoanerDeckDetailsController __instance)
    {
        if (!projected) return true;
        if (paginationHintShown) return false;
        try
        {
            if (paginationHintField.GetValue(__instance) is Notification hint && hint != null) return false;
            paginationHintShown = true;
            return true;
        }
        catch (Exception error) { log?.LogWarning("LOANER_PICKER pagination hint: " + error.Message); return false; }
    }
}
