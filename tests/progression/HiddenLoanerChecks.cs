using System.Xml.Serialization;

// #57 (owner 2026-10-28): deleting a Core starter loaner in the tray hides it for this save; the menu restores them.
internal static class HiddenLoanerChecks
{
    static void Check(bool condition, string message) { if (!condition) throw new Exception(message); Console.WriteLine("PASS " + message); }
    static void Reject(Action action, string message)
    {
        try { action(); } catch (InvalidOperationException) { Console.WriteLine("PASS " + message); return; }
        throw new Exception("Expected rejection: " + message);
    }

    internal static void Run(string root)
    {
#if ENGINE_SOURCE
        var serializer = new XmlSerializer(typeof(LocalProfileData));
        LocalProfileData Read(string file) { using var stream = File.OpenRead(file); return (LocalProfileData)serializer.Deserialize(stream)!; }
        void Write(string file, LocalProfileData data) { using var stream = File.Create(file); serializer.Serialize(stream, data); }
        string dir = Path.Combine(root, "hidden-loaners"); Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "profile.xml");
        string[] starters = LocalDecks.PlayerCoreStarterDecks.Select(deck => deck.Id).ToArray();
        Check(NativeUIProjection.VisibleStarterSlots(starters, Array.Empty<string>(), classic: true).Length == 0
            && NativeUIProjection.VisibleStarterSlots(starters, Array.Empty<string>())
                .Select(slot => NativeUIProjection.StarterForSlot(slot).Id).SequenceEqual(starters),
            "Classic ignores Core starters and Standard and Wild share stable Core slots");
        string mage = starters.First(key => key == "player-core-mage"), priest = starters.First(key => key == "player-core-priest");
        Check(starters.Length == NativeUIProjection.PlayerLoanerCapacity && starters.All(LocalProfile.IsHideableLoaner)
            && !LocalProfile.IsHideableLoaner("player-rogue-imbue") && !LocalProfile.IsHideableLoaner(LocalDecks.TestDecisionsId)
            && !LocalProfile.IsHideableLoaner(LocalDecks.ClassicProofId)
            && !LocalProfile.IsHideableLoaner("custom:910000010") && !LocalProfile.IsHideableLoaner(null),
            "only the Core starter loaners can be hidden");
        Check(starters.Length == 11 && NativeUIProjection.PlayerLoanerKeys.SequenceEqual(starters),
            "Modern native loaner view contains exactly the eleven current Core starter decks");
        Check(LocalDecks.PlayerCoreStarterDecks.All(deck => deck.Build().Count == 30 && !string.IsNullOrWhiteSpace(deck.Strategy)),
            "each native starter loaner has thirty cards and strategy text");
        Check(NativeUIProjection.UsePlayLoanerPicker(true, true, true)
                && !NativeUIProjection.UsePlayLoanerPicker(false, true, true)
                && !NativeUIProjection.UsePlayLoanerPicker(true, false, true)
                && !NativeUIProjection.UsePlayLoanerPicker(true, true, false),
            "the native loaner picker is limited to fully initialized supported Play formats");
        int first = NativeUIProjection.FirstStarterTemplateId;
        int end = first + NativeUIProjection.PlayerLoanerCapacity + LocalDecks.ClassicHeroes.Count;
        Check(!NativeUIProjection.IsStarterTemplate(first - 1) && !NativeUIProjection.IsStarterTemplate(end)
            && Enumerable.Range(first, end - first).All(NativeUIProjection.IsStarterTemplate)
            && NativeUIProjection.StarterForSlot(end - first) == null
            && (LocalDecks.ClassicStarters.Count != 0
                || NativeUIProjection.StarterForSlot(NativeUIProjection.PlayerLoanerCapacity) == null),
            "deferred Classic choices stay local even when the Classic list is unavailable");
        var starterNativeIds = starters.Select(NativeUIProjection.DeckId).ToHashSet();
        var ordinary = new List<long> { starterNativeIds.First(), 910000010L, starterNativeIds.First(), 910000011L };
        using (var fresh = new LocalProfile(Path.Combine(dir, "fallback.xml")))
        {
            Check(NativeUIProjection.FilterOrdinaryStarterDecks(ordinary, id => id, fresh, true)
                    .SequenceEqual(new[] { 910000010L, 910000011L }),
                "only starters leave ordinary Play and Collection pages");
            Check(ReferenceEquals(ordinary, NativeUIProjection.FilterOrdinaryStarterDecks(ordinary, id => id, fresh, false)),
                "failed picker setup preserves the unclaimed tray");
        }
        var sessionKeys = starters.Where(key => key != mage && key != priest).ToArray();
        int[] hiddenSlots = NativeUIProjection.VisibleStarterSlots(sessionKeys, new[] { mage, priest });
        int[] expectedSessionSlots = Enumerable.Range(0, starters.Length).Where(slot => starters[slot] != mage && starters[slot] != priest).ToArray();
        Check(hiddenSlots.SequenceEqual(expectedSessionSlots)
                && NativeUIProjection.VisibleStarterSlots(sessionKeys, Array.Empty<string>()).SequenceEqual(expectedSessionSlots),
            "hiding and then restoring starters keeps the current session selection until restart");
        Check(NativeUIProjection.VisibleStarterSlots(starters.Concat(new[] { "my-non-core-deck", LocalDecks.TestDecisionsId }), Array.Empty<string>())
                .SequenceEqual(Enumerable.Range(0, starters.Length))
                && NativeUIProjection.VisibleStarterSlots(starters, starters).Length == 0,
            "a fresh session restores every Core starter, ignores non-starter keys, and permits all starters hidden");

        using (var profile = new LocalProfile(path))
        {
            profile.SelectCardBack(0);
            Check(profile.HiddenLoaners.Count == 0 && !File.ReadAllText(path).Contains("HiddenLoaners"), "a new save hides nothing and writes no element");
            Check(profile.HideLoaner(mage) && !profile.HideLoaner(mage) && profile.IsLoanerHidden(mage) && profile.HiddenLoaners.SequenceEqual(new[] { mage }),
                "hiding a starter commits once (idempotent)");
            Reject(() => profile.HideLoaner("player-rogue-imbue"), "a retired meta loaner cannot be hidden");
            Reject(() => profile.HideLoaner(LocalDecks.TestDecisionsId), "a test loaner cannot be hidden");
            Reject(() => profile.HideLoaner("910000010"), "a personal deck cannot be hidden");
            profile.HideLoaner(priest);
            profile.SelectCardBack(0);
        }
        byte[] bytes = File.ReadAllBytes(path);
        using (var profile = new LocalProfile(path))
        {
            Check(profile.HiddenLoaners.SequenceEqual(new[] { mage, priest }) && profile.Collection.Count > 0, "hidden starters persist across reload; cards untouched");
            profile.SelectCardBack(0);
        }
        Check(File.ReadAllBytes(path).SequenceEqual(bytes), "snapshot round trip keeps the hidden list byte-equal");

        // Projection: hidden starters drop out of the player tray; the others keep their stable slots.
        var all = NativeUIProjection.ProjectedLoanerKeys(0);
        var shown = NativeUIProjection.VisibleLoanerKeys(all, new[] { mage, priest });
        Check(shown.SequenceEqual(all.Where(key => key != mage && key != priest)) && shown.Count == all.Count - 2, "hidden starters are not projected");
        var personal = new[] { new KeyValuePair<long, long>(910000010L, 0) };
        var fullRanks = NativeUIProjection.ExpectedNativeSortOrders(personal, all);
        var hiddenRanks = NativeUIProjection.ExpectedNativeSortOrders(personal, shown);
        Check(shown.All(key => hiddenRanks[NativeUIProjection.DeckId(key)] == fullRanks[NativeUIProjection.DeckId(key)])
            && hiddenRanks[910000010L] == fullRanks[910000010L], "remaining starters keep their sort orders");
        Check(NativeUIProjection.ShowDeckBoxDeleteButton(true, true, NativeUIProjection.DeckId(mage), true)
            && NativeUIProjection.HideableLoanerKey(NativeUIProjection.DeckId(mage)) == mage
            && !NativeUIProjection.ShowDeckBoxDeleteButton(true, true, NativeUIProjection.DeckId("player-rogue-imbue"), true)
            && !NativeUIProjection.ShowDeckBoxDeleteButton(true, true, NativeUIProjection.DeckId(LocalDecks.TestDecisionsId), true)
            && NativeUIProjection.ShowDeckBoxDeleteButton(true, true, 910000010L, true)
            && !NativeUIProjection.ShowDeckBoxDeleteButton(true, true, NativeUIProjection.DeckId(mage), false)
            && NativeUIProjection.HideableLoanerKey(910000010L) == null,
            "starters show the native delete (hide) button; retired/test loaners never; personal decks unchanged");

        // A hidden starter cannot start a match (stale selection falls back to the picker's choice).
        using (var profile = new LocalProfile(path))
        {
            var deck = LocalDecks.Get(mage);
            Reject(() => NativeUIProjection.ValidateStart(profile, mage, deck, false), "a hidden starter cannot start a match");
            var visible = LocalDecks.Get(starters.First(key => key != mage && key != priest));
            Check(NativeUIProjection.ValidateStart(profile, visible.Id, visible, false) == null, "a shown starter still starts");
            Check(profile.RestoreLoaners() && !profile.RestoreLoaners() && profile.HiddenLoaners.Count == 0
                && !File.ReadAllText(path).Contains("HiddenLoaners"), "restore shows every starter again (idempotent; element gone)");
        }

        // A starter-shaped id with no current deck (a later build renamed or dropped that starter) loads and hides nothing.
        {
            var data = Read(path); data.HiddenLoaners = new List<string> { "player-core-bard" };
            string gone = Path.Combine(dir, "gone-starter.xml"); Write(gone, data);
            using var profile = new LocalProfile(gone);
            Check(profile.IsLoanerHidden("player-core-bard") && starters.All(key => !profile.IsLoanerHidden(key)),
                "a hidden id for a starter this build no longer has keeps the save loadable");
        }

        // #438: a Classic starter key passes the same stored-hide shape check, so a save that hid one stays loadable
        // even where the Classic catalog is absent; only an installed Classic starter can be hidden.
        {
            var data = Read(path); data.HiddenLoaners = new List<string> { "classic-mage" };
            string classic = Path.Combine(dir, "classic-hidden.xml"); Write(classic, data);
            byte[] classicBytes = File.ReadAllBytes(classic);
            using var profile = new LocalProfile(classic);
            Check(profile.IsLoanerHidden("classic-mage") && File.ReadAllBytes(classic).SequenceEqual(classicBytes),
                "a save hiding a Classic starter stays loadable and byte-equal");
            bool refused = false;
            try { profile.HideLoaner("classic-mage"); }
            catch (InvalidOperationException) { refused = true; }
            Check(refused == (LocalDecks.ClassicStarters.Count == 0), "hiding a Classic starter needs the installed Classic catalog");
            Check(profile.RestoreLoaners() && profile.HiddenLoaners.Count == 0 && !profile.IsLoanerHidden("classic-mage"),
                "restore clears a hidden Classic starter");
        }

        foreach (bool allCards in new[] { false, true })
        {
            string sandboxPath = Path.Combine(dir, "sandbox-claim-" + allCards + ".xml");
            var options = new ProfileOptions { InfiniteGold = true, AllCards = allCards };
            long deckId;
            using (var sandbox = new LocalProfile(sandboxPath, options))
            {
                sandbox.PersistNewProfile(options);
                var expected = LocalDecks.PlayerCoreStarterDecks.Single(d => d.Id == mage).CardIds
                    .GroupBy(id => id).ToDictionary(g => g.Key, g => Math.Max(g.Count(), sandbox.TotalOwnedCount(g.Key)));
                deckId = sandbox.ClaimStarter(mage).Id;
                Check(sandbox.IsSandbox && sandbox.IsDeckComplete(deckId)
                    && expected.All(row => sandbox.TotalOwnedCount(row.Key) == row.Value),
                    "Sandbox grants only missing copies with a " + (allCards ? "full" : "starter") + " collection");
            }
            using var restored = new LocalProfile(sandboxPath, options);
            Check(restored.CustomDeckCount == 1 && restored.IsDeckComplete(deckId)
                && starters.All(restored.IsLoanerHidden) && !restored.StarterGroupClaimed(true),
                "Sandbox keeps the Standard choice and leaves Classic available");
            Reject(() => restored.ClaimStarter(priest), "Sandbox cannot claim another Standard deck");
        }

        foreach (var starter in LocalDecks.PlayerCoreStarterDecks)
        {
            string save = Path.Combine(dir, starter.Id + ".xml");
            const string paired = "CATA_484";
            Dictionary<string, int> expected;
            long copyId;
            using (var profile = new LocalProfile(save))
            {
                if (starter.Id == mage)
                {
                    Check(starter.CardIds.Count(id => id == paired) == 2 && profile.TotalOwnedCount(paired) == 0,
                        "Mage fixture requires two unowned copies");
                    profile.CommitChange(next => {
                        next.PremiumCollection.Add(new LocalCardCount { Id = paired, Premium = 1, Count = 1, Acquired = 1 });
                        return true;
                    });
                }
                expected = starter.CardIds.GroupBy(id => id).ToDictionary(group => group.Key,
                    group => Math.Max(group.Count(), profile.TotalOwnedCount(group.Key)));
                copyId = profile.ClaimStarter(starter.Id).Id;
                VerifyClaim(profile);
            }
            using (var restored = new LocalProfile(save)) VerifyClaim(restored);

            void VerifyClaim(LocalProfile profile)
            {
                Check(profile.IsDeckComplete(copyId) && profile.GetDraft(copyId).Cards.SequenceEqual(starter.CardIds)
                    && expected.All(row => profile.TotalOwnedCount(row.Key) == row.Value),
                    "claim grants exactly the missing copies for " + starter.Id);
                if (starter.Id == mage)
                    Check(profile.OwnedCount(paired, 0) == 1 && profile.OwnedCount(paired, 1) == 1,
                        "one Golden copy counts toward the pair and only one Normal copy is granted");
            }
        }

        // The last missing pair in this expansion comes from the Mage starter.
        string completion = Path.Combine(dir, "starter-completion.xml");
        using (var profile = new LocalProfile(completion))
        {
            const string last = "CATA_484";
            var set = LocalShop.StandardCollectionCards.First(card => card.Id == last).Set;
            profile.CommitChange(next => {
                foreach (var card in LocalShop.StandardCollectionCards.Where(card => card.Set == set)
                    .GroupBy(card => LocalCardCatalog.CopyGroup(card.Id))
                    .Where(group => group.Key != LocalCardCatalog.CopyGroup(last)).Select(group => group.First()))
                {
                    int copies = LocalEconomy.PlayableCap(card);
                    next.Collection.Add(new LocalCardCount { Id = card.Id, Count = copies, Acquired = copies });
                }
                return true;
            });
            Check(profile.TotalOwnedCount(last) == 0 && !profile.OwnedCardBacks.Contains(189),
                "the Mage pair and completion reward are missing before claiming");
            profile.ClaimStarter(mage);
            Check(profile.OwnedCardBacks.Contains(189) && profile.PendingNonMatchAchievementNoticeId == "the-complete-works",
                "claiming the final pair awards the expansion card back and notice");
        }
        using (var restored = new LocalProfile(completion))
            Check(restored.Achievements.Unlocks.Count(row => row.Id == "the-complete-works") == 1
                && restored.OwnedCardBacks.Contains(189) && restored.PendingNonMatchAchievementNoticeId == "the-complete-works",
                "the claim reward and notice survive restart exactly once");

        string pending = Path.Combine(dir, "pending.xml");
        using (var profile = new LocalProfile(pending))
        {
            profile.CommitChange(next => { next.GoldBalance = LocalEconomy.PackPrice; return true; });
            profile.BuyPack();
            profile.BeginNativePack();
        }
        using (var profile = new LocalProfile(pending))
        {
            byte[] before = File.ReadAllBytes(pending);
            try { profile.ClaimStarter(mage); throw new Exception("claimed during pack reveal"); }
            catch (InvalidOperationException e) when (e.Message == "A native pack reveal is pending.") { }
            Check(profile.PackRevealPending && before.SequenceEqual(File.ReadAllBytes(pending)),
                "pending reveal after restart blocks claims before collection changes");
        }
        string claimed = Path.Combine(dir, "claimed.xml");
        File.Copy(path, claimed);
        using (var profile = new LocalProfile(claimed))
        {
            var before = profile.Collection;
            profile.HideLoaner(priest);
            Reject(() => profile.ClaimStarter(priest), "hidden starter cannot be claimed");
            byte[] unchanged = File.ReadAllBytes(claimed);
            profile.CommitFailure = phase => { if (phase == "replace") throw new IOException("claim fault"); };
            try { profile.ClaimStarter(mage); throw new Exception("claim should fail before replacement"); }
            catch (IOException) { }
            finally { profile.CommitFailure = null; }
            Check(!profile.StarterGroupClaimed(false) && profile.CustomDeckCount == 0 && unchanged.SequenceEqual(File.ReadAllBytes(claimed))
                && before.OrderBy(row => row.Key).SequenceEqual(profile.Collection.OrderBy(row => row.Key)), "failed claim saves no cards, deck or choice");
            var copy = profile.ClaimStarter(mage);
            Check(copy.Format == LocalProfile.StandardFormat && copy.Cards.SequenceEqual(LocalDecks.Get(mage).CardIds)
                && profile.IsDeckComplete(copy.Id) && starters.All(profile.IsLoanerHidden) && !profile.StarterGroupClaimed(true),
                "one Standard claim grants a playable deck and retires only Standard and Wild");
            Check(NativeUIProjection.FilterOrdinaryStarterDecks(ordinary, id => id, profile, false)
                .SequenceEqual(new[] { 910000010L, 910000011L }), "picker failure cannot restore a retired group");
            Check(!profile.HideLoaner(mage) && profile.HiddenLoaners.Count == 0,
                "retired Standard starters cannot be hidden again");
            profile.DeleteDraft(copy.Id);
            profile.RestoreLoaners();
        }
        using (var profile = new LocalProfile(claimed))
        {
            byte[] before = File.ReadAllBytes(claimed);
            Reject(() => profile.ClaimStarter(priest), "deletion, restore and reload cannot undo a claim");
            Check(before.SequenceEqual(File.ReadAllBytes(claimed)) && profile.CustomDeckCount == 0, "duplicate claim writes nothing");
        }
        using (var other = new LocalProfile(path))
            Check(!other.StarterGroupClaimed(false), "a different profile keeps its starters");

        foreach (var (name, standard, classic) in new[] {
            ("empty", "", "classic-mage"), ("swapped", "classic-mage", "classic-priest"),
            ("wrong-classic", mage, priest), ("bare-prefix", mage, "classic-"), ("unknown", "custom:1", "classic-mage") })
        {
            var data = Read(path);
            data.ClaimedStandardStarter = standard;
            data.ClaimedClassicStarter = classic;
            string bad = Path.Combine(dir, "bad-claim-" + name + ".xml"); Write(bad, data);
            Reject(() => { using var profile = new LocalProfile(bad); }, "invalid starter claim rejected: " + name);
        }
        // Tamper: non-starter or repeated ids are rejected on load.
        foreach (var (name, hidden) in new[] { ("retired", new[] { "player-rogue-imbue" }),
            ("duplicate", new[] { mage, mage }), ("personal", new[] { "custom:910000010" }),
            ("test-classic", new[] { LocalDecks.ClassicProofId }) })
        {
            var data = Read(path); data.HiddenLoaners = hidden.ToList();
            string bad = Path.Combine(dir, "bad-" + name + ".xml"); Write(bad, data);
            Reject(() => { using var profile = new LocalProfile(bad); }, "hidden starter list rejected: " + name);
        }
#endif
    }
}
