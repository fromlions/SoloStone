using System;
using System.Collections.Generic;
using System.Linq;

// The parts of the model. A win is explained by the sum of all of them for seat 1 minus the same sum for seat 2.
internal enum Part
{
    Seat,          // per log: what the first turn is worth
    Class, Player, // per class, per bot
    Card,          // per card: what a copy among the first cards of the deck adds
    CardByClass,   // per class and neutral card: how much more or less it is worth there
    CardByPlayer,  // per bot and card: the same; taken out, because the ratings are for a player the model has not seen
    Curve,         // per pair of cost groups: what two cards of these costs do for each other
    CurveByClass,  // the same per class, on top
    Kind,          // per pair of minion, spell and weapon
    SecondCopy,    // per group of cards: another copy of the same card
    OwnCopy,       // per card, on top
    Link,          // per property that one card's text asks for and the other has
}

// Which column of the equations stands for what, and the numbers of one game in those columns.
internal sealed class RatingColumns
{
    // Columns of one kind whose true sizes are taken to spread around zero; how far is measured (see RatingFit).
    internal sealed class Shrunk { internal string Name; internal Part Part; internal int From, Count; internal double Start; }

    internal readonly CardText[] Cards;
    internal readonly CardText.Link[] Links;
    internal readonly int Classes, Players, Count;
    internal readonly List<Shrunk> Groups = new List<Shrunk>();
    internal readonly Part[] PartOf;
    private readonly int[] start = new int[Enum.GetValues<Part>().Length];
    private readonly int[] neutral, ownCopy, linkMask;
    private readonly int neutrals;

    // The last column, after all others: the result, +0.5 for a win of seat 1 and -0.5 for a loss.
    internal int Result => Count;

    internal RatingColumns(CardText[] cards, int classes, GameLog log)
    {
        Cards = cards; Classes = classes; Players = log.Players.Count;
        Links = CardText.Links(cards);
        if (Links.Length > 31) throw new InvalidOperationException("Too many link tables for one mask.");
        neutral = Number(card => card.Class == SabberStoneCore.Enums.CardClass.NEUTRAL, out neutrals);
        var parts = new List<Part>();
        void Add(Part part, int count) { start[(int)part] = parts.Count; parts.AddRange(Enumerable.Repeat(part, count)); }
        void Shrink(string name, Part part, int from, int count, double points) =>
            Groups.Add(new Shrunk { Name = name, Part = part, From = start[(int)part] + from, Count = count, Start = points * points / 10000 });
        Add(Part.Seat, log.Logs); Add(Part.Class, classes); Add(Part.Player, Players); Add(Part.Card, cards.Length);
        Add(Part.CardByClass, classes * neutrals); Shrink("cards per class", Part.CardByClass, 0, classes * neutrals, .7);
        Add(Part.CardByPlayer, Players * cards.Length); Shrink("cards per player", Part.CardByPlayer, 0, Players * cards.Length, .8);
        ownCopy = new int[cards.Length]; linkMask = new int[cards.Length * cards.Length];
        AddPairs();
        PartOf = parts.ToArray(); Count = parts.Count;

        void AddPairs()
        {
            int curve = Pairs(CardText.CostGroups), kinds = Pairs(CardText.KindGroups);
            Add(Part.Curve, curve); Shrink("curve", Part.Curve, 0, curve, .3);
            Add(Part.CurveByClass, classes * curve); Shrink("curve per class", Part.CurveByClass, 0, classes * curve, .15);
            Add(Part.Kind, kinds); Shrink("kinds", Part.Kind, 0, kinds, .3);
            Add(Part.SecondCopy, CardText.CopyGroups); Shrink("second copy", Part.SecondCopy, 0, CardText.CopyGroups, .7);
            // One spread per kind of card, so the columns are sorted by kind.
            var byKind = Enumerable.Range(0, cards.Length).OrderBy(card => cards[card].Kind).ToArray();
            for (int i = 0; i < byKind.Length; i++) ownCopy[byKind[i]] = i;
            Add(Part.OwnCopy, cards.Length);
            for (int kind = 0, from = 0; kind < CardText.KindGroups; kind++)
            {
                int count = cards.Count(card => card.Kind == kind);
                Shrink("own second copy, " + new[] { "minions", "spells", "weapons" }[kind], Part.OwnCopy, from, count, .5);
                from += count;
            }
            // First the mean of all rewards, then how far each table is from it (for a harm: from zero).
            Add(Part.Link, 1 + Links.Length); Shrink("links", Part.Link, 1, Links.Length, .7);
            for (int a = 0; a < cards.Length; a++)
                for (int b = 0; b < cards.Length; b++)
                    for (int k = 0; k < Links.Length; k++) if (CardText.Link.Joined(Links[k].Group[a], Links[k].Group[b])) linkMask[a * cards.Length + b] |= 1 << k;
        }
    }

    private int[] Number(Func<CardText, bool> counts, out int total)
    {
        int next = 0;
        var numbers = Cards.Select(card => counts(card) ? next++ : -1).ToArray();
        total = next;
        return numbers;
    }

    internal static int Pairs(int groups) => groups * (groups + 1) / 2;
    // The place of a pair of groups in a table written as its lower triangle, row by row: the order of the data files.
    internal static int Cell(int a, int b) => a >= b ? a * (a + 1) / 2 + b : b * (b + 1) / 2 + a;

    internal int Class(int c) => start[(int)Part.Class] + c;
    internal int Card(int card) => start[(int)Part.Card] + card;
    // -1 for a card of one class.
    internal int CardByClass(int c, int card) => neutral[card] < 0 ? -1 : start[(int)Part.CardByClass] + c * neutrals + neutral[card];
    internal int CardByPlayer(int player, int card) => start[(int)Part.CardByPlayer] + player * Cards.Length + card;
    internal int Curve(int cell) => start[(int)Part.Curve] + cell;
    internal int CurveByClass(int c, int cell) => start[(int)Part.CurveByClass] + c * Pairs(CardText.CostGroups) + cell;
    internal int Kind(int cell) => start[(int)Part.Kind] + cell;
    internal int SecondCopy(int card) => start[(int)Part.SecondCopy] + Cards[card].CopyGroup;
    internal int OwnCopy(int card) => start[(int)Part.OwnCopy] + ownCopy[card];
    internal int LinkMean => start[(int)Part.Link];
    internal int Link(int table) => start[(int)Part.Link] + 1 + table;

    // The columns that together say what card a and card b do for each other in a deck of this class.
    internal IEnumerable<int> Pair(int c, int a, int b)
    {
        int cost = Cell(Cards[a].CostGroup, Cards[b].CostGroup);
        yield return Curve(cost); yield return CurveByClass(c, cost); yield return Kind(Cell(Cards[a].Kind, Cards[b].Kind));
        if (a == b) { yield return SecondCopy(a); yield return OwnCopy(a); }
        for (int k = 0, mask = linkMask[a * Cards.Length + b]; mask != 0; k++, mask >>= 1)
            if ((mask & 1) != 0) { yield return Link(k); if (Links[k].Reward) yield return LinkMean; }
    }

    // One game as the few columns that are not zero, in rising order; the caller keeps one Row per thread.
    // Every number is a whole number of 1024ths, so sums of their products are exact and do not depend on the order of adding.
    internal sealed class Row
    {
        // More than all cards and pairs of cards of two decks can touch.
        private const int MostVisits = 1 << 15;
        internal readonly int[] Column;
        internal readonly double[] Value;
        internal int Length;
        internal readonly double[] Dense;
        internal Row(int columns) { Dense = new double[columns]; Column = new int[MostVisits]; Value = new double[MostVisits]; }
        internal void Add(int column, double value)
        {
            if (Dense[column] == 0) Column[Length++] = column;
            Dense[column] += value;
        }
        // The result is always the last entry of a finished row.
        internal double Result => Value[Length - 1];
        // What a model says about this game.
        internal double Times(double[] effect)
        {
            double sum = 0;
            for (int i = 0; i < Length - 1; i++) sum += Value[i] * effect[Column[i]];
            return sum;
        }
    }

    internal Row NewRow() => new Row(Count + 1);

    internal void Fill(GameLog log, int number, Row row)
    {
        var game = log[number];
        row.Length = 0;
        row.Add(start[(int)Part.Seat] + game.Log, 1);
        Span<int> costs = stackalloc int[GameLog.DeckSize], kinds = stackalloc int[GameLog.DeckSize];
        for (int seat = 0; seat < 2; seat++)
        {
            int c = game.Class(seat), player = game.Player(seat), sign = seat == 0 ? 1 : -1;
            var deck = log.Deck(number, seat);
            row.Add(Class(c), sign); row.Add(start[(int)Part.Player] + player, sign);
            for (int i = 0; i < GameLog.Seen; i++)
            {
                int card = deck[i];
                costs[i] = Cards[card].CostGroup; kinds[i] = Cards[card].Kind;
                row.Add(Card(card), sign); row.Add(CardByPlayer(player, card), sign);
                if (neutral[card] >= 0) row.Add(CardByClass(c, card), sign);
                for (int j = 0; j < i; j++)
                {
                    int cell = Cell(costs[i], costs[j]), other = deck[j];
                    row.Add(Curve(cell), sign); row.Add(CurveByClass(c, cell), sign); row.Add(Kind(Cell(kinds[i], kinds[j])), sign);
                    if (card == other) { row.Add(SecondCopy(card), sign); row.Add(OwnCopy(card), sign); }
                    for (int k = 0, mask = linkMask[card * Cards.Length + other]; mask != 0; k++, mask >>= 1)
                        if ((mask & 1) != 0) { row.Add(Link(k), sign); if (Links[k].Reward) row.Add(LinkMean, sign); }
                }
            }
        }
        row.Add(Result, game.FirstWon ? .5 : -.5);
        Pack(row);
    }

    // A column can be touched twice when it passed through zero, so only the first visit counts.
    private static void Pack(Row row)
    {
        Array.Sort(row.Column, 0, row.Length);
        int kept = 0;
        for (int i = 0; i < row.Length; i++)
        {
            int column = row.Column[i];
            double value = row.Dense[column];
            if (value == 0) continue;
            row.Dense[column] = 0; row.Column[kept] = column; row.Value[kept++] = value;
        }
        row.Length = kept;
    }
}
