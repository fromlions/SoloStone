using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using SabberStoneCore.Enums;
using SabberStoneCore.Model;
using SabberStoneCore.Tasks.PlayerTasks;

// Plays games between drafted decks and writes one row for each. A game depends on the seed and its number only, not on the threads or on where a run was stopped.
// Columns: number, result for seat 1 (1, 0, -1), turns, both classes, both lotteries, both decks in draw order, the cards both played as card:turn, both players.
// The first line says what the games were played with (LogHeader). cards.tsv beside the log explains the card numbers.
internal sealed class RatingGames
{
    internal sealed class Settings
    {
        internal int Seed = 180000000, First, Count = 100000, Threads = Math.Max(1, Environment.ProcessorCount - 2);
        internal int CheckEvery = 200; // one in so many decisions is also made without the shortcuts (SpeedCheck); 0 for none
        internal string Classic, Output, Lists; // Lists: folder with card values of an earlier run (pick_CLASS.tsv, open_CLASS.tsv), or null for the first run
    }

    private const int DeckSize = 30, LastTurn = 90, LastMove = 40;
    // Rare cards would hardly be seen in random drafts: every deck gets eight cards by lottery among the first sixteen it draws.
    private const int LotteryCards = 8, LotterySpots = 16;
    // Card values must hold for more than one way of playing.
    private static readonly (string Name, Func<NpcDeckEntry, RatingPilot> Make)[] players = {
        ("strong", d => new StrongPilot(d)), ("strong", d => new StrongPilot(d)), ("strong", d => new StrongPilot(d)), ("plain", d => new RatingPilot()), ("simple", d => new SimplePilot()) };

    private sealed class Seat
    {
        internal CardClass Class; internal int[] Lottery; internal List<Card> Deck; internal string Player;
        internal RatingPilot Pilot; internal DeckStyle Style; internal int Decisions;
        internal readonly DriverOptions Driver = BotDriver.ForBoss();
        internal readonly List<string> Played = new List<string>();
    }

    private readonly Settings settings;
    private readonly Dictionary<CardClass, int[][]> offers = RatingPool.Classes.ToDictionary(c => c, RatingPool.Offers);
    // A class card can only be measured by its class, a neutral card by all of them.
    private readonly Dictionary<CardClass, int[]> lottery = RatingPool.Classes.ToDictionary(c => c, c => RatingPool.Copies(c, 3));
    private readonly Dictionary<CardClass, double[]> pickValues;
    private readonly Dictionary<CardClass, HashSet<string>> notKept;
    private readonly object gate = new object();
    private readonly Dictionary<string, int> failures = new Dictionary<string, int>(), fallbacks = new Dictionary<string, int>();
    private int next, played, moves, checks;
    private volatile SpeedCheck.Failure stop;

    internal RatingGames(Settings settings)
    {
        PrivateMembers.Check();
        this.settings = settings; next = settings.First - 1;
        if (settings.Lists == null) return;
        pickValues = RatingPool.Classes.ToDictionary(c => c, c => {
            var values = Values("pick", c);
            return RatingPool.Cards.Select(card => values.TryGetValue(card.Name, out double v) ? v : double.NaN).ToArray();
        });
        notKept = RatingPool.Classes.ToDictionary(c => c, c => Values("open", c).Where(p => p.Value <= 0).Select(p => p.Key).ToHashSet());
    }
    private Dictionary<string, double> Values(string list, CardClass c) => File.ReadAllLines(Path.Combine(settings.Lists, list + "_" + c + ".tsv")).Select(l => l.Split('\t'))
        .ToDictionary(f => f[0], f => double.Parse(f[1], CultureInfo.InvariantCulture));

    // Games that are already in the log are not played again. Returns the number of games that failed.
    internal int Run()
    {
        var clock = Stopwatch.StartNew();
        string header = LogHeader.For(settings.Seed, settings.Lists, settings.Classic);
        var done = Finished(settings.Output, header, out bool started);
        string folder = Path.GetDirectoryName(Path.GetFullPath(settings.Output));
        Directory.CreateDirectory(folder);
        File.WriteAllLines(Path.Combine(folder, "cards.tsv"),
            RatingPool.Cards.Select((c, i) => $"{i}\t{c.Name}\t{c.Cost}\t{c.Class}\t{c.Rarity}\t{c.Type}\t{c.ATK}\t{c.Health}"));
        using (var log = new StreamWriter(settings.Output, true) { AutoFlush = true, NewLine = "\n" })
        {
            if (!started) log.WriteLine(header);
            var threads = Enumerable.Range(0, settings.Threads).Select(_ => new Thread(() => Work(done, log)) { Priority = ThreadPriority.BelowNormal }).ToArray();
            foreach (var thread in threads) thread.Start();
            foreach (var thread in threads) thread.Join();
        }
        if (stop != null) throw stop;
        double seconds = clock.Elapsed.TotalSeconds;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{played} games in {seconds:0}s, {played / seconds:0.00} per second; "
            + $"failed {failures.Values.Sum()}, moves without a search {fallbacks.Values.Sum()} of {moves}, decided twice {checks}"));
        foreach (var reason in failures.Concat(fallbacks).OrderByDescending(p => p.Value)) Console.WriteLine($"  {reason.Value}x {reason.Key}");
        return failures.Values.Sum();
    }
    // The numbers in the log. A row that was cut off when a run was stopped is removed, but only from a log that may be continued.
    private static HashSet<int> Finished(string path, string header, out bool started)
    {
        string text = File.Exists(path) ? File.ReadAllText(path) : ""; int end = text.LastIndexOf('\n') + 1;
        var rows = text.Substring(0, end).Split('\n', StringSplitOptions.RemoveEmptyEntries); started = rows.Length > 0;
        // A file with one unfinished line can be a header cut off, or a file of somebody else.
        if (text.Length > 0 && !header.StartsWith(text, StringComparison.Ordinal)) LogHeader.Require(path, started ? rows[0] : text, header);
        if (end < text.Length) File.WriteAllText(path, text.Substring(0, end));
        return rows.Skip(1).Select(row => int.Parse(row.Substring(0, row.IndexOf('\t')), CultureInfo.InvariantCulture)).ToHashSet();
    }
    private void Work(HashSet<int> done, StreamWriter log)
    {
        RatingPool.PrepareThread();
        int number;
        while (stop == null && (number = Interlocked.Increment(ref next)) < settings.First + settings.Count)
        {
            if (done.Contains(number)) continue;
            try { string row = Play(number); lock (gate) if (stop == null) { played++; log.WriteLine(row); } }
            catch (SpeedCheck.Failure e) { stop = e; }
            catch (Exception e) when (!(e is OutOfMemoryException))
                { CountReason(failures, e.GetType().Name + ": " + e.Message); }
        }
    }
    private void CountReason(Dictionary<string, int> reasons, string reason)
    {
        reason = reason.Split('\n')[0].TrimEnd();
        lock (gate) reasons[reason] = reasons.GetValueOrDefault(reason) + 1;
    }

    private string Play(int number)
    {
        int seed = settings.Seed + number; var random = new Random(seed);
        var seats = new[] { new Seat(), new Seat() };
        foreach (var seat in seats) seat.Class = RatingPool.Classes[random.Next(RatingPool.Classes.Length)];
        foreach (var seat in seats) Draft(seat, random);
        for (int i = 0; i < 2; i++) Choose(seats[i], Hash(Hash((ulong)seed) + (ulong)i));
        // Neighbouring seeds give the engine related games, so they are spread out.
        var game = RatingPool.NewGame(seats.Select(s => s.Class).ToArray(), seats.Select(s => s.Deck).ToArray(), (int)(seed * 2654435761L % 2000000011L));
        game.StartGame(); KeepOrToss(game);
        while (game.State != State.COMPLETE && game.Turn < LastTurn) PlayTurn(game, seats[game.CurrentPlayer == game.Player1 ? 0 : 1], number);
        int result = game.Player1.PlayState == PlayState.WON ? 1 : game.Player2.PlayState == PlayState.WON ? -1 : 0;
        string Both(Func<Seat, string> column) => column(seats[0]) + "\t" + column(seats[1]);
        return string.Join("\t", number, result, game.Turn, Both(s => s.Class.ToString()), Both(s => string.Join(",", s.Lottery)),
            Both(s => string.Join(",", s.Deck.Select(c => RatingPool.Numbers[c.Name]))), Both(s => string.Join(",", s.Played)), Both(s => s.Player));
    }

    private void Draft(Seat seat, Random random)
    {
        var tickets = lottery[seat.Class]; var drawn = new HashSet<int>();
        while (drawn.Count < LotteryCards) drawn.Add(tickets[random.Next(tickets.Length)]);
        seat.Lottery = drawn.ToArray();
        var deck = new Card[DeckSize]; int ticket = 0;
        foreach (int spot in Enumerable.Range(0, LotterySpots).OrderBy(_ => random.Next()).Take(LotteryCards)) deck[spot] = RatingPool.Cards[seat.Lottery[ticket++]];
        for (int i = 0; i < DeckSize; i++) deck[i] ??= RatingPool.Cards[Pick(seat.Class, random)];
        seat.Deck = deck.ToList();
    }
    // The best of three offered cards of one rarity, or any card as long as there are no values.
    private int Pick(CardClass c, Random random)
    {
        int chance = random.Next(100), rarity = 0;
        while (chance >= RatingPool.RarityChance[rarity]) chance -= RatingPool.RarityChance[rarity++];
        var offer = offers[c][rarity];
        if (pickValues == null) return offer[random.Next(offer.Length)];
        var three = new HashSet<int>(); while (three.Count < 3) three.Add(offer[random.Next(offer.Length)]);
        return three.OrderByDescending(i => pickValues[c][i]).First();
    }
    private static void Choose(Seat seat, ulong draw)
    {
        var entry = RatingPool.Entry(seat.Class, seat.Deck); var player = players[(int)(draw % (ulong)players.Length)];
        seat.Player = player.Name; seat.Pilot = player.Make(entry); seat.Style = NpcDeckLibrary.StyleFor(entry.Tags.Archetype);
    }
    // SplitMix64: also neighbouring numbers give unrelated bits.
    private static ulong Hash(ulong x)
    {
        x += 0x9E3779B97F4A7C15UL; x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL; x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
        return x ^ (x >> 31);
    }

    // Cards of cost three or less stay in the opening hand, except those that lost more games than they won there.
    private void KeepOrToss(Game game)
    {
        foreach (var player in new[] { game.Player1, game.Player2 })
        {
            var tossed = notKept?[player.Hero.Card.Class];
            var keep = player.Choice.Choices.Where(id => game.IdEntityDic[id].Card is var card && card.Cost <= 3 && tossed?.Contains(card.Name) != true).ToList();
            if (!game.Process(ChooseTask.Mulligan(player, keep))) throw new InvalidOperationException("Opening hand rejected.");
        }
        if (game.Step == Step.BEGIN_MULLIGAN) game.MainBegin();
    }
    // Chosen by the game and the decision only, never by time or thread, so that a run can be repeated.
    private bool IsChecked(int seed, int turn, int decision) => settings.CheckEvery > 0 && Hash(Hash((ulong)seed) + (ulong)(1000 * turn + decision)) % (ulong)settings.CheckEvery == 0;
    private void PlayTurn(Game game, Seat seat, int number)
    {
        var me = game.CurrentPlayer; int turn = game.Turn, seed = settings.Seed + number;
        for (int i = 0; i < LastMove && game.State != State.COMPLETE && game.CurrentPlayer == me && game.Turn == turn; i++)
        {
            var check = IsChecked(seed, turn, i) ? new SpeedCheck(seat.Pilot) : null;
            var (task, trace) = BotDriver.Decide(game, me.PlayerId, seat.Style, check == null ? seat.Pilot.Decide : check.Decide, ref seat.Decisions, seat.Driver);
            if (check != null) { check.ThrowIfDifferent(number, seed, turn); Interlocked.Increment(ref checks); }
            Interlocked.Increment(ref moves);
            if (trace.FallbackReason != null) CountReason(fallbacks, trace.FallbackReason);
            if (task.PlayerTaskType == PlayerTaskType.PLAY_CARD && RatingPool.Numbers.TryGetValue(task.Source.Card.Name, out int card)) seat.Played.Add(card + ":" + turn);
            if (!game.Process(task)) throw new InvalidOperationException("Move rejected: " + task.PlayerTaskType);
        }
    }
}
