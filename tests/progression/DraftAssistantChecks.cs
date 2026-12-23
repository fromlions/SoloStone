using System;
using System.Collections.Generic;
using System.Linq;

// The Classic Arena draft assistant without its screen: the sums of DraftValues on a made-up set with known answers, the words of
// DraftAdviceText, and the shipped data files (one per draft pool and class).
internal static class DraftAssistantChecks
{
    private static void Check(bool ok, string message) { if (!ok) throw new Exception("DraftAssistant: " + message); }
    private static bool Refused<T>(Action act) where T : Exception { try { act(); return false; } catch (T) { return true; } }
    private static readonly string[] None = Array.Empty<string>();

    internal static void Run()
    {
        Scores(); Words(); Files();
        Console.WriteLine("PASS DraftAssistant: scores, synergy, deck and curve ratings, texts and the nine data files");
    }

    // Twelve equally common cards. R rewards the tribe of M and N, and two members alone do nothing for each other. P and Q are a
    // measured pair. X is the strongest card and goes with nothing, like the six plain cards that keep the tribe a small part of the set.
    private static readonly string MadeUp = "{\"schema\":1,\"mode\":\"classic\",\"class\":\"MAGE\",\"deck\":30,\"seen\":16,\"deckWins\":60000,\"cards\":["
        + string.Join(",", new[] { "M", "N", "P", "Q", "R" }.Select(id => Row(id, 0)).Append(Row("X", 500)).Concat(Enumerable.Range(1, 6).Select(i => Row("plain" + i, 0))))
        + "],\"tables\":[{\"code\":\"tribe\",\"groups\":3,\"group\":[2,2,0,0,1,0,0,0,0,0,0,0],\"value\":[0,0,0,0,1000,0],\"error\":[0,0,0,0,200,0]},"
        + "{\"code\":\"curve\",\"groups\":2,\"group\":[0,0,0,0,0,0,1,1,1,1,1,1],\"value\":[-10,0,0],\"error\":[1,1,1]}],"
        + "\"links\":[[2,3,3000,500]]}";
    private static string Row(string id, int strength, int repeat = -100) => "[\"" + id + "\"," + strength + ",100000,100000," + repeat + "]";
    private static DraftValues Read(string text) => DraftValues.Read(EmbeddedJson.Parse(text));

    private static void Scores()
    {
        var values = Read(MadeUp);
        var first = values.Advise(None, new[] { "M", "R", "X" });
        Check(first[0].Id == "X" && first[0].Slot == 2 && first[0].Rank == 1 && first.All(card => card.DeckEffect == 0), "the first pick is strength only");
        var members = new[] { "M", "M", "N", "N" };
        var later = values.Advise(members, new[] { "N", "R", "X" });
        Check(later[0].Id == "R" && later[0].DeckEffect > 0, "drafted members make their rewarder the best card");
        var turned = values.Advise(members.Reverse().ToArray(), new[] { "X", "R", "N" });
        Check(later.Select(card => card.Score).SequenceEqual(turned.Select(card => card.Score)), "neither the order of the deck nor of the offer matters");
        Check(values.Advise(new[] { "X", "X", "X", "X" }, new[] { "R" })[0].DeckEffect < 0, "a rewarder without members loses value");
        Check(values.Partners("R", members).OrderBy(id => id).SequenceEqual(new[] { "M", "N" }) && values.Partners("M", new[] { "R" }).SequenceEqual(new[] { "R" }), "synergy counts both ways");
        Check(values.Partners("M", new[] { "N", "M", "X" }).Count == 0, "two members without a rewarder are no synergy");
        Check(values.Partners("Q", new[] { "P", "X" }).SequenceEqual(new[] { "P" }), "a measured pair is synergy");
        var unknown = values.Advise(members, new[] { "new-card", "X", "N" });
        Check(unknown[2].Id == "new-card" && !unknown[2].Known && unknown[2].Tier == 0 && unknown[0].Known, "a card without data comes last, unrated");
        double Wins(params string[] deck) => values.Review(deck).Wins.Value;
        Check(Wins() == 60 && Wins("X") > 60 && Wins("M", "R") > Wins("M", "P"), "the deck rating follows strength and synergy");
        Check(values.Curve(None) == null, "no curve rating without the spread of average curves");
        var curves = Read(MadeUp.Replace("\"links\"", "\"curveSpread\":[[0,10],[0,10],[0,10],[0,10]],\"links\""));
        Check(curves.Curve(members) < curves.Curve(new[] { "M", "N", "plain1", "plain2" }), "a one-sided curve rates below a balanced one");
        var third = values.Advise(new[] { "P", "P" }, new[] { "P" })[0];
        Check(third.Copies == 2 && third.CopiesEffect < 0 && third.Cost.Group == 0 && third.Cost.Count == 2 && third.Cost.Expected == 1, "copies and costs are counted");
        Check(Refused<ArgumentException>(() => values.Advise(Enumerable.Repeat("X", 30).ToArray(), new[] { "X" })), "a full deck is refused");
        foreach (var edit in new[] { ("\"schema\":1", "\"schema\":2"), ("[\"N\",", "[\"M\","), ("\"group\":[2,", "\"group\":[3,"), ("[2,3,3000", "[2,12,3000") })
            Check(Refused<System.IO.InvalidDataException>(() => Read(MadeUp.Replace(edit.Item1, edit.Item2))), "a damaged file is refused: " + edit.Item2);
    }

    private static void Words()
    {
        var values = Read(MadeUp);
        var members = new[] { "M", "M", "N", "N" };
        string Body(IReadOnlyList<string> deck, string id) =>
            DraftAdviceText.Body(values.Advise(deck, new[] { id }).Single(), values.Partners(id, deck), card => "<" + card + ">");
        var lines = Body(members, "R").Split('\n');
        Check(lines.Length == 3 && lines[1].StartsWith("With your deck: +", StringComparison.Ordinal) && lines[2] == "Synergy: <M>, <N>", "the gain and its partners");
        int Last(string line) => int.Parse(line.Substring(line.LastIndexOf(' ') + 1), System.Globalization.NumberStyles.AllowLeadingSign);
        Check(lines[0].StartsWith("Base value: ", StringComparison.Ordinal)
            && (Last(lines[0]) + Last(lines[1])).ToString() == DraftAdviceText.Score(values.Advise(members, new[] { "R" })[0]), "base and deck add up to the rating");
        lines = Body(new[] { "P", "P", "P", "P" }, "P").Split('\n');
        Check(lines.Length == 3 && lines[1].StartsWith("With your deck: -", StringComparison.Ordinal) && lines[2] == "Copies in your deck: 4", "too many copies");
        Check(Body(None, "R") == "" && Body(None, "new-card") == "Not rated.", "nothing to say without a deck, and an unrated card says so");
        Check(DraftAdviceText.Score(values.Advise(None, new[] { "X" })[0]) == "96" && DraftAdviceText.Score(values.Advise(None, new[] { "new-card" })[0]) == "?", "the number on the flag");
        string Name(string id) => "<" + id + ">";
        var strong = values.Review(new[] { "X", "X", "X", "X", "X", "M" });
        Check(strong.Best == "X" && strong.Strength > 0 && values.Review(None).Heavy == -1, "the review names the best card, and an empty deck has no curve advice");
        Check(DraftAdviceText.Deck(new DeckReview { Strength = 3, Together = -3, Best = "X", Weakest = "M" }, 30, Name)
            == "You have strong cards. They don't fit together very well. <X> is your best card, <M> your weakest.", "the deck in words");
        Check(DraftAdviceText.Deck(new DeckReview { Strength = -3, Together = 3, Best = "X", Weakest = "X" }, 30, Name)
            == "Your cards are on the weak side. They work well together.", "a weak deck in words");
        Check(DraftAdviceText.Deck(new DeckReview { Best = "X", Weakest = "X" }, 30, Name) == "Your cards are about average.", "an average deck in words");
        string Costs(double gain, int count, int group) => DraftAdviceText.Body(new CardAdvice { Known = true, BaseBeats = .5, Beats = .5 + gain,
            Cost = new CostReason { Group = group, Points = gain, Count = count, Expected = 3 } }, None, Name).Split('\n').Last();
        Check(Costs(.1, 0, 1) == "You're short on 2-drops." && Costs(.1, 6, 1) == "Goes well with all your 2-drops."
            && Costs(-.1, 6, 6) == "You already have many cards that cost 7 or more.", "what the costs in the deck do to a card");
        Check(Costs(.1, 4, 1) == "With your deck: +10", "a usual number of cards of one cost is not worth a line");
        var offered = values.Advise(None, new[] { "X" })[0];
        Check(DraftAdviceText.Meaning(offered, true) != DraftAdviceText.Meaning(offered, false), "a hidden rating says why");
        var curve = new DeckReview { Heavy = 5, Light = 0 };
        Check(DraftAdviceText.Curve(curve, 40, 30, true) == "Your curve could be better. It's heavy on 6-drops and light on 1-drops.", "a finished curve in words");
        Check(DraftAdviceText.Curve(curve, 60, 12, false) == "This is a good curve. You have plenty of 6-drops, so look for 1-drops.", "a curve that can still change");
        Check(DraftAdviceText.Curve(curve, 90, 30, true) == "This is a great curve.", "a great curve is not criticised");
        Check(DraftAdviceText.Curve(curve, 10, 3, false) == "Too early to say. Pick a few more cards.", "nothing to say after three cards");
        Check(!DraftAdviceText.RatesDeck(DraftAdviceMode.AfterDraft, false) && DraftAdviceText.RatesDeck(DraftAdviceMode.AfterDraft, true)
            && DraftAdviceText.RatesDeck(DraftAdviceMode.DeckOnly, false) && !DraftAdviceText.RatesDeck(DraftAdviceMode.Off, true), "each mode shows the deck rating when it says");
        LocalUiText.LocaleProvider = () => "zhCN";
        try { Check(DraftAdviceText.Title(DraftAdviceMode.Hover) == "评分：悬停显示" && DraftAdviceText.Title(DraftAdviceMode.DeckOnly) == "仅套牌评分", "the title in Chinese"); }
        finally { LocalUiText.LocaleProvider = null; }
        Check(Enum.GetValues<DraftAdviceMode>().Select(DraftAdviceText.ModeName).Distinct().Count() == 6, "every mode has its own name");
    }

    private static void Files()
    {
        var assembly = typeof(DraftAssistantChecks).Assembly;
        var pool = LocalDecks.ClassicLedger.Value.Values.Where(DraftRules.For(ArenaMode.Classic).Eligible).ToArray();
        Check(pool.Length > 0, "no Classic cards to compare the data with");
        foreach (string hero in LocalDecks.ClassicHeroes)
        {
            string name = SabberStoneCore.Model.Cards.FromId(hero).Class.ToString();
            using var stream = assembly.GetManifestResourceStream("SoloStone.DraftValues.classic-" + name + ".json");
            Check(stream != null, "no data for " + name);
            var values = DraftValues.Read(EmbeddedJson.Read(stream));
            Check(values.Mode == "classic" && values.Class == name && values.DeckSize == 30, name + " data is for this draft");
            Check(values.ClassWins is > 30 and < 70 && values.Review(None).Wins is > 30 and < 90, name + " has its class and deck ratings");
            Check(values.UsualCosts.Count == 8 && Math.Abs(values.UsualCosts.Sum() - 30) < .1, name + " has the costs of an average deck");
            var offered = pool.Where(card => card.Class.ToString() == name || card.Class.ToString() == "NEUTRAL").ToArray();
            var missing = values.Missing(offered.Select(card => card.Id));
            Check(missing.Count == 0, name + " rates every card the draft offers, not: " + string.Join(" ", missing));
            // Drafts over the same offers: following the advice must give a better deck than taking the first card.
            double advised = 0, first = 0;
            for (int seed = 0; seed < 10; seed++)
            {
                List<string> followed = new List<string>(), taken = new List<string>();
                for (int slot = 0; slot < 30; slot++)
                {
                    int decision = StableSeed.Derive(StableSeed.Derive(seed, slot), 0);
                    var offer = Enumerable.Range(0, 3).Select(i => values.Cards[StableSeed.Index(StableSeed.Derive(decision, i), values.Cards.Count)])
                        .Distinct().ToArray();
                    var advice = values.Advise(followed, offer);
                    bool sound = advice.All(card => card.Known && card.Tier is >= 1 and <= DraftValues.Tiers && card.Beats is >= 0 and <= 1);
                    Check(sound && advice.Count == offer.Length, name + " advice at pick " + (slot + 1));
                    followed.Add(advice[0].Id); taken.Add(offer[0]);
                }
                Check(values.Curve(followed) is > 0 and < 1, name + " rates the curve");
                advised += values.Review(followed).Wins.Value; first += values.Review(taken).Wins.Value;
            }
            Check(advised > first + 100, name + " advice makes better decks than the first card offered");
        }
    }
}
