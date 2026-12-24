using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MiniJSON;

// Advice for one Arena pick, from win rates measured beforehand in complete bot games (one file per draft pool and class).
// Points are percentage points of win rate. A card's score is its strength against the average offered card, plus how much
// better or worse it fits the cards drafted so far than the average drafted deck. That second part is zero before the first
// pick and grows with the deck, so no hand-set weight is needed. A card's deck sum uses whole numbers in card order: the
// same deck gives the same card scores in any draft order.
internal sealed class DraftValues
{
    public const int Schema = 1;
    // Tiers are equal shares of the cards the draft can offer.
    public const int Tiers = 5;
    // The minimum for a partner: points of win rate, and multiples of the standard error.
    private const double PartnerPoints = .4, PartnerErrors = 1.5;
    // The smallest gain, in points of win rate, for which a swap is suggested.
    private const double SwapPoints = .08;
    private const int MostNamed = 3;

    private sealed class Table
    {
        internal string Code;
        internal int Groups;
        internal int[] Group; // Per card.
        // Lower triangle, thousandths of a point.
        internal int[] Value, Error;
        // At most a quarter of the cards have this property (a tribe, say), so a match is a synergy worth naming.
        internal bool Shared;
        // The average drafted deck per group, in the unit of share.
        internal long[] Normal;
        internal static int Cell(int a, int b) => a >= b ? a * (a + 1) / 2 + b : b * (b + 1) / 2 + a;
    }

    private struct Link { internal int Card, Value, Error; }

    // The deck so far: how far each count is from what the average drafted deck would hold by now (scaled by unit).
    private sealed class DeckState
    {
        internal int Known;
        internal int[] Count;
        internal long[] Above;
        // Per table and group. Effect: what a card of the group gains from the deck.
        internal long[][] GroupAbove, Effect;
        internal int[][] GroupCount;
    }

    private readonly string[] ids;
    private readonly Dictionary<string, int> at;
    // repeat: the effect of another copy, negative for most cards.
    private readonly int[] strength, share, odds, repeat;
    // Cache: each card's Together value on its own.
    private readonly double?[] own;
    private readonly Table[] tables;
    private readonly Link[][] links;
    private readonly int seen;
    // Index of the mana curve table, or -1.
    private readonly int curve;
    private readonly long unit, oddsTotal;
    // Per number of drafted cards: mean and spread of the curve points of average drafted decks.
    private readonly int[][] curveSpread;
    // The same for all points of a deck, of drafts by players of every level: from one who takes the best card a third of the time to one
    // who always does.
    private readonly int[][] deckSpread;
    // One unit of a whole-number deck sum, in points.
    private readonly double scale;

    // Mode and Class: tests only.
    public string Mode { get; }
    public string Class { get; }
    public int DeckSize { get; }
    // Of 100 games between equal players: what this class wins against the other classes. Null while they have not been played.
    public double? ClassWins { get; }
    // Cards per mana cost (0 to 7 and more) in the average finished deck, as whole cards. Null when the file has none.
    public IReadOnlyList<int> UsualCosts { get; }
    public IReadOnlyList<string> Cards => ids;

    // json: the parsed file, from MiniJSON in the plugin and the stricter EmbeddedJson in the tests. What it holds:
    // cards   [id, strength, share, odds, repeat]: what a copy adds to the win rate; how often the average drafted deck holds the card and how
    //         often it is offered, both only against their own sum; what a second copy adds on top of strength, mostly below 0.
    // tables  groups: how many; group: that of each card, in the order of cards; value and error: what two cards of these groups do for each
    //         other, per pair of groups, as the lower triangle row by row. "curve" groups by cost and "kind" by minion, spell and weapon. In
    //         every other table 0 is any other card, 1 a card whose text asks for the property in its name, 2 a card that has it, 3 both;
    //         "against" is text that hurts such cards, or too many of them.
    // links   [card, card, value, error]: the same for two single cards, by their place in cards, on top of the tables.
    // Values and errors are in thousandths of a percentage point of win rate.
    public static DraftValues Read(object json) => new DraftValues(EmbeddedJson.Object(json));

    private DraftValues(JsonNode root)
    {
        int schema = Required(root, "schema");
        if (schema != Schema) throw new InvalidDataException("Draft values: schema " + schema + " is not supported.");
        Mode = RequiredText(root, "mode"); Class = RequiredText(root, "class");
        DeckSize = Required(root, "deck"); seen = Required(root, "seen");
        if (seen < 2 || seen > DeckSize) throw new InvalidDataException("Draft values: bad deck size.");
        ClassWins = EmbeddedJson.Integer(root, "classWins") / 1000.0;
        UsualCosts = root.TryGetValue("usualCosts", out object usual) ? Ints(usual) : null;
        curveSpread = root.TryGetValue("curveSpread", out object spread) ? EmbeddedJson.Array(spread).Select(Ints).ToArray() : null;
        deckSpread = root.TryGetValue("deckSpread", out spread) ? EmbeddedJson.Array(spread).Select(Ints).ToArray() : null;
        var rows = RequiredList(root, "cards");
        int n = rows.Count;
        if (n == 0) throw new InvalidDataException("Draft values: no cards.");
        ids = new string[n]; strength = new int[n]; share = new int[n]; odds = new int[n]; repeat = new int[n]; own = new double?[n];
        at = new Dictionary<string, int>(n, StringComparer.Ordinal);
        for (int i = 0; i < n; i++)
        {
            var row = EmbeddedJson.Array(rows[i]);
            if (row.Count != 5) throw new InvalidDataException("Draft values: bad card row " + i + ".");
            ids[i] = row[0] as string ?? throw new InvalidDataException("Draft values: bad card row " + i + ".");
            strength[i] = Int(row[1]); share[i] = Int(row[2]); odds[i] = Int(row[3]); repeat[i] = Int(row[4]);
            if (at.ContainsKey(ids[i]) || share[i] < 0 || odds[i] < 0) throw new InvalidDataException("Draft values: bad card row " + i + ".");
            at.Add(ids[i], i);
        }
        unit = share.Sum(x => (long)x); oddsTotal = odds.Sum(x => (long)x);
        if (unit <= 0 || oddsTotal <= 0) throw new InvalidDataException("Draft values: no draft shares.");
        // Values hold for a card among the first cards of a deck. One given other card is there too in (seen-1) of (deck-1) games.
        scale = (seen - 1) / (double)(DeckSize - 1) / unit / 1000.0;
        tables = RequiredList(root, "tables").Select(x => ReadTable(EmbeddedJson.Object(x), n)).ToArray();
        curve = Array.FindIndex(tables, table => table.Code == "curve");
        var found = new List<Link>[n];
        var pairs = new HashSet<long>();
        foreach (var value in RequiredList(root, "links"))
        {
            var row = EmbeddedJson.Array(value);
            int a = Int(row[0]), b = Int(row[1]);
            if (a < 0 || b < 0 || a >= n || b >= n || !pairs.Add((long)Math.Min(a, b) * n + Math.Max(a, b)))
                throw new InvalidDataException("Draft values: bad pair.");
            (found[a] = found[a] ?? new List<Link>()).Add(new Link { Card = b, Value = Int(row[2]), Error = Int(row[3]) });
            if (a != b) (found[b] = found[b] ?? new List<Link>()).Add(new Link { Card = a, Value = Int(row[2]), Error = Int(row[3]) });
        }
        links = found.Select(x => x == null ? Array.Empty<Link>() : x.OrderBy(link => link.Card).ToArray()).ToArray();
    }

    private Table ReadTable(JsonNode row, int n)
    {
        var table = new Table { Code = RequiredText(row, "code"), Groups = Required(row, "groups"), Group = Ints(RequiredList(row, "group")),
            Value = Ints(RequiredList(row, "value")), Error = Ints(RequiredList(row, "error")) };
        int cells = table.Groups * (table.Groups + 1) / 2;
        if (table.Groups < 1 || table.Group.Length != n || table.Value.Length != cells || table.Error.Length != cells || table.Group.Any(g => g < 0 || g >= table.Groups))
            throw new InvalidDataException("Draft values: bad table " + table.Code + ".");
        table.Shared = table.Code != "curve" && table.Code != "kind" && table.Group.Count(group => group != 0) <= n / 4;
        table.Normal = new long[table.Groups];
        for (int i = 0; i < n; i++) table.Normal[table.Group[i]] += share[i];
        return table;
    }

    private bool Knows(string id) => id != null && at.ContainsKey(id);

    public IReadOnlyList<CardAdvice> Advise(IReadOnlyCollection<string> drafted, IReadOnlyList<string> offers)
    {
        if (drafted.Count >= DeckSize) throw new ArgumentException("The deck is already full.", nameof(drafted));
        var deck = Deck(drafted);
        var known = offers.Select((id, slot) => new { id, slot }).Where(x => Knows(x.id))
            .Select(x => new CardAdvice { Id = x.id, Slot = x.slot, Known = true, Score = Total(at[x.id], deck) })
            .OrderByDescending(x => x.Score).ThenBy(x => x.Id, StringComparer.Ordinal).ThenBy(x => x.Slot).ToList();
        var pool = Enumerable.Range(0, ids.Length).Select(i => Total(i, deck)).ToArray();
        var alone = strength.Select(points => points / 1000.0).ToArray();
        for (int i = 0; i < known.Count; i++)
        {
            var card = known[i];
            int c = at[card.Id];
            card.Rank = i + 1;
            card.DeckEffect = card.Score - alone[c];
            card.Beats = Beats(card.Score, pool);
            card.BaseBeats = Beats(alone[c], alone);
            card.Tier = Math.Min(Tiers, 1 + (int)((1 - card.Beats) * Tiers));
            card.Copies = deck.Count[c];
            card.CopiesEffect = deck.Above[c] * repeat[c] * scale;
            card.SynergyEffect = Synergy(c, deck);
            card.Costs = Costs(c, deck);
        }
        known.AddRange(offers.Select((id, slot) => new { id, slot }).Where(x => !Knows(x.id)).Select(x => new CardAdvice { Id = x.id, Slot = x.slot }));
        return known;
    }

    private CostReason[] Costs(int card, DeckState deck)
    {
        if (curve < 0) return Array.Empty<CostReason>();
        var table = tables[curve];
        double Points(int group) => deck.GroupAbove[curve][group] * table.Value[Table.Cell(table.Group[card], group)] * scale;
        return Enumerable.Range(0, table.Groups).OrderByDescending(group => Math.Abs(Points(group))).Select(group => new CostReason {
            Group = group, Own = table.Group[card], Points = Points(group), Count = deck.GroupCount[curve][group],
            Expected = deck.Known * (double)table.Normal[group] / unit }).ToArray();
    }

    // The drafted cards that go well with this card, best first: from the tables for rare properties (Table.Shared) and the
    // measured pairs. Only effects clearly larger than their error.
    public IReadOnlyList<string> Partners(string id, IEnumerable<string> drafted)
    {
        if (!Knows(id)) return Array.Empty<string>();
        int card = at[id];
        var found = new List<KeyValuePair<string, double>>();
        foreach (string other in drafted.Distinct().Where(Knows))
        {
            int partner = at[other];
            double points = 0, variance = 0;
            foreach (var table in tables.Where(table => table.Shared))
            {
                int cell = Table.Cell(table.Group[card], table.Group[partner]);
                points += table.Value[cell]; variance += (double)table.Error[cell] * table.Error[cell];
            }
            foreach (var link in links[card].Where(link => link.Card == partner)) { points += link.Value; variance += (double)link.Error * link.Error; }
            if (points >= PartnerPoints * 1000 && points > PartnerErrors * Math.Sqrt(variance)) found.Add(new KeyValuePair<string, double>(other, points));
        }
        return found.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key).ToList();
    }

    // The deck rating, where it comes from, and the swaps that would help the curve most. Picks still to come count as
    // average ones. A card's points hold for games in which it is among the first cards: seen of DeckSize games.
    public DeckReview Review(IReadOnlyCollection<string> drafted)
    {
        var review = new DeckReview();
        if (drafted.Count == 0) return review;
        var deck = Deck(drafted);
        double strong = 0, together = Together(deck);
        for (int i = 0; i < ids.Length; i++) strong += deck.Above[i] / (double)unit * strength[i] / 1000.0;
        // Leave out what each card scores with itself.
        foreach (string id in drafted.Where(Knows)) together -= own[at[id]] ?? (own[at[id]] = Together(Deck(new[] { id }))).Value;
        review.Strength = strong * seen / DeckSize; review.Together = together * seen / DeckSize;
        if (deckSpread != null && drafted.Count <= deckSpread.Length) review.Beats = Place(review.Strength + review.Together, deckSpread[drafted.Count - 1]);
        var cards = drafted.Where(Knows).Distinct().OrderByDescending(id => strength[at[id]]).ThenBy(id => id, StringComparer.Ordinal).ToArray();
        review.Best = cards.FirstOrDefault(); review.Weakest = cards.LastOrDefault();
        if (curve < 0) return review;
        // One card fewer of a cost there is more of than usual, one more of a cost there is less of.
        var table = tables[curve];
        long[] above = deck.GroupAbove[curve], effect = deck.Effect[curve];
        double[] fewer = new double[table.Groups], more = new double[table.Groups];
        for (int from = 0; from < table.Groups; from++)
            for (int to = 0; to < table.Groups; to++)
            {
                if (above[from] <= 0 || above[to] >= 0) continue;
                long self = table.Value[Table.Cell(from, from)] + table.Value[Table.Cell(to, to)] - 2L * table.Value[Table.Cell(from, to)];
                double gain = (effect[to] - effect[from] + unit * self / 2.0) * scale * seen / DeckSize;
                // Part of a card above the usual number is not much of that cost.
                if (above[from] >= unit) fewer[from] = Math.Max(fewer[from], gain);
                more[to] = Math.Max(more[to], gain);
            }
        review.Heavy = Worth(fewer); review.Light = Worth(more);
        return review;
    }

    // The cost groups worth naming, cheapest first: those that gain at least half as much as the best one, at most MostNamed.
    private static int[] Worth(double[] gains) => Enumerable.Range(0, gains.Length).Where(group => gains[group] > SwapPoints && gains[group] >= gains.Max() / 2)
        .OrderByDescending(group => gains[group]).Take(MostNamed).OrderBy(group => group).ToArray();

    // What the drafted cards do for each other, in points. Every pair is seen from both sides, hence the half.
    private double Together(DeckState deck)
    {
        double points = 0;
        for (int i = 0; i < ids.Length; i++) points += deck.Above[i] / (double)unit * (Total(i, deck) - strength[i] / 1000.0) / 2;
        return points;
    }

    // How well the costs go together, 0..1: the share of average drafted decks that end with a worse curve, when the picks to come are
    // average ones.
    public double? Curve(IReadOnlyCollection<string> drafted)
    {
        if (curve < 0 || curveSpread == null || drafted.Count > curveSpread.Length) return null;
        if (drafted.Count == 0) return .5;
        var deck = Deck(drafted);
        double points = 0;
        for (int g = 0; g < tables[curve].Groups; g++) points += deck.GroupAbove[curve][g] / (double)unit * deck.Effect[curve][g] * scale / 2;
        var spread = curveSpread[drafted.Count - 1];
        // Average picks are still to come: what is known now carries over to the full deck in proportion to the cards drafted.
        return Place(points * seen / DeckSize, spread, drafted.Count / (double)DeckSize);
    }

    // The share of others with fewer points. spread: their mean and spread, in thousandths. The normal distribution, within one percent.
    private static double Place(double points, int[] spread, double weight = 1) =>
        1 / (1 + Math.Exp(-1.7 * weight * (points * 1000 - spread[0]) / Math.Max(1, spread[1])));

    private DeckState Deck(IEnumerable<string> drafted)
    {
        var deck = new DeckState { Count = new int[ids.Length], Above = new long[ids.Length] };
        // A drafted card this file does not know counts as the average card: it adds nothing and moves nothing.
        foreach (string id in drafted.Where(Knows)) { deck.Count[at[id]]++; deck.Known++; }
        for (int i = 0; i < ids.Length; i++) deck.Above[i] = deck.Count[i] * unit - (long)deck.Known * share[i];
        deck.GroupAbove = new long[tables.Length][]; deck.GroupCount = new int[tables.Length][]; deck.Effect = new long[tables.Length][];
        for (int t = 0; t < tables.Length; t++)
        {
            var table = tables[t];
            var above = deck.GroupAbove[t] = new long[table.Groups];
            var count = deck.GroupCount[t] = new int[table.Groups];
            var effect = deck.Effect[t] = new long[table.Groups];
            for (int i = 0; i < ids.Length; i++) { above[table.Group[i]] += deck.Above[i]; count[table.Group[i]] += deck.Count[i]; }
            for (int g = 0; g < table.Groups; g++) for (int h = 0; h < table.Groups; h++) effect[g] += above[h] * table.Value[Table.Cell(g, h)];
        }
        return deck;
    }

    // The tables for rare properties and the measured pairs, as in Partners.
    private double Synergy(int card, DeckState deck)
    {
        long sum = 0;
        for (int t = 0; t < tables.Length; t++) if (tables[t].Shared) sum += deck.Effect[t][tables[t].Group[card]];
        foreach (var link in links[card]) sum += deck.Above[link.Card] * link.Value;
        return sum * scale;
    }

    private double Total(int card, DeckState deck)
    {
        long sum = deck.Above[card] * repeat[card];
        for (int t = 0; t < tables.Length; t++) sum += deck.Effect[t][tables[t].Group[card]];
        foreach (var link in links[card]) sum += deck.Above[link.Card] * link.Value;
        return strength[card] / 1000.0 + sum * scale;
    }

    // Share of the cards the draft can offer that score lower with this deck; an equal score counts half.
    private double Beats(double score, double[] pool)
    {
        long twice = 0;
        for (int i = 0; i < pool.Length; i++) twice += pool[i] < score ? 2L * odds[i] : pool[i] == score ? odds[i] : 0;
        return twice / (2.0 * oddsTotal);
    }

    private static int Required(JsonNode row, string key) => EmbeddedJson.Integer(row, key) ?? throw NotFound(key);
    private static string RequiredText(JsonNode row, string key) => EmbeddedJson.Text(row, key) ?? throw NotFound(key);
    private static JsonList RequiredList(JsonNode row, string key) => row.TryGetValue(key, out object value) ? EmbeddedJson.Array(value) : throw NotFound(key);
    private static InvalidDataException NotFound(string key) => new InvalidDataException("Draft values: missing " + key + ".");
    private static int Int(object value) => value is long number && number >= int.MinValue && number <= int.MaxValue
        ? (int)number : throw new InvalidDataException("Draft values: expected a whole number.");
    private static int[] Ints(object value) => EmbeddedJson.Array(value).Select(Int).ToArray();
}

// One offered card. The list is best first; cards without data come last and carry no score.
internal sealed class CardAdvice
{
    public string Id { get; internal set; }
    // Place in the offer.
    public int Slot { get; internal set; }
    // 1 = best; 0 = no data.
    public int Rank { get; internal set; }
    public bool Known { get; internal set; }
    // Points of win rate against the average offered card, and the part of it that comes from the deck so far.
    public double Score { get; internal set; }
    public double DeckEffect { get; internal set; }
    // 0..1: share of the cards the draft can offer that score lower, with this deck and without any deck.
    public double Beats { get; internal set; }
    public double BaseBeats { get; internal set; }
    // 1 = best fifth .. 5 = worst fifth; 0 = no data.
    public int Tier { get; internal set; }
    // Copies of this card already drafted, and the part of DeckEffect that comes from them.
    public int Copies { get; internal set; }
    public double CopiesEffect { get; internal set; }
    // The part of DeckEffect that comes from synergy. Below 0 with partners in the deck: an average deck has more of them.
    public double SynergyEffect { get; internal set; }
    // What the drafted cards do per cost, the largest effect first. Empty without a curve table.
    public IReadOnlyList<CostReason> Costs { get; internal set; } = Array.Empty<CostReason>();
}

// The drafted deck in parts, in points of win rate against the average drafted deck.
internal sealed class DeckReview
{
    // 0..1: share of other drafts of this class that were worse after as many picks. Null without cards or without the numbers for it.
    public double? Beats { get; internal set; }
    // The cards one by one, and what they do for each other (synergy, copies and curve).
    public double Strength { get; internal set; }
    public double Together { get; internal set; }
    public string Best { get; internal set; }
    public string Weakest { get; internal set; }
    // The swaps that help the curve most: a card fewer of a cost group in Heavy, one more of a group in Light. Empty: none worth naming. Heavy can be empty alone.
    public IReadOnlyList<int> Heavy { get; internal set; } = Array.Empty<int>();
    public IReadOnlyList<int> Light { get; internal set; } = Array.Empty<int>();
}

// What the drafted cards of one cost do to an offered card.
internal sealed class CostReason
{
    // Their cost and that of the offered card: 0 is 0 and 1 mana, 6 is 7 mana and more.
    public int Group { get; internal set; }
    public int Own { get; internal set; }
    // The part of DeckEffect that comes from these cards.
    public double Points { get; internal set; }
    // Drafted cards of this cost, and the same for the average draft at this point.
    public int Count { get; internal set; }
    public double Expected { get; internal set; }
}
