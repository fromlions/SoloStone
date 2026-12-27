using System;
using System.Collections.Generic;
using System.Linq;
using SabberStoneCore.Enums;

// What the draft offers, from the rules of the game mode.
internal sealed class DraftOdds
{
    internal readonly (Rarity Rarity, double Chance)[] Rarities;
    // How many times as often a class card is offered as a neutral one.
    internal readonly int ClassWeight;
    internal const int Offer = 3;

    internal DraftOdds(string arenaRules)
    {
        var mode = EmbeddedJson.Object(EmbeddedJson.Object(EmbeddedJson.Parse(arenaRules))[RatingPool.Mode]);
        ClassWeight = EmbeddedJson.Integer(mode, "classWeight").Value;
        var rows = EmbeddedJson.Array(mode["rarities"]).Select(EmbeddedJson.Object)
            .Select(row => (Enum.Parse<Rarity>(EmbeddedJson.Text(row, "rarity")), (double)EmbeddedJson.Integer(row, "weight").Value)).ToArray();
        Rarities = rows.Select(row => (row.Item1, row.Item2 / rows.Sum(x => x.Item2))).ToArray();
    }
}

// Drafts by a player who follows the ratings. Which cards such decks hold decides what a card is worth beside its average partners, and that decides again which cards are taken.
internal sealed class DraftModel
{
    private const int Seed = 1, Drafts = 10000, Rounds = 5;
    // Per card of the pool: value against the average offered card, share of the drafted cards, share of the offers.
    internal readonly double[] Strength, Share, Offered;
    // A few drafted decks with their rating.
    internal readonly List<(string[] Deck, double Rating)> Samples = new List<(string[], double)>();
    private readonly CardText[] pool;
    private readonly DraftOdds odds;
    private readonly double[][] together;
    private readonly int[][] choices;
    private readonly double beside;

    // value: of a card with no partners; together: what two cards do for each other when both are among the first; beside: how often that is.
    internal DraftModel(CardText[] pool, DraftOdds odds, double[] value, double[,] together, double beside)
    {
        this.pool = pool; this.odds = odds; this.beside = beside;
        int n = pool.Length;
        this.together = Enumerable.Range(0, n).Select(a => Enumerable.Range(0, n).Select(b => together[a, b]).ToArray()).ToArray();
        // A class card is in the list as often as its weight says.
        choices = odds.Rarities.Select(rarity => Enumerable.Range(0, n).Where(i => pool[i].Rarity == rarity.Rarity)
            .SelectMany(i => Enumerable.Repeat(i, pool[i].Class == CardClass.NEUTRAL ? 1 : odds.ClassWeight)).ToArray()).ToArray();
        Offered = new double[n];
        for (int r = 0; r < choices.Length; r++) foreach (int card in choices[r]) Offered[card] += odds.Rarities[r].Chance / choices[r].Length;
        Share = Offered;
        for (int round = 0; round < Rounds; round++) Share = Follow(value);
        var partners = Partners();
        Strength = value.Select((x, i) => x + (GameLog.Seen - 1) * partners[i]).ToArray();
        double average = Strength.Select((x, i) => x * Offered[i]).Sum();
        for (int i = 0; i < n; i++) Strength[i] -= average;
    }

    // What the average drafted card does for each card.
    private double[] Partners() => together.Select(row => SymmetricSolver.Dot(row, Share)).ToArray();

    private void Draw(Random random, Span<int> offer)
    {
        double roll = random.NextDouble();
        int r = 0;
        while (r < choices.Length - 1 && roll >= odds.Rarities[r].Chance) roll -= odds.Rarities[r++].Chance;
        for (int i = 0; i < offer.Length;)
        {
            int card = choices[r][random.Next(choices[r].Length)];
            if (!offer.Slice(0, i).Contains(card)) offer[i++] = card;
        }
    }

    // Always the card that is best with the deck so far, while the picks to come count as average ones.
    private double[] Follow(double[] value)
    {
        var random = new Random(Seed);
        var partners = Partners();
        var taken = new double[pool.Length];
        Span<int> offer = stackalloc int[DraftOdds.Offer];
        for (int draft = 0; draft < Drafts; draft++)
        {
            var deck = new double[pool.Length];
            for (int pick = 0; pick < GameLog.DeckSize; pick++)
            {
                Draw(random, offer);
                int best = -1;
                double most = double.MinValue;
                foreach (int card in offer)
                {
                    double score = value[card] + beside * (SymmetricSolver.Dot(together[card], deck) + (GameLog.DeckSize - 1 - pick) * partners[card]);
                    if (score > most) (best, most) = (card, score);
                }
                deck[best]++; taken[best]++;
            }
        }
        return taken.Select(x => x / Drafts / GameLog.DeckSize).ToArray();
    }

    // Mean and spread of the deck rating after each pick, over drafts by players of every level: from one who takes the best card a third of the time to one who always does.
    // The rating is that of DraftValues.Review: the cards one by one, and every pair of them, against the average drafted deck.
    internal (double Mean, double Spread)[] DeckSpread(int drafts, double seen)
    {
        const double Lowest = .3;
        var random = new Random(Seed);
        var partners = Partners();
        double usualStrength = SymmetricSolver.Dot(Strength, Share), usualPair = SymmetricSolver.Dot(partners, Share);
        var sum = new double[GameLog.DeckSize]; var squares = new double[GameLog.DeckSize];
        Span<int> offer = stackalloc int[DraftOdds.Offer];
        for (int draft = 0; draft < drafts; draft++)
        {
            double level = Lowest + (1 - Lowest) * random.NextDouble(), rating = 0;
            var deck = new List<int>();
            for (int pick = 0; pick < GameLog.DeckSize; pick++)
            {
                Draw(random, offer);
                int card = offer[random.Next(offer.Length)];
                if (random.NextDouble() < level) foreach (int other in offer) if (Strength[other] > Strength[card]) card = other;
                rating += Strength[card] - usualStrength;
                foreach (int other in deck) rating += beside * (together[card][other] - partners[card] - partners[other] + usualPair);
                deck.Add(card);
                sum[pick] += rating * seen; squares[pick] += rating * rating * seen * seen;
            }
            if (draft < 5) Samples.Add((deck.Select(card => pool[card].Id).ToArray(), rating * seen));
        }
        return sum.Select((x, i) => (x / drafts, Math.Sqrt(Math.Max(0, squares[i] / drafts - x / drafts * (x / drafts))))).ToArray();
    }
}
