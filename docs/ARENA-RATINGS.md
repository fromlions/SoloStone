# Making Arena draft ratings

Ratings for an Arena draft say what a card adds to the chance to win, and how well it fits the cards drafted so far.
`sim/ArenaRatings` is the program that makes them: one file per class, for `data/arena/draft-values/`. It lets
bots play complete Arena games with drafted decks on the engine in this repository and works out from the results what every
card was worth. Nobody types in a value for a card or a pair of cards.

This page is for a contributor who wants to make ratings for a pool. For now the only pool is Classic.

## Before you start

You need the .NET SDK that `global.json` names, and the Classic card file made from your own client. The card file is the same
one the Classic tests use ([TESTING.md](TESTING.md#testing-classic-card-rules-and-replaying-a-classic-match)): with Python and UnityPy
installed, and `$client` set to your installed SoloStone client directory, this PowerShell line makes it and keeps its path.

```powershell
$cards = (Resolve-Path (python tools/classic_match_cache.py $client private/cache)).Path
```

The card file, the logs and the output belong in `private/`, which git ignores. Never commit the card file.

## Two commands

```powershell
dotnet build sim/ArenaRatings/ArenaRatings.csproj -c Release --artifacts-path private/build
$program = "private/build/bin/ArenaRatings/release/ArenaRatings.dll"

dotnet $program games --classic $cards --out private/ratings/games.tsv --count 100000 --threads 6
dotnet $program model --classic $cards --out private/ratings/new private/ratings/games.tsv
```

**`games`** plays the games and adds one row per game to the log. Stop it whenever you like: the same command goes on where the
log ends. A game depends only on the seed and its number, so the number of threads changes nothing. The first line of the log
says what the games were played with: seed, lists, card file and build of the program. If one of these is different, the
command stops with a message and leaves the log alone. Then write to a new file; `model` reads several logs at once. Give a new
log other game numbers (`--first 100000`), or the same games count twice.

| Option | What it does |
|---|---|
| `--first N`, `--count N` | The numbers of the games: from `N` (0), and how many (100,000) |
| `--seed N` | Another set of games |
| `--threads N` | All processors but two if left out |
| `--check N` | Decides one in `N` moves a second time without the shortcuts, and stops if the move differs (200) |
| `--lists FOLDER` | Drafts with the values of an earlier run instead of random picks. The folder holds `pick_CLASS.tsv` and `open_CLASS.tsv` for each class, rows of card name, tab, value. In an opening hand, cards with a value of 0 or less in the second list are thrown back. You have to make these files yourself. They are not needed: in an earlier experiment, values from random and from drafted decks correlated 0.99 |

**`model`** writes the nine data files, `values.tsv` (value and error of every card per class) and `report.txt`. Before a file is
written, the code that shows the ratings in the game (`plugin/arena/DraftValues.cs`), if it is there, has to read it and rate whole decks
the same.

### Time and memory

Measured on one desktop computer with 6 threads and .NET's memory limit set to 1.8 GB (`$env:DOTNET_GCHeapHardLimit = "0x70000000"`):

| Step | Time | Memory |
|---|---|---|
| `games` | About 4 games a second, so 100,000 games take about 7 hours | 1.2 GB |
| `model`, 100,000 games | 19 seconds | 1.4 GB |

Without a limit .NET takes more memory if there is more. Fewer than about 20,000 games give no ratings: `model` then says that
there are too few games and writes nothing.

## How the numbers are made

1. **Decks.** Both players get a random class and 30 cards by the offer odds of the draft. Eight of the first sixteen cards are drawn by
   lottery from everything the class can be offered, because rare cards would hardly be seen otherwise.
2. **Players.** Three kinds of bot, chosen at random per seat: a strong one (three in five) and two simpler ones. A value has to hold for more
   than one way of playing. They see only what a player may see (`plugin/FairBotState.cs`) and judge positions with the evaluation of
   the opponents in the game (`plugin/Npc/DeckPlanEvaluator.cs`).
3. **Model.** One regression explains who won from the first sixteen cards of both decks. Its parts are the value of each card, how much that
   differs per class, the mana curve, minions against spells and weapons, second copies, and cards whose text asks for something the
   other card has. No card is named in the code: such groups follow from type, cost and text (`CardText.cs`).
4. **Test.** Each half of the games is used to test what was measured on the other half. A part that does not hold there is left out.
   `report.txt` says for every part whether it passed.
5. **Draft.** Simulated drafts by a player who follows the new values give the average drafted deck. Ratings are relative to it.

## Is the new list better?

A test on held-out games shows that the numbers are not chance. It does not show that a player who follows them wins more. To judge
that, let a strong pilot draft with the new and with the old list, from the same offers, and play both decks against the bot that
ships with the game, with the same seeds and from both seats. Write down before the first game how many games you will play and
which result counts as better or not worse. The program that does this is **not in the repository**.

The published ratings were made with the bots as they were before pull request #795, which improved the bot. They also come from more
than one log and from earlier versions of the players, and they lean towards the strongest player, while `model` gives values for the
average of the three. So a run of this program does not give the same numbers.

## What another pool needs

- `RatingPool.cs`: its cards, classes, offer odds, game settings and a few plain cards to measure with. The name of the mode there also
  names the section of `data/arena/arena-rules-v1.json` and the data files.
- `QuietEnd.cs` and `QuietHits.cs`: shortcuts that work out the end of a turn and the last attacks without the engine. They repeat engine
  rules, as far as Classic cards need them, and leave everything else to the engine. Run `--check 1` on the new pool before you trust them.
- `CardText.cs`: its patterns know the wording of 2014. New keywords and tribes need new ones.
- `DeckPlanEvaluator.Ratings.cs`: four prices in `ForRatings` were tuned on Classic decks. Start another pool at 1.
- Drafts that are more than thirty single picks, such as the groups of three cards around a Legendary, are not supported.
- Only the Classic draft shows ratings in the game.

## Limits

- The players are bots, not people. A card that needs long planning is rated as well as the bot plays it.
- A list from one bot carries the habits of that bot. Compare lists only with the test above.
- The first sixteen cards of a deck stand for the cards seen in a game of usual length.

## After a change to the engine or the bot

The program compiles the engine and the bot as they are, and it also reaches some of their private members. Run this after every
change to either, and after changing the shortcuts. It takes under a minute:

```powershell
dotnet $program games --classic $cards --out private/ratings/check.tsv --count 40 --check 1
```

It should end with `failed 0, moves without a search 0`. A move that differs without the shortcuts stops the run with the game, the
seed and the turn. A private member that no longer fits is named before the first game. The CI suite `arena-ratings` does the same
with four games on made-up Classic definitions ([TESTING.md](TESTING.md)).
