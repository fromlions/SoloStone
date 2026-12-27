using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

// The finished games: who sat where, who won, and both decks in the order in which the cards were drawn. About 70 bytes a game.
internal sealed class GameLog
{
    // Seen: the cards a player draws in a game of usual length. Only these count for the ratings.
    internal const int DeckSize = 30, Seen = 16;

    internal struct Game
    {
        internal int Id;
        internal byte Log;
        internal bool FirstWon;
        // Per seat.
        internal byte Class1, Class2, Player1, Player2;
        internal int Class(int seat) => seat == 0 ? Class1 : Class2;
        internal int Player(int seat) => seat == 0 ? Player1 : Player2;
        // Games 2k and 2k+1 can share a deck, so they stay together. For the test on games a part was not measured on.
        internal int Half => Id / 2 % 2;
    }

    private readonly List<short> cards = new List<short>();
    private readonly List<Game> games = new List<Game>();
    private readonly List<string> players = new List<string>();
    private readonly List<bool> renamed = new List<bool>();

    internal int Count => games.Count;
    internal int Logs => renamed.Count;
    internal IReadOnlyList<string> Players => players;
    internal Game this[int game] => games[game];
    internal ReadOnlySpan<short> Deck(int game, int seat) => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(cards).Slice((game * 2 + seat) * DeckSize, DeckSize);

    // A row, separated by tabs: game, result for seat 1 (1, 0 or -1), turns, both classes, both sets of lottery cards, both decks as card numbers, the cards each side played,
    // and the player of each seat. source: a file, or PLAYER=FILE for an older log that does not name one of the present players. Draws and rows cut short are left out.
    internal void Read(string source, IReadOnlyList<string> classes, int cardCount, int every)
    {
        int split = source.IndexOf('=');
        string player = split < 0 ? null : source.Substring(0, split);
        int left = 0, before = Count;
        var fields = new Range[16];
        Span<short> decks = stackalloc short[2 * DeckSize];
        foreach (string line in File.ReadLines(source.Substring(split + 1)))
        {
            if (line.StartsWith(LogHeader.Mark)) continue;
            var row = line.AsSpan();
            int found = row.Split(fields, '\t');
            if (found < (player == null ? 13 : 9) || row[fields[1]].SequenceEqual("0")
                || !ReadDeck(row[fields[7]], decks.Slice(0, DeckSize), cardCount) || !ReadDeck(row[fields[8]], decks.Slice(DeckSize), cardCount))
            {
                left++;
                continue;
            }
            var game = new Game { Id = int.Parse(row[fields[0]]), Log = (byte)renamed.Count, FirstWon = row[fields[1]].SequenceEqual("1") };
            if (game.Id / 8 % every != 0) continue;
            game.Class1 = Index(classes, row[fields[3]]); game.Class2 = Index(classes, row[fields[4]]);
            game.Player1 = Player(player ?? row[fields[11]]); game.Player2 = Player(player ?? row[fields[12]]);
            games.Add(game);
            foreach (short card in decks) cards.Add(card);
        }
        if (Count == before) throw new ArgumentException("No usable game in " + source + ": a row needs both decks and, without PLAYER=, both players.");
        renamed.Add(player != null);
        Console.WriteLine($"{source}: {Count - before} games, {left} rows left out (draws, cut rows)");
    }

    private static bool ReadDeck(ReadOnlySpan<char> text, Span<short> deck, int cardCount)
    {
        int found = 0;
        foreach (var part in text.Split(','))
        {
            if (found == DeckSize || !short.TryParse(text[part], out short card) || card < 0 || card >= cardCount) return false;
            deck[found++] = card;
        }
        return found == DeckSize;
    }

    private static byte Index(IReadOnlyList<string> classes, ReadOnlySpan<char> name)
    {
        for (int i = 0; i < classes.Count; i++) if (name.SequenceEqual(classes[i])) return (byte)i;
        throw new InvalidDataException("Unknown class in a log: " + name.ToString());
    }

    private byte Player(ReadOnlySpan<char> name)
    {
        for (int i = 0; i < players.Count; i++) if (name.SequenceEqual(players[i])) return (byte)i;
        players.Add(name.ToString());
        return checked((byte)(players.Count - 1));
    }

    // Of 100,000 games against the other classes: what each class won. Every player is as often on either side, so the players need no correction.
    // Only the logs that name their players count, because the older bots of the others played some classes worse.
    internal int[] ClassWins(int classCount)
    {
        long[] won = new long[classCount], played = new long[classCount];
        foreach (var game in games.Where(game => !renamed[game.Log] && game.Class1 != game.Class2))
        {
            played[game.Class1]++; played[game.Class2]++;
            won[game.FirstWon ? game.Class1 : game.Class2]++;
        }
        return won.Select((wins, i) => played[i] == 0 ? 0 : (int)Math.Round(100000.0 * wins / played[i])).ToArray();
    }
}
