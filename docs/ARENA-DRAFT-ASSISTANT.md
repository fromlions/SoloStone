# Arena Draft Assistant: design (version 4)

Status: **design, nothing built yet.** Working document in our fork; it is left out of (or shortened for) any pull
request to the upstream repository. The maintainer has approved the attempt to build this feature.

First target: Classic Arena (`ArenaMode.Classic`, the `VAN_` pool). Built pool-agnostic, so another pool or a custom
draft works without new per-card work.

## Next steps (read this first)

For the next person or agent working on this branch.

### Where things stand

- This document (version 4) is the agreed design. **Nothing is built.** No code, tests or data files exist yet for
  the assistant.
- The contributor does not write .NET and relies on the agent for all code. Explain decisions in plain language and
  ask before changing direction.
- The maintainer approved the attempt to build the feature (via Discord). No upstream issue is needed.

### Fixed decisions: do not reopen without the contributor

1. **No card information anywhere in the repository**: no card ids, names or per-card numbers in code, data **or
   tests**. Tests use invented cards built from engine building blocks (section 21.2). Card profiles are generated
   locally on the player's machine and cached there (section 7).
2. **No game simulation at draft time.** Probes are single actions in fixed positions (section 7.6). Bot-game
   calibration is postponed (section 22).
3. **Detect, don't hardcode.** Interactions (combo, the Coin, hand-size costs, tribes, hero power) must come out of
   measurement and the deck model, never from rules about specific cards. If the contributor mentions a card
   interaction, it becomes an invented test card, never code.
4. **Offer odds are read from `DraftRules`**, never copied (section 13).
5. **No third-party ratings** (HearthArena, Arena Tracker and others) in the repository.
6. **Scoring is instant**: milliseconds per pick (section 12.3).
7. **Fork workflow**: commit per logical part on this branch; pull requests to the upstream repository are shaped at
   the end, and this long document is left out of them or shortened.
8. No ADR is wanted.

### Next step 1: pending review (wait for the contributor's go)

The contributor wants **two more independent reviews of the maths, arithmetic and card valuation** (sections 8-15)
before building. Both reviewers must be told that no card information may be stored anywhere, including tests.
Suggested split:

- valuation: the state value `Φ`, `body()`, the structure fit and adjustment factors with only documented starting
  weights (no calibration, no card data), the realistic play turn for own-state conditions, the opponent model,
  timing;
- decision arithmetic: `Ṽ` on the expected final deck, need terms on expected end-of-draft shortage, synergy
  saturation and cap, the baseline, supply, `played(t)` and the Coin, bands and close calls, with worked examples
  on invented cards.

Fold accepted findings into this document as version 5 and update section 28.

### Next step 2: environment (on a machine meant for building)

- The .NET SDK version pinned in `global.json` (currently 10.0.402, roll-forward disabled). It is **not** installed
  on the contributor's current Mac, and building was explicitly deferred on that machine.
- A Hearthstone client and the local Classic catalog (`tools/classic_match_cache.py`, `SOLOSTONE_CLASSIC_MATCH_CACHE`)
  for client-tier checks and the local probes.
- `python3 tests/run.py` must pass before any change (see `docs/TESTING.md`).

### Next step 3: build order (section 23)

1. Characterisation test pinning the current `Offers()` and `DraftBot` output (tests only), then the read-only
   candidates-and-weights accessor on `DraftRules` and `OfferModel` with exact odds. Offers must stay identical.
2. Probes and the local profile cache, reusing the pattern of `plugin/Npc/DeathMeasure.cs` without modifying the AI
   probes; coverage report.
3. Valuation, conditions, deck model and scorer, plus a text report command for sample drafts; check the invented-card
   sanity set (section 21.2).
4. Native UI on desktop, then think-first mode. First find the draft-screen hooks for the three offered cards; they
   are not verified (section 18).

Before every commit: the suites that cover the change and the release scan from `AGENTS.md`. Merge upstream `main`
regularly; upstream Duels work (pull request #703) touches `plugin/arena/DraftRules.cs`.

### Not in the repository

The research reports, the 2015 archived list extract and the review transcripts lived in a temporary folder and may be
gone. This document holds their conclusions (section 4, appendices and section 28).

Contents

1. What we are building
2. Constraints and decisions
3. Design principles
4. Options considered
5. Architecture overview
6. Existing code we build on
7. Measuring cards (local probing)
8. Conditions: own state versus deck contents
9. Valuation
10. Synergy
11. Deck state
12. Scoring a pick (the algorithm)
13. Offer odds and future supply
14. Curve, archetype and roles
15. Scores, bands and confidence
16. Teaching: concepts and reasons
17. Pick accuracy
18. User interface
19. Code layout and files
20. Performance
21. Tests and the sanity set
22. Calibration (later)
23. Milestones
24. Risks
25. Open points for the maintainer
26. Glossary
27. Appendices
28. Version history

---

## 1. What we are building

An in-game assistant for the Arena draft. When the three cards of a pick appear it shows:

- a **score** for each card with a short **reason** in fixed teaching concepts ("removal and a body; your combo is on
  about 80 percent of the time from turn 3"),
- the **deck so far**: rating, curve, archetype and what it still lacks,
- optionally, how the player's picks compare with the assistant's (pick accuracy).

The purpose is to **teach** what makes a good Arena deck. It must feel native and is off by default.

## 2. Constraints and decisions

Repository rules: no Blizzard files or client-extracted data committed; no money, servers or online services; shared
helpers rather than copies; CI without a client, client checks with `--client`; save validation only against
corruption.

Decisions:

- **No card knowledge in code or committed data.** The assistant names no cards. Card profiles are **generated locally**
  on the player's machine on first use and cached there, like the local Classic catalog
  (`tools/classic_match_cache.py`: "Build the local numeric catalog for Classic matches"). Nothing card-specific is
  committed.
- **No card information anywhere in the repository**: not in code, data or tests. Expert observations such as "a cheap
  combo minion is strong, especially with the Coin on turn 2" become **invented test cards** with the same mechanics
  (section 21.2). Checks against real cards run only locally and are never committed.
- **No game simulation at draft time.** Probes are single actions in fixed positions. Offline simulation is reserved
  for a later calibration step (section 22).
- **Instant.** At draft time: read the local profiles, closed-form arithmetic, milliseconds per pick.
- **Draft rules are read, never copied.** Offer odds come from `DraftRules`.
- **No third-party ratings** in the repository; our scale, thresholds and names are our own.
- **Works for other pools and custom drafts** by probing whatever pool is active.
- **Fork workflow.** We develop on our branch with commits per logical part; pull requests to the upstream repository
  are split and shaped at the end. Upstream changes (for example the open Duels work touching `DraftRules.cs`) are
  merged into our branch regularly.

Note: card names appear in this working document only as explanation; it is not committed upstream in this form.

## 3. Design principles

1. **List game state, not effects.** Measure what a card does to a small, stable set of state quantities.
2. **Detect, don't describe.** Whether a card cares about hand size, combo, damage, races or anything else is found
   by measurement (context sweeps), not written down.
3. **Value conditions where they really happen.** Conditions on the player's own game state are valued at the deck's
   expected state on the turn the card is realistically played (section 8).
4. **Value is relative to the pool**; printed cost is a design price, not Arena value.
5. **A pick is the change in deck value** against what the next offer would likely bring; each concept is owned by
   exactly one term.
6. **Explain in teaching concepts**, with evidence.
7. **Honest uncertainty**: partial measurements are flagged, never shown as confident.
8. **Reuse, don't refactor.** Existing AI probe code is read, not restructured.

## 4. Options considered

| Option | Verdict | Why |
|---|---|---|
| Existing rating lists (HearthArena, Arena Tracker, arena-helper, Lightforge, HSReplay, Firestone) | rejected | no licence, not Classic, or server-based |
| Hand-written tier list | rejected | subjective, endless, useless for other pools |
| Per-card ratings from simulated games | rejected | too many games, inherits bot play per card |
| Rule-based synergy (tag counts, enabler/payoff catalogs, card matrix) | rejected | wrong, endless or unfillable |
| Reading effects from engine definitions only | rejected as main mechanism | 2,398 of 4,241 effects across sets are custom code |
| Parsing card text | rejected | breaks on new wording and locales |
| Hand-labelled pick decisions as truth | rejected | endless for one person |
| Committed per-card profile tables | rejected | client-derived card numbers are kept local in this project; regeneration tooling is private; tables go stale |
| Shared probe lab refactored out of the AI | rejected for now | touches live AI code and in-flight work |
| LLM panel as a check | rejected | recalls third-party ratings; not reviewable |
| Calibration with ~200,000 bot games in v1 | deferred | feasibility unknown; v1 uses documented starting values (section 22) |
| **Local probing + valuation + deck model + exact odds** | **chosen** | detects interactions, commits no card data, works for any pool |

## 5. Architecture overview

```
 ON THE PLAYER'S MACHINE, FIRST USE OF A POOL (background, cached locally)
 ┌──────────────┐   ┌──────────────────┐   ┌────────────────────────┐
 │ Active pool  │──▶│ Probes (engine)  │──▶│ Profile cache (local)  │
 │ + format     │   │ + AI measurements│   │ keyed by pool & engine │
 └──────────────┘   └──────────────────┘   └───────────┬────────────┘
                                                       │
 AT DRAFT TIME (milliseconds)                          ▼
 ┌──────────────┐   ┌──────────────┐   ┌──────────────┐   ┌──────────┐
 │ ArenaView    │──▶│  Deck model  │──▶│   Scorer     │──▶│   UI     │
 │ hero, deck,  │   │ state, needs │   │ parts,       │   │ (native) │
 │ offers, slot │   └──────▲───────┘   │ concepts     │   └──────────┘
 └──────┬───────┘          │           └──────▲───────┘
        │           ┌──────┴───────┐          │
        └──────────▶│ Offer model  │──────────┘   + committed starting weights (no card ids)
                    └──────────────┘
```

## 6. Existing code we build on

| Code | Use |
|---|---|
| `plugin/Npc/DeathMeasure.cs`, `TriggerMeasure.cs`, `RecurringValue.cs`, `DrawnValue.cs` | the AI's probes: the pattern (template game, `CloneExact` forks, `Entity.FromCard`, a state vector) and, read-only, their measurements |
| `plugin/Npc/ClassicAiValues.cs` | the AI's Classic measurements, read-only |
| `tools/classic_match_cache.py`, `plugin/InstalledClassicCatalog.cs` | precedent for local generation of client-derived numbers |
| `tests/npc-world/ClassicBench.cs` | the real Classic AI harness (Classic format, mulligans, `BotDriver`), for later calibration |
| `data/npc/arena-classic-decks-v1.json`, `plugin/arena/ArenaMatchmaker.cs` | the real Classic opponents |
| `plugin/arena/DraftRules.cs` | offer rules, `DraftBot` curves |
| `plugin/NativeButtonKit.cs`, `plugin/arena/NativeArenaPresentation.cs`, `plugin/NativeMatch.cs` | native UI building blocks |

The assistant adds its own probe code in its own files, following the AI's pattern. It does not modify the AI probes.

## 7. Measuring cards (local probing)

### 7.1 When and where

- On first use of a pool (opening the Arena draft), a background thread probes the pool and writes profiles to the
  local SoloStone data folder. A marker is written before each card, so a crash or hang makes that card body-only on
  the next run instead of retrying forever.
- Cache key: engine assembly hash, card catalog hash, probe version, pool ids and format. Offer odds are a separate,
  in-memory computation (they depend on the rules, not the engine).
- Until the cache is ready, the UI says so; the draft is unaffected.

### 7.2 Positions

Engine games built with the **pool's format** (`FT_CLASSIC` and the Classic pool format for Classic, so generated
cards come from the right pool), at a range of turns, with **both boards filled**: the opponent side from the real
opponent library where one exists (otherwise random decks drawn by the offer rules), the own side from random decks
drawn by the offer rules (not from the assistant, to avoid circularity). Filler cards are chosen by structure (plain
bodies), never by name. Both seats are represented, so the second player's Coin is part of the position as the engine
deals it.

### 7.3 State vector

Keyed quantities per side: hero health, armor, weapon, cards in hand and deck, cards for the opponent, mana and
overload, each minion's attack, health and keywords, secrets, costs in hand, cards played this turn; plus event counters
(damage, healing, summons, deaths, spells cast, cards drawn, cards generated) used only for triggers and synergy.

### 7.4 Probe kinds

| Probe | Measures |
|---|---|
| Play | the change from playing the card, per legal option (`Controller.Options()`: targets, Choose One) |
| Choices | one fork per option; best and mean kept |
| Death | deathrattles |
| Events | the AI's event mix plus opponent actions secrets need |
| End of turn | at most one end-of-turn round each way, no decisions, no AI (turn triggers, freeze, overload, secrets) |
| Aura | board and cost differences with and without the card |
| Context sweeps | play, aura and cost probes repeated while one state quantity changes, on both sides (section 8) |
| Attack | minions and weapons attacking into the board |
| Randomness | repeated over seeds only when two seeds disagree |
| Generated cards | expected value of what is generated, to a fixed depth |

Probing is adaptive: cards without effect structure get only the body probe; sweeps run only where a condition, aura,
trigger or cost modifier exists (detected structurally).

### 7.5 Coverage

Failure (exception, cycle budget, game over) gives body-only plus a flag. Unimplemented cards (offered in Classic) are
body-only with a flag. A card is fully measured, partial (a trigger or aura never fired, or an unmapped tag), or
unexplained (structure but no measured change). Coverage is weighted by offer probability.

### 7.6 Not a simulation

No decisions, no AI, at most one end-of-turn round, no win or loss.

## 8. Conditions: own state versus deck contents

### 8.1 Detection

Context sweeps show which quantities change a card's effect, cost or stats. The quantity's kind decides how it is
valued; no card is classified by hand.

| Kind | Examples of swept quantities | Valued as |
|---|---|---|
| **Own state** | cards in hand, cards played this turn, own minions damaged, own health, own minion count, mana spent | at the deck's **expected state** on the realistic play turn (8.2) |
| **Deck contents** | own minions of a race, own spells of a type, weapons | through synergy (section 10) |
| **Opponent state** | enemy minion attack, damaged or frozen enemies, enemy count | against the opponent model (9.4) |

### 8.2 The realistic play turn

For an own-state condition, the card's value is computed at each turn `t` from the deck model's expected state
(hand size, cards already played this turn, damage taken), and the card is valued at the turn where playing it is
best, discounted for lateness. Examples of what this must produce (they are tests, section 21.2):

- a minion whose cost drops per card in hand becomes cheap around the mid-game when hands are full;
- a minion that gains health per card in hand is large on its own turn because hands are typically full then;
- a combo effect is active with the probability that another card was played earlier that turn, computed from the
  expected cheap cards in hand, which for the second player includes the Coin the engine deals.

### 8.3 Ownership

Own-state conditions belong to base value (at expected state). Deck-content conditions belong to synergy. Opponent
conditions belong to base value (against the opponent model). Nothing is counted in two places.

## 9. Valuation

### 9.1 State value

```
Φ(s) = Σ own minions body(m) − Σ opponent minions body(m)
     + r_hand · hand + r_hp · g(hero health) + r_armor · armor + r_weapon · weapon + ...
effect(card) = E over positions [ Φ(after) − Φ(before) ]
```

Each effect counts once; event counters are not valued directly.

### 9.2 The body

Attack and health with diminishing returns and **trade potential** against the turn's opponent board; taunt = soak
capacity × trade term; divine shield = a free trade scaling with attack, discounted against pings in the pool; charge
proportional to attack; windfury near double attack value; stealth a guaranteed attack; can't attack removes attack
value; buffs on an existing minion are their own quantity with a removal-risk discount.

### 9.3 Starting weights

v1 uses **documented starting weights** in `data/arena/draft-assistant-v1.json`: each weight a general concept with a
one-line reason. A simple structure fit on printed cost (ridge toward the starting weights, rare quantities fixed at
their prior, a card tax intercept) sets the relative prices of stats, damage, healing, draw and armor for the pool.
Printed cost is a design price: a few named **Arena adjustment factors** (removal, area damage, card advantage,
charge, symmetric effects, buffs, conditional effects, weapons) correct it, starting from documented values.

### 9.4 Opponent model

For Classic: the 200 decks in `data/npc/arena-classic-decks-v1.json` as `ArenaMatchmaker` weights them. Per turn: the
distribution of enemy minions, the largest threat, class mix (pings), removal density. Targeted removal is valued
against the **largest** expected enemy minion at its play turn plus a threat term. Without a library: random decks
drawn by the offer rules.

### 9.5 Timing

Recurring effects: value per occurrence × expected occurrences, with survival `E[turns] = (1 − q)/q` from a removal
hazard `q`. Deathrattles: value × chance the minion dies before the game ends. Secrets: triggered value × chance of the
event against the bot. Choose One: expected value of the best mode per situation.

## 10. Synergy

```
S(deck) = Σ_q ( Σ_{j ∈ deck} B_jq ) · g_q( P_q(deck) )
synergy part of a pick = S(deck + c) − S(deck)
```

- `P_q`: how much the deck (and hero power) produces of `q`; `B_jq`: how much card `j` benefits (from deck-content
  sweeps). Path-independent: the total does not depend on pick order.
- Saturation `g_q(n) = 1 − exp(−n / s_q)`; auras capped linear.
- Negative benefits for anti-synergy (hand overflow, second weapon, stacked overload, self-damage without healing,
  symmetric draw).
- Cap inside `V`: `|syn| ≤ min(κ_s · fair_cost, C_max)`. Synergy may move a card at most one display band, and only
  for producers already drafted; expected future producers count in `Ṽ` (section 12) but cannot move a band.
- The hero power is a producer from pick one; it acts only through synergy and deck state.

## 11. Deck state

| Quantity | Meaning |
|---|---|
| `seen(t)` | cards seen by turn `t`: opening hand (3 first; 4 plus the Coin second, as the engine deals it), one per turn, plus measured extra draw |
| `P(X ≥ k, t)` for a set `S` | probability of at least `k` cards of `S` seen by turn `t` |
| `hand(t)` | expected hand size |
| `played(t)` | expected cards playable before a given card on turn `t` (cheap cards in hand, the Coin for the second player) |
| `spare(t)` | expected unspent mana |
| `board(t)` | expected own minions |

`P(X ≥ k, t) = Σ_f P(F_S = f) · Σ_{x ≥ k} Hyp(x; 30, s + f, seen(t))`; first and second seat are averaged. Spare mana
belongs only here (the curve term uses counts only).

## 12. Scoring a pick (the algorithm)

### 12.1 Expected final deck

The deck is completed in expectation: for every role, set and synergy quantity, the current count plus the expected
future supply (section 13.5). `V` is evaluated on that expected final deck: `Ṽ(D, t) ≈ V(D ⊕ E[F_t])`, using
expected counts in the saturating and need terms (a documented approximation).

### 12.2 Pick score

```
score(c) = Ṽ(D + c, t + 1) − Ṽ(D, t + 1) − baseline(hero, t)
baseline(hero, t) = E[ best base value in an offer ]   (deck-independent, precomputed per hero and pick)
```

At pick 30 there is no next offer: `baseline = 0` and the expected future supply is empty. The parts (base, synergy,
own-state conditions, curve need, role need) are shown and add up to the score.

### 12.3 Operation budget

Per pick: three offers × (about 50 synergy quantities + 10 deck-state quantities + 10 needs) on precomputed supply
tables: a few thousand operations, well under 5 ms. Baselines and supply tables are computed once per hero (and per
pick when the nudge is on).

### 12.4 Display

The band belongs to the score. Each card also shows its standalone value. The order of the offers and the gap between
them are shown first.

## 13. Offer odds and future supply

### 13.1 How SoloStone builds a Classic offer (verified; Appendix B)

One rarity roll per pick (Classic 79/15/5/1; Basic counts as common); candidates are the hero's class **and neutral**
cards of that rarity (one offer can mix class and neutral, never rarities); three sequential weighted draws without
repeats (class weight 2, neutral 1); a fallback widens a short bucket; drafted cards stay in the pool; generation bans
apply; the nudge is off in Classic.

### 13.2 Reading the rules

The assistant needs per rarity bucket: candidates, weights and whether the fallback applies. v1 obtains them through a
small read-only accessor on `DraftRules` with no side effects (the fallback log and nudge trace stay in `DrawOffers`).
Offers drawn by the real code are unchanged. If the upstream Duels work changes `DraftRules.cs`, the accessor follows
it after the merge.

### 13.3 Odds

Exact inclusion for three sequential weighted draws (closed form over the two weight classes; Appendix D). For sets
and "best of the offer", the same form over three classes.

### 13.4 Which card the player takes

Deck-independent: a softmax over base value, `P(pick c | offer) ∝ exp(u_c / τ)`, computed once per pool and hero.

### 13.5 Future supply

Classic: every pick has the same roll and bucket, so `F_S ~ Binomial(R, p_S)` with `R` picks left. With the nudge on
(a later step), per-pick probabilities differ (Poisson-binomial) and odds become deck-dependent; the design allows it,
v1 does not implement it because Classic has the nudge off.

### 13.6 The seed is off limits

The assistant never reads the run's seed (it would reveal future offers); a test enforces it.

## 14. Curve, archetype and roles

- **Need terms** value expected **end-of-draft shortage**, not current shortage:
  `need_r = −λ_r · E[ max(0, τ_r − (n_r + F_r)) ]²` (relative to a typical deck, so the slope is zero at the typical
  count). Pick 1 therefore does not give every cheap minion a large bonus.
- **Curve** counts proactive minions per cost; removal fills its own role. Targets per archetype from `DraftBot`'s
  curves (read, not changed).
- **Archetype**: soft estimate (curve distance, average cost, early minions, removal), shown with confidence after a
  minimum number of picks, with hysteresis.
- **Roles** (removal by threat size, area damage, taunt, draw, reach) carry only the need; their value sits in base
  value. Taunt value sits in the body only.

## 15. Scores, bands and confidence

- Internal values in mana-equivalents; display 0-100 through a fixed, versioned mapping; seven bands with our own
  names.
- Close calls on internal values with uncertainty: `|Δ_i − Δ_j| < z · √(σ_i² + σ_j²)`.
- Uncertainty from probe spread, the structure fit and coverage. Low-confidence cards show their body value with a
  "?" marker, never a blank badge, and stay out of the deck average.
- Deck rating: a number plus a checklist (card quality, curve, archetype coherence, role coverage, synergy). No
  win-rate estimate in v1.

## 16. Teaching: concepts and reasons

Every reason is one of a fixed set of concepts, with evidence from the parts:

| Concept | Evidence shown |
|---|---|
| Tempo | stats and board impact for the mana on its play turn |
| Card advantage | cards gained, two-for-ones, sticky bodies |
| Removal | what size of threat it answers, versus how many such threats the opponents bring |
| Threat | how hard it is to answer for the opponents in this pool |
| Curve slot | which slot it fills and how likely later offers fill it |
| Synergy | which drafted cards it works with, and how much |
| Condition | how often its condition holds in this deck ("combo on about 80 percent from turn 3") |
| Deck need | removal, area damage, taunt, draw or reach still missing |

At most three reasons per card, chosen by the largest parts. Strings are templates per concept in `data/ui-strings`;
card names come from the client at runtime.

## 17. Pick accuracy

Think-first mode hides scores until the pick, then shows a recap of the last pick (the client moves straight on, so
the recap needs its own place). Per pick: normalised regret on internal values (a close call, or equal values, counts
as correct). Called **"agreement with the assistant"**. v1 keeps it in memory for the session; a save field comes later
if the maintainer agrees.

## 18. User interface

- Native: client assets at runtime (cloned buttons, the game's text component, native tooltip panels).
- A badge by each offered card and reasons in a tooltip. **The hooks are unverified**: `NativeArena.cs` has no hook on
  the three offered cards yet; a spike on a machine with the client must find the offered card actors, a tooltip that
  works on the draft screen, and a place for the recap.
- A deck panel: rating, curve, archetype, role checklist.
- Modes: off (default), always, think-first; one option on the SoloStone options page.
- v1: desktop layout first; strings in English and Chinese (repository convention); tablet and phone later.
- Live checks on a machine with the client.

## 19. Code layout and files

| Path | What |
|---|---|
| `plugin/arena/DraftRules.cs` | small read-only accessor for candidates and weights |
| `plugin/arena/assistant/OfferModel.cs` | odds, pick policy, supply, baselines |
| `plugin/arena/assistant/CardProber.cs` | probes, positions, sweeps, coverage |
| `plugin/arena/assistant/ProfileCache.cs` | local cache, keys, background thread, crash marker |
| `plugin/arena/assistant/Valuation.cs` | `Φ`, `body()`, structure fit, adjustment factors, opponent model |
| `plugin/arena/assistant/DeckModel.cs` | deck state, synergy, conditions, needs, `Ṽ` |
| `plugin/arena/assistant/PickScorer.cs` | scores, parts, concepts, bands, uncertainty |
| `plugin/arena/assistant/PickAccuracy.cs` | think-first agreement |
| `plugin/arena/NativeDraftAssistant.cs` | native UI |
| `data/arena/draft-assistant-v1.json` | starting weights, adjustment factors, saturation constants, targets, caps, band mapping; no card ids |

The assistant classes have no Unity references and are linked into the test projects; the assistant is off when the
engine source is not compiled in; it uses public engine APIs.

## 20. Performance

| Step | Budget |
|---|---|
| Probing a pool (local, background, first use) | measured on the first device with the client; target under a minute for Classic, never on the frame |
| Loading the cache | under 200 ms |
| Odds, supply and baselines per hero | under 50 ms per draft |
| Scoring a pick | under 5 ms |
| A full 30-pick draft | under 150 ms |

## 21. Tests and the sanity set

### 21.1 Tests

1. Characterisation of the current offers and `DraftBot` output (before touching `DraftRules`).
2. Odds: exact enumeration on small pools; loose check against the real draw; the accessor has no side effects;
   nudge off in Classic.
3. No card ids or pool names in the assistant's code and data file (keyword allowlist).
4. The seed is never read.
5. Probes on base engine cards and synthetic cards (CI); Classic format resolution; failure handling; the cache key;
   a probe never touches an active match.
6. Model properties: synergy path independence; a shortage never raises the deck rating; parts add up; pick 30 has no
   baseline; incremental equals from-scratch; determinism.
7. The full suite and the release scan.

### 21.2 The sanity set (invented cards)

Expert observations become expected outcomes on **invented test cards**: built in the test from engine building
blocks, with invented names and ids, following the synthetic catalog pattern of `tests/classic-cards` but without
borrowing any real card. The model must produce the outcomes without rules for the mechanics:

| Invented card | Expectation | What it checks |
|---|---|---|
| 3 mana 3/3, combo: deal 2 damage | rates highly in a deck with cheap cards; combo likely on turn 2 for the second player (the Coin) | own-state conditions, `played(t)`, the Coin |
| 12 mana 8/8, costs 1 less per other card in hand | rates highly | realistic play turn |
| 4 mana 4/1, +1 health per card in hand | rates well | expected hand size |
| 4 mana spell, deal 6 to any target, versus a vanilla 4/5 for 4 | the spell wins on pick 1 | removal value, need terms at pick 1 |
| 7 mana spell, 4 damage to all enemy minions | rates highly | area damage against real boards |
| 8 mana spell, heal 8 and draw 3, versus the same with draw 1 | clearly higher | draw count measured |
| 3 mana 4/2, battlecry: destroy an enemy minion with 7 or more attack | valued against threats, not average boards | opponent model |
| 3 mana 3/3, battlecry: if you have a secret, gain +1/+1 | a plain 3/3 in a deck without secrets | deck-content conditions |
| 3 mana 3/1 charge, versus a vanilla 4/5 for 4 | not above the vanilla body | design price versus Arena value |
| 2 mana 0/7, at the start of your turn destroy all minions | not a cheap one-sided clear | both boards filled |
| invented tribe: payoff "your other tribe minions have +2 attack" | gains nothing without the tribe, gains with it | synergy |

Failures are reported per expectation and guide the starting weights. A local, never-committed script may run the
same expectations against the real pool on a machine with the client.

## 22. Calibration (later)

Not in v1. When the assistant works, a calibration step may tune about 10 multipliers (the adjustment factors, one
synergy scale, one need scale) with bot games:

- pilot: the real Classic AI as `tests/npc-world/ClassicBench.cs` drives it (Classic format, mulligans,
  `BotDriver`), not the simple `--arena-pairs` bot (which has no Classic logic);
- design: structured perturbations of the multipliers with shared game seeds, all heroes, both seats, a fixed
  opponent field weighted like the matchmaker; training decks partly drafted by other policies to avoid circularity;
- a go/no-go check first: if decks differ in true strength by less than about 2.5 win-rate points, calibration cannot
  work and the starting weights stay;
- an acceptance gate: calibrated weights are used only if they beat the starting weights by a clear margin on fresh
  drafts;
- the result is labelled as win rate against SoloStone's Classic opponents with the NPC AI as pilot;
- weights are refit by hand when the AI changes; no reproduction test in CI.

## 23. Milestones

| Step | Content | Done when |
|---|---|---|
| 1 | characterisation test; odds accessor; `OfferModel` | offers unchanged; odds tests pass |
| 2 | probes, local cache, coverage report | coverage threshold on the Classic pool |
| 3 | valuation, conditions, deck model, scorer; a text report command for sample drafts | sanity set passes or failures are understood |
| 4 | native UI on desktop; settings | live checks |
| 5 | think-first mode and recap | live checks |
| later | calibration; nudge-on odds; tablet and phone; pick accuracy saved | as decided |

Building starts on a machine with the .NET SDK (version in `global.json`) and a Hearthstone client.

## 24. Risks

| Risk | Mitigation |
|---|---|
| Starting weights feel wrong | sanity set; reasons shown; close-call band; calibration later |
| Cards not measurable | coverage tiers; flags; body-only fallback |
| Probing too slow on first use | background thread, adaptive probing, cache |
| Expected-state approximation wrong for some conditions | sanity set covers each condition kind |
| UI hooks missing on the draft screen | spike first; badge placement from the client's own actors |
| Upstream changes in `DraftRules.cs` | regular merges; accessor kept small |
| Upstream review at the end is too large | split into focused pull requests at the end |

## 25. Open points for the maintainer

1. Local probing and caching of the active pool, following the local Classic catalog: acceptable?
2. A small read-only accessor on `DraftRules`: fine, and after which in-flight work?
3. A save field for pick accuracy later: acceptable?
4. Classic first (frozen pool, the maintainer's offline focus) and Regular next: agreed?
5. How should the final pull requests be shaped (size, order)?

## 26. Glossary

- **Pool**, **offer**, **probe**, **profile**, **context sweep** (a probe repeated while one state quantity
  changes), **own-state / deck-content / opponent condition**, **realistic play turn**, **state value `Φ`**,
  **design price**, **Arena adjustment factor**, **`V` / `Ṽ`** (deck value / expected final deck value),
  **baseline** (expected best base value in the next offer), **close call**, **coverage**, **sanity set**,
  **agreement with the assistant**.

## 27. Appendices

### A. Research summary

Classic-only Arena never returned in retail after the Core Set. 2014 class strength: Mage strong, Warlock weak (weak
evidence). Stat-budget studies: about half a mana per point of attack plus health with keyword adjustments (priors
only). Other games: strength above replacement (Draftsim), early picks follow raw power (17lands), score a pick as the
change in a team objective (MOBA research).

### B. Offer rules in SoloStone (verified)

| Rule | Where |
|---|---|
| Classic rules section, `VAN_` pool, no packages, no nudge | `plugin/arena/DraftRules.cs:59-61, 119, 132, 160-161` |
| Eligibility: generation bans, collectible `VAN_`, not denied, no `Implemented` check | `DraftRules.cs:252-258` |
| Allowed for the hero: its class or neutral | `engine/SabberStoneCore/src/Actions/CardClassRules.cs:33-47` |
| One rarity roll per pick | `DraftRules.cs:366-371` |
| Candidates of the rolled rarity; free counts as common | `DraftRules.cs:372` |
| Fallback | `DraftRules.cs:373, 527-541` |
| Three sequential weighted draws without repeats | `DraftRules.cs:376-381` |
| Weight 1 for plain neutrals, `classWeight` otherwise | `DraftRules.cs:543-544` |
| Static side effects: fallback log, nudge trace | `DraftRules.cs:110-113, 386, 539` |
| Opponents from the Classic NPC deck library | `plugin/arena/ArenaMatchmaker.cs`, `data/npc/arena-classic-decks-v1.json` |

### C. Engine vocabulary (measured)

117 task classes, 38 trigger types, 21 aura types, about 129 self and 10 relational conditions; 4,241 card definitions,
2,398 custom-code effects; about 22 in the Classic sets.

### D. Formulas

Exact inclusion over two weight classes (`a` = class weight, `1` = neutral; `W` bucket weight; `w` the card's weight;
`k` counts of the other cards): `P(c ∉ O) = Σ_{x1,x2} (x1·k_{x1}/W)·(x2·k'_{x2}/(W−x1))·(1 − w/(W−x1−x2))`. "Best of the
offer" with three classes (c, higher-ranked cards, the rest). Supply binomial in Classic. Deck state: mixture
hypergeometric. Survival `E[turns] = (1 − q)/q`. Need terms on expected end-of-draft shortage.

## 28. Version history

- **v1**: tags, stats and synergy catalog. A 20-agent critique led to: marginal deck value, exact odds, offered is not
  drafted, characterisation test first, coverage, calibration, synergy cap, fixed bands, milestones.
- **v2**: probing instead of reading effects; pool-fitted exchange rates; deck-state formulas; native UI; think-first.
  Three reviews (Arena expertise, maths, engine) led to: printed cost as design price; removal against threats; both
  boards; one state-value function; path-independent synergy; real opponent library; existing AI probes; Classic
  format; one end-of-turn round.
- **v3**: committed generated tables; simulation calibration; LLM panel. Three reviews (calibration statistics,
  maintainer view, pre-mortem) led to v4.
- **v4**: profiles generated locally (no committed card data); no probe-lab refactor; no LLM panel; calibration later
  and redesigned (real AI pilot, go/no-go check, acceptance gate); conditions split into own state, deck contents and
  opponent, own-state conditions valued at the realistic play turn (fixes the Mountain Giant, Twilight Drake and SI:7
  Agent cases, including the Coin); the scoring algorithm and operation budget written out (pick 30 included);
  need terms on expected end-of-draft shortage; one-term ownership fixed for taunt, removal, spare mana and the hero
  power; teaching concepts; UI hooks marked unverified; expert observations as a sanity set of tests; fork workflow.
