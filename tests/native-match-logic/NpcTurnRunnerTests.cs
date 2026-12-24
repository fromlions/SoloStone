using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Reflection;
using SabberStoneCore.Enums;
using SabberStoneCore.Model;
using SabberStoneCore.Config;
using SabberStoneCore.Tasks.PlayerTasks;
using SabberStoneCore.Tasks.SimpleTasks;

internal static class NpcTurnRunnerTests
{
    private static void Check(bool value, string message)
    { if (!value) throw new Exception("NpcTurnRunner: " + message); }

    public static void Run()
    {
        DeckOnlyLethalStartupMode();
        CoveredSearchClock();
        SearchClockBoundary();
        EliteTurnBudget();
        FastFinishSearchFree();
        PassValidationDeadlines();
        SharedLateSearchDeadline();
        LateLethalPool();
        WorkerWallChargedWhileRunning();
        WrappedSkillPilotWaitsForWorkers();
        EliteWallAwarePlanCap();
        ClockCutUsesContinuations();
        LivePlanNodeCap();
        ReplanReserveCaps();
        DecisionCostLog();
        AdaptiveSlices();
        LethalOutsideTurnBudget();
        RunnerFailures();
        BusyIdleWaitsPerAction();
        IdleRecoversAfterTimeout();
        IdleBoardHasNoWaitOverhead();
        FreshTurnChecksIdle();
        ActionLimitEndsTheTurn();
        OpposingChoicePacingRules();
        BackgroundDecisionJobParityAndAccounting();
        BackgroundPlanCapMultiTurnAndLethalTime();
        BackgroundLateLethalPoolAndDeadlineRestart();
        BackgroundCancelFaultRaceAndLethalAccounting();
        BackgroundPassValidationIdleGapAndWrappingGate();
        BackgroundAdversarialReviewRegressions();
        foreach (var profile in NpcCatalog.All)
        {
            var sync = new Rig(profile); sync.Run(true);
            var sliced = new Rig(profile); sliced.Run(false);
            Check(sync.Actions.SequenceEqual(sliced.Actions), "sync/sliced actions differ");
            Check(sliced.Runner.ArtificialDelayMilliseconds <= 4000, "pacing exceeded four seconds");
            Check(!sliced.Runner.ClockCut, "pauses counted as search");
        }
        var slow = new Rig(WithLiveBudget(NpcCatalog.All[0], 5, 0)) { NodeCost = 3000 };
        slow.Run(false);
        Check(slow.Runner.ClockCut && slow.Fallbacks.Contains("clock-cut"), "search ceiling missing");
        var animations = new Rig(NpcCatalog.All[1]) { Idle = false };
        animations.Run(false, 21000);
        Check(!animations.Runner.ClockCut && animations.Log.Any(s => s.Contains("idle-timeout")), "idle time counted as search");
        var cancelled = new Rig(WithLiveBudget(NpcCatalog.All[0], 5, 0));
        cancelled.Now = 2000; cancelled.Runner.Tick(); cancelled.Runner.Cancel(); cancelled.Runner.Tick();
        Check(cancelled.Actions.Count == 0, "cancelled job acted");
        Check(cancelled.Runner.State == NpcTurnState.Cancelled, "cancel state lost");
        Console.WriteLine("PASS NpcTurnRunner scheduling, search clocks, recording, cancellation and timer (no native match)");
    }

    // Live budget (round 2): the turn's search stops at 5 s; later decisions keep a short search.
    private static void CoveredSearchClock()
    {
        foreach (bool idle in new[] { false, true })
        {
            var rig = new Rig(WithLiveBudget(NpcCatalog.All[0], 5, 0)) { Idle = idle, NodeCost = 1000 };
            for (int i = 0; rig.Runner.ClockCuts < 1 && i < 200; i++) { rig.Now += 10000; rig.Runner.Tick(); }
            Check(rig.Runner.SearchMilliseconds == NpcTurnRunner.TurnSearchMilliseconds && rig.Runner.ClockCut
                && rig.Fallbacks.SequenceEqual(new[] { "clock-cut" }), "search not cut at five seconds (idle=" + idle + ")");
            Check(idle ? rig.Runner.FreezeSearchMilliseconds == 5000 && rig.Runner.CoveredSearchMilliseconds == 0
                : rig.Runner.CoveredSearchMilliseconds == 5000 && rig.Runner.FreezeSearchMilliseconds == 0,
                "freeze/covered accounting (idle=" + idle + ")");
        }
        var sync = new Rig(WithLiveBudget(NpcCatalog.All[0], 5, 0)) { NodeCost = 1000 };
        sync.Run(true);
        Check(sync.Log.Any(line => line.Contains("freeze=5000.00") && line.Contains("ms=5000.00") && line.Contains("limit=5000")),
            "decision log omitted freeze timing or limit");
        Check(sync.Log.Any(line => line.Contains(" turn-summary ") && line.Contains("clockCut=1") && line.Contains("decisions=")
            && line.Contains("nodes=") && line.Contains("searchMs=") && line.Contains("msPerFrame=")), "turn summary omitted the search budget fields");
        var rig2 = new Rig(WithLiveBudget(NpcCatalog.All[0], 5, 0)) { NodeCost = 1000 };
        rig2.Run(false, 10000);
        rig2.Runner.Start();
        Check(rig2.Runner.SearchMilliseconds == 0 && rig2.Runner.FreezeSearchMilliseconds == 0 && rig2.Runner.ClockCuts == 0
            && rig2.Runner.CoveredSearchMilliseconds == 0 && !rig2.Runner.ClockCut && rig2.Runner.Decisions == 0, "fresh turn retained search clocks");
    }

    // Elite+ (2026-10-25): Budget.TurnSearchSeconds replaces the 5 s turn budget for that profile only, and
    // Budget.TurnWallSeconds stops new search once the turn's unpaused wall time passes the guard.
    private static NpcProfile WithLiveBudget(NpcProfile p, double searchSeconds, double wallSeconds)
    {
        var b = p.Budget;
        return new NpcProfile(p.Id, p.Version, p.DisplayName, p.DeckId, p.HeroSkin, p.CardBack, p.Personality,
            new Budget(b.TurnNodes, b.PlanNodes, b.LethalNodes, b.ReplyK, b.ReplyL, b.ReplyR, b.OwnBeamWidth, b.Dedupe, searchSeconds, wallSeconds),
            p.PlanId, p.HeroSkinPower);
    }
    private static void EliteTurnBudget()
    {
        Check(NpcCatalog.All.All(p => p.Budget.TurnSearchSeconds == 45 && p.Budget.TurnWallSeconds == 55 && !p.Budget.Dedupe),
            "shipped golden profiles must use 45/55 guards");
        var rig = new Rig(WithLiveBudget(NpcCatalog.All[0], 20, 0)) { NodeCost = 1000 };
        for (int i = 0; rig.Runner.ClockCuts < 1 && i < 400; i++) { rig.Now += 10000; rig.Runner.Tick(); }
        Check(rig.Runner.ClockCut && rig.Runner.SearchMilliseconds == 20000, "elite+ turn search budget: " + rig.Runner.SearchMilliseconds);
        var guarded = new Rig(WithLiveBudget(NpcCatalog.All[0], 60, 12)) { NodeCost = 1000 };
        for (int i = 0; guarded.Runner.ClockCuts < 1 && i < 400; i++) { guarded.Now += 10000; guarded.Runner.Tick(); }
        Check(guarded.Runner.ClockCut && guarded.Runner.SearchMilliseconds <= 12000, "elite+ wall guard: " + guarded.Runner.SearchMilliseconds);
    }

    // Fast finish (live incident 2026-11-01): after a clock-cut fallback chose a fast-finish action, later decisions of
    // the turn skip search while the wall stays exhausted. An ordinary fallback keeps searching every decision.
    private static void FastFinishSearchFree()
    {
        var profile = WithLiveBudget(NpcCatalog.All[0], 45, 1);
        var deck = Enumerable.Repeat(Cards.FromId("CS2_182"), 30).ToList();
        var game = new SabberStoneCore.Model.Game(new GameConfig { Player1HeroClass = CardClass.WARRIOR, Player2HeroClass = CardClass.WARRIOR,
            Player1Deck = deck, Player2Deck = deck.ToList(), StartPlayer = 1, SkipMulligan = true, Shuffle = false });
        game.StartGame(); game.Player1.BaseMana = 10;
        var end = BotAction.From(EndTurnTask.Any(game.Player1));
        var free = BotAction.From(game.Player1.Options().First(t => t.PlayerTaskType != PlayerTaskType.END_TURN));
        foreach (bool finish in new[] { true, false })
        {
            double now = 0; int begins = 0; var reasons = new List<string>(); var acted = new List<string>(); var log = new List<string>();
            var runner = new NpcTurnRunner(profile, "fast-finish", () => now, () => acted.Count < 12 && !acted.Contains(end.ToString()),
                () => new GoldenContext(2, acted.Count + 1, 71, profile), ctx => { begins++; return new StallJob(() => now += 1000); },
                reason => {
                    reasons.Add(reason);
                    var pick = reasons.Count <= 3 ? free : end;
                    var made = new GoldenDecision(pick, 0, 0, 0, "Forced", reason, null, finish && FastFinish.Applies(reason) ? FastFinish.DriverKind : "fallback");
                    if (finish && FastFinish.Applies(reason)) made.SearchInfo.FastFinish = pick.Equals(end) ? FastFinish.None : FastFinish.Attack;
                    return made;
                },
                decision => acted.Add(decision.Action.ToString()), () => true, log.Add);
            runner.Start();
            for (int i = 0; runner.Active && i < 100000; i++) { now += 16; runner.Tick(); }
            Check(!runner.Active && acted.Count == 4 && acted.Last() == end.ToString(), "fast finish turn " + string.Join(",", acted));
            if (finish)
            {
                Check(begins == 1 && reasons.SequenceEqual(new[] { "clock-cut", FastFinish.Reason, FastFinish.Reason, FastFinish.Reason }),
                    "fast finish must be search-free after it fired: begins " + begins + " reasons " + string.Join(",", reasons));
                Check(log.Count(l => l.Contains(" fastFinish=attack")) == 3 && log.Count(l => l.Contains(" fastFinish=none")) == 1,
                    "LOCAL_AI fastFinish field: " + string.Join("|", log.Where(l => l.Contains(" action="))));
            }
            else Check(begins == 4 && reasons.All(r => r == "clock-cut") && log.Where(l => l.Contains(" action=")).All(l => l.Contains(" fastFinish=- ") && l.EndsWith(" replan=-")),
                "ordinary fallback keeps searching: begins " + begins + " reasons " + string.Join(",", reasons));
        }
    }
    private sealed class StallJob : IGoldenDecisionJob
    {
        private readonly Action step;
        internal StallJob(Action step) { this.step = step; }
        public bool IsDone => false;
        public GoldenDecision Result => null;
        public string LethalResult => "none";
        public bool PlanReused => false;
        public void StepNode() => step();
    }

    private sealed class ValidationClockJob : IGoldenDecisionJob, INpcPassValidation, INpcSearchContinuation
    {
        private readonly GoldenDecisionJob inner;
        private readonly Action advance;
        internal ValidationClockJob(GoldenDecisionJob inner, Action advance) { this.inner = inner; this.advance = advance; }
        public bool IsDone => inner.IsDone;
        public GoldenDecision Result => inner.Result;
        public string LethalResult => inner.LethalResult;
        public bool PlanReused => inner.PlanReused;
        public bool Validating => inner.Validating;
        public GoldenDecision StopValidation() => inner.StopValidation();
        public GoldenDecision StopSearch(SearchStop stop) => inner.StopSearch(stop);
        public void StepNode() { advance(); inner.StepNode(); }
    }
    private static void PassValidationDeadlines()
    {
        var skills = SkillCatalog.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", "npc", "skills-v1.json")));
        Check(skills.Tiers.All(t => t.Budget.TurnSearchSeconds == 45 && t.Budget.TurnWallSeconds == 55), "all shipped tiers use 45/55");
        // Real Golden reserve, controlled per-node clock. Both a budget cut and a node cut must remain sliced.
        foreach (string mode in new[] { "complete", "wall", "nozdormu", "timer-option", "already-expired", "completed-comparison", "node-budget", "search-budget", "search-and-wall" })
        {
            var profile = NpcCatalog.All[0]; var deck = Enumerable.Repeat(Cards.FromId("CS2_182"), 30).ToList();
            var game = new SabberStoneCore.Model.Game(new GameConfig { Player1HeroClass = CardClass.WARRIOR, Player2HeroClass = CardClass.MAGE,
                Player1Deck = deck, Player2Deck = deck.ToList(), StartPlayer = 1, SkipMulligan = true, Shuffle = false, RandomSeed = 7 });
            game.StartGame();
            foreach (var player in new[] { game.Player1, game.Player2 })
                foreach (var card in player.HandZone.ToArray()) { player.HandZone.Remove(card); player.SetasideZone.Add(card); }
            game.Player1.BaseMana = 2; game.Player1.UsedMana = 0;
            var own = (SabberStoneCore.Model.Entities.Minion)SabberStoneCore.Model.Entities.Entity.FromCard(game.Player1, Cards.FromId("CS2_182"), zone: game.Player1.BoardZone);
            own[GameTag.ATK] = 3; own[GameTag.HEALTH] = 3; own.IsExhausted = false;
            var enemy = (SabberStoneCore.Model.Entities.Minion)SabberStoneCore.Model.Entities.Entity.FromCard(game.Player2, Cards.FromId("CS2_182"), zone: game.Player2.BoardZone);
            enemy[GameTag.ATK] = 1; enemy[GameTag.HEALTH] = 1; enemy[GameTag.TAUNT] = 1;
            game.SummonedMinions.Clear();
            var pilot = new GoldenPilot(profile);
            var view = pilot.Options.FairViewFactory(game, 1, 71, DeckStyle.Control);
            pilot.Job(view, new GoldenContext(game.Turn, 1, 71, profile));
            var power = view.Actions.Single(a => a.Type == PlayerTaskType.HERO_POWER);
            var end = view.Actions.Single(a => a.Type == PlayerTaskType.END_TURN);
            pilot.Accept(view, new[] { power, end }, 0, LethalOutcome.Incomplete, true);
            pilot.ChargePlan(int.MaxValue); view = view.Apply(power);
            var job = pilot.Job(view, new GoldenContext(game.Turn, 2, 71, profile));
            // StopSearch starts validation without executing a reserve node on the caller's frame.
            if (mode != "node-budget" && mode != "search-budget" && mode != "search-and-wall")
                Check(job.StopSearch(SearchStop.Clock) == null && job.Validating, "cut must leave validation pending: " + mode);
            if (mode == "completed-comparison") {
                var field = typeof(GoldenDecisionJob).GetField("validation", BindingFlags.Instance | BindingFlags.NonPublic);
                var planner = (TurnPlannerJob)field.GetValue(job);
                while (!planner.HasPassComparison && !job.IsDone) job.StepNode();
                Check(planner.HasPassComparison && !job.IsDone, "completed pair available before publication");
            }
            double now = 0, lastNodeAt = 0; int acted = 0; GoldenDecision selected = null; var log = new List<string>();
            double deadlineAt = mode == "nozdormu" ? 15000 : mode == "timer-option" ? 8000 : double.PositiveInfinity;
            var runner = new NpcTurnRunner(profile, "validation-" + mode, () => now, () => acted == 0,
                () => new GoldenContext(game.Turn, 2, 71, profile),
                ctx => new ValidationClockJob(job, () => { now += (mode == "search-budget" || mode == "search-and-wall") && !job.Validating ? 45000 : 10; lastNodeAt = now; }),
                reason => throw new Exception("validation discarded: " + reason),
                decision => { selected = decision; acted++; }, () => true, log.Add,
                turnNodes: mode == "node-budget" ? 0 : (int?)null,
                turnDeadlineLeft: () => deadlineAt - now);
            runner.SliceMilliseconds = runner.IdleSliceMilliseconds = runner.MaxIdleSliceMilliseconds = 1;
            runner.Start(); runner.Tick(true);
            if (mode == "wall") now = 54900;
            if (mode == "already-expired" || mode == "completed-comparison") now = 55001;
            if (mode == "nozdormu") now = 9900;
            if (mode == "timer-option") now = 2900;
            int frames = 0;
            for (; runner.Active && frames < 20000; frames++) {
                now += 1; double before = now; bool primaryNode = !job.Validating && !job.IsDone; runner.Tick();
                Check((mode == "search-budget" || mode == "search-and-wall") && primaryNode || now - before <= 20, "reserve drained in one frame: " + mode + " ms=" + (now - before));
                if (mode == "search-and-wall" && !primaryNode && job.Validating) now = 55001;
            }
            bool cutoff = mode != "complete" && mode != "node-budget" && mode != "search-budget";
            Check(acted == 1 && selected.SearchInfo.ValidationDeadline == cutoff, "deadline flag: " + mode);
            Check(runner.Decisions == 1 && runner.ClockCuts == (cutoff || mode == "search-budget" ? 1 : 0),
                "clock cuts counted once per decision: " + mode + " decisions=" + runner.Decisions + " cuts=" + runner.ClockCuts);
            bool compared = !cutoff || mode == "completed-comparison";
            Check(selected.SearchInfo.ValidationCompared == compared && selected.SearchInfo.ValidationFallback == !compared,
                "completed comparison/fallback flags: " + mode);
            Check(selected.Action.Type == (compared ? PlayerTaskType.MINION_ATTACK : PlayerTaskType.END_TURN), "safe cutoff action: " + mode);
            Check(selected.SearchInfo.UnscheduledNodes > 0 || mode == "already-expired" || mode == "completed-comparison", "reserve nodes accounted: " + mode);
            if (cutoff && mode != "already-expired" && mode != "completed-comparison")
                Check(lastNodeAt <= Math.Min(55000, deadlineAt - NpcTurnRunner.DeadlineReserveMilliseconds) + 10, "reserve passed hard cutoff: " + mode);
            Check(log.Any(l => l.Contains(" unscheduledNodes=") && l.Contains(" validationDeadline=" + (cutoff ? 1 : 0))
                && l.Contains(" validationFallback=" + (compared ? 0 : 1))), "LOCAL_AI validation telemetry: " + mode);
        }
        Console.WriteLine("PASS real pass validation: sliced reserve, 55 s wall, finite 15/8 s deadlines, safe fallback and completed comparison");
    }

    // Elite+ review (2026-10-25): live search shares the wall with frames (think wall ~1.5-1.8x search), so the plan cap
    // comes from the wall left before the guard at the measured search share. A stepping clock with frame gaps: every
    // planned decision must finish by nodes before the guard, never clock-cut by it.
    private sealed class WallRig
    {
        internal double Now; internal int Acted;
        // Planner nodes a search wants (400k: all it is allowed).
        internal int Spend = 400000;
        internal readonly List<int> Caps = new List<int>(); internal readonly List<string> Stops = new List<string>(), Log = new List<string>();
        internal readonly List<double> ActedAt = new List<double>();
        internal readonly NpcTurnRunner Runner;
        internal WallRig(NpcProfile profile, int actions, double nodeCost, int before, double deadlineAt = double.PositiveInfinity)
        {
            Func<double> deadlineLeft = double.IsInfinity(deadlineAt) ? null : (Func<double>)(() => deadlineAt - Now);
            var game = new SabberStoneCore.Model.Game(new GameConfig { Player1HeroClass = CardClass.WARRIOR, Player2HeroClass = CardClass.WARRIOR });
            var action = BotAction.From(EndTurnTask.Any(game.Player2));
            Runner = new NpcTurnRunner(profile, "wall-cap", () => Now, () => Acted < actions,
                () => new GoldenContext(2, Acted, 71, profile),
                ctx => new CapJob(action, () => Now += nodeCost, Caps, Spend, before),
                reason => { Stops.Add("fallback:" + reason); return new GoldenDecision(action, 0, 0, 0, "Clock", reason, null, "fallback"); },
                decision => { Stops.Add(decision.Stop); ActedAt.Add(Now); Acted++; }, () => true, Log.Add, turnNodes: 2000000,
                turnDeadlineLeft: deadlineLeft);
        }
        // Frames: 30 ms of search, then 30 ms of other work, a 150 ms hitch every 10th frame (search share ~0.42).
        internal void Run(int frames = 1000000)
        {
            for (int i = 0; Runner.Active && i < frames; i++) { Now += i % 10 == 9 ? 150 : 30; Runner.Tick(); }
        }
    }
    // replan-reserve: the first search keeps its whole cap; on a clock-limited turn each replan leaves the next a share. A tier
    // whose plan budget fits the clock, a hard deadline (Nozdormu) and the flag OFF keep the old chain.
    private static void ReplanReserveCaps()
    {
        NpcProfile Tier(int plan, bool on)
        {
            var p = WithLiveBudget(NpcCatalog.All[0], 45, 55); var b = p.Budget;
            return new NpcProfile(p.Id, p.Version, p.DisplayName, p.DeckId, p.HeroSkin, p.CardBack, p.Personality,
                new Budget(plan * 4, plan, b.LethalNodes, b.ReplyK, b.ReplyL, b.ReplyR, b.OwnBeamWidth, b.Dedupe, 45, 55, b.Brain), p.PlanId, p.HeroSkinPower,
                new AiFixes(on ? new string[0] : new[] { "replan-reserve" }));
        }
        // Each search spends 3,000 nodes: enough left for a chain, and the same first spend in every arm.
        List<int> Chain(NpcProfile profile, double deadlineAt = double.PositiveInfinity)
        {
            var rig = new WallRig(profile, 5, .5, 2000, deadlineAt) { Spend = 3000 }; rig.Runner.Start(); rig.Run();
            Check(rig.Acted == 5, "reserve rig finished");
            return rig.Caps;
        }
        string Show(List<int> caps) => string.Join(",", caps);
        var on = Chain(Tier(70000, true)); var off = Chain(Tier(70000, false));
        Check(on[0] == off[0], "the first search keeps its whole cap: " + Show(on) + " vs " + Show(off));
        Check(on[1] < off[1] * .7 && on[1] > off[1] * .5, "a replan leaves a share: " + Show(on) + " vs " + Show(off));
        Check(on.Skip(1).All(c => c >= NpcTurnRunner.ViableReplanNodes || c >= NpcTurnRunner.MinLivePlanNodes && c < 2 * NpcTurnRunner.ViableReplanNodes), "chain stays viable: " + Show(on));
        var fits = Chain(Tier(7000, true));
        Check(fits.SequenceEqual(Chain(Tier(7000, false))), "a tier whose plan fits the clock moved: " + Show(fits));
        // The live 75 s deadline binds after the 55 s wall guard: the reserve stays on, exactly as with no deadline.
        var retail = Chain(Tier(70000, true), 75000);
        Check(retail.SequenceEqual(on), "75 s deadline turned the reserve off: " + Show(retail) + " vs " + Show(on));
        Check(Chain(Tier(7000, true), 75000).SequenceEqual(Chain(Tier(7000, false), 75000)), "master moved under the 75 s deadline");
        // Under a hard deadline the first cap is below any plan budget; both tiers keep the old chain, master strictly.
        foreach (int plan in new[] { 7000, 70000 }) {
            var timed = Chain(Tier(plan, true), 15000);
            Check(timed.SequenceEqual(Chain(Tier(plan, false), 15000)), "deadline chain moved at plan " + plan + ": " + Show(timed));
        }
    }
    private static void EliteWallAwarePlanCap()
    {
        var profile = WithLiveBudget(NpcCatalog.All[0], 45, 55);
        // 0.5 ms per node, 2000 lethal-like nodes before the planner, planner wants 400k nodes (200 s of search).
        var rig = new WallRig(profile, 2, .5, 2000); rig.Runner.Start(); rig.Run();
        Check(!rig.Runner.Active && rig.Acted == 2 && !rig.Runner.ClockCut && rig.Stops.All(x => x == "Nodes"),
            "elite+ plans were clock-cut: " + string.Join(",", rig.Stops) + " at " + string.Join(",", rig.ActedAt));
        Check(rig.ActedAt.All(t => t <= 55000) && rig.Caps.Count == 2 && rig.Caps[0] < 45000 * 2 * NpcTurnRunner.NodeRateMargin / 2,
            "elite+ wall-aware caps " + string.Join(",", rig.Caps) + " at " + string.Join(",", rig.ActedAt));
        Check(rig.Runner.SearchShare > .3 && rig.Runner.SearchShare < .5, "measured search share " + rig.Runner.SearchShare);
        Check(rig.Log.Any(l => l.Contains(" turn-summary ") && l.Contains(" searchShare=") && l.Contains(" gcBytes=")
            && l.Contains(" gcCollections=") && l.Contains(" pausedMs=0")), "turn summary lacks share/GC fields");

        // Nozdormu: a 15 s turn deadline clamps the guard to 10 s (5 s reserve); the plan still finishes by nodes.
        var timed = new WallRig(profile, 1, .5, 2000, 15000); timed.Runner.Start(); timed.Run();
        Check(!timed.Runner.ClockCut && timed.Stops.All(x => x == "Nodes") && timed.ActedAt.All(t => t <= 10000),
            "deadline clamp: " + string.Join(",", timed.Stops) + " at " + string.Join(",", timed.ActedAt));

        // A human choice during the NPC turn (Cancel .. Resume) is excluded from the wall guard.
        var paused = new WallRig(profile, 1, .5, 30); paused.Runner.Start();
        for (int i = 0; paused.Runner.State != NpcTurnState.Thinking && i < 1000; i++) { paused.Now += 30; paused.Runner.Tick(); }
        paused.Runner.Cancel(); paused.Now += 30000; paused.Runner.Resume(); paused.Run();
        // Unpaused: ~(55 - ~4 - 1) s x 0.5 share x 2 nodes/ms x 0.8; counting the pause would leave < 18k.
        Check(paused.Acted == 1 && !paused.Runner.ClockCut && paused.Caps.Count == 1 && paused.Caps[0] > 25000
            && paused.Log.Any(l => l.Contains(" turn-summary ") && l.Contains(" pausedMs=30000")),
            "pause counted against the guard: " + string.Join(",", paused.Caps) + " " + paused.Log.LastOrDefault());

        // A running lethal search shares the late-decision slice; it cannot silently extend 300 ms to 1.5 s.
        double now = 0; var lethal = new SteppedJob(() => now += 2.5, 400); bool lethalDone = false;
        var game = new SabberStoneCore.Model.Game(new GameConfig { Player1HeroClass = CardClass.WARRIOR, Player2HeroClass = CardClass.WARRIOR });
        var end = BotAction.From(EndTurnTask.Any(game.Player2)); int acted = 0;
        var late = new NpcTurnRunner(WithLiveBudget(NpcCatalog.All[0], 45, 1), "late-lethal", () => now, () => acted < 1,
            () => new GoldenContext(2, acted, 71, profile), ctx => new LethalFirstJob(end, lethal, () => now += 1),
            reason => { lethalDone = lethal.IsDone; return new GoldenDecision(end, 0, 0, 0, "Clock", reason, null, "fallback"); },
            decision => acted++, () => true);
        late.Start(); now += 2000; // past the 1 s guard before the first decision
        for (int i = 0; late.Active && i < 100000; i++) { now += 30; late.Tick(); }
        Check(acted == 1 && late.ClockCut && !lethalDone && late.SearchMilliseconds <= NpcTurnRunner.LateDecisionMilliseconds + 2.5,
            "lethal exceeded decision deadline: done=" + lethalDone + " search=" + late.SearchMilliseconds);
    }
    private static void SharedLateSearchDeadline()
    {
        double now = 0; int acted = 0;
        var profile = WithLiveBudget(NpcCatalog.All[0], 45, 1);
        var game = new SabberStoneCore.Model.Game(new GameConfig { Player1HeroClass = CardClass.WARRIOR, Player2HeroClass = CardClass.WARRIOR });
        var end = BotAction.From(EndTurnTask.Any(game.Player2));
        DeadlineJob active = null;
        var runner = new NpcTurnRunner(profile, "shared-deadline", () => now, () => acted < 1,
            () => new GoldenContext(2, acted, 71, profile),
            ctx => active = new DeadlineJob(end, () => now += 10),
            reason => throw new Exception("prepared deadline result discarded: " + reason),
            decision => acted++, () => true);
        runner.Start(); now = 2000;
        for (int i = 0; runner.Active && i < 1000; i++) { now += 10; runner.Tick(); }
        Check(acted == 1 && runner.ClockCut && active.Stopped && runner.SearchMilliseconds <= 310,
            "background extended nominal decision: " + runner.SearchMilliseconds);
        Check(active.Window > 0 && active.Window <= 300, "worker got a different extended deadline: " + active.Window);
    }
    // Owner 2026-10-27: late in a long turn a plausible, unfinished lethal search may draw on a 1.5 s pool per NPC turn
    // (not per decision); none once lethal is done, when implausible, into the hard deadline reserve, or under Nozdormu.
    private sealed class PoolRig
    {
        internal double Now; internal int Acted; internal readonly int Actions;
        internal readonly List<bool> LethalDone = new List<bool>(); internal readonly List<double> ActedAt = new List<double>();
        internal readonly List<string> Log = new List<string>();
        internal readonly NpcTurnRunner Runner; internal SteppedJob Lethal;
        internal readonly List<string> Stops = new List<string>();
        internal PoolRig(NpcProfile profile, int actions, int lethalNodes, bool plausible, Func<PoolRig, double> deadlineLeft = null, double nodeCost = 2.5, bool finds = false)
        {
            Actions = actions;
            var game = new SabberStoneCore.Model.Game(new GameConfig { Player1HeroClass = CardClass.WARRIOR, Player2HeroClass = CardClass.WARRIOR });
            var end = BotAction.From(EndTurnTask.Any(game.Player2));
            Runner = new NpcTurnRunner(profile, "late-pool", () => Now, () => Acted < Actions,
                () => new GoldenContext(2, Acted, 71, profile),
                ctx => new LethalFirstJob(end, Lethal = new SteppedJob(() => Now += nodeCost, lethalNodes), () => Now += 1, plausible, finds),
                reason => { LethalDone.Add(Lethal.IsDone); return new GoldenDecision(end, 0, 0, 0, "Clock", reason, null, "fallback"); },
                decision => { ActedAt.Add(Now); Stops.Add(decision.Stop); Acted++; }, () => true, Log.Add,
                turnDeadlineLeft: deadlineLeft == null ? null : (Func<double>)(() => deadlineLeft(this)));
        }
        internal void Turn(double wallBefore)
        {
            Runner.Start(); Now += wallBefore;
            for (int i = 0; Runner.Active && i < 100000; i++) { Now += 30; Runner.Tick(); }
        }
    }
    private static void LateLethalPool()
    {
        var shortGuard = WithLiveBudget(NpcCatalog.All[0], 45, 1);
        double nominal = NpcTurnRunner.LateDecisionMilliseconds - 100, pool = NpcTurnRunner.LateLethalPoolMilliseconds;
        // 400 nodes x 2.5 ms = 1 s of lethal: found inside nominal + pool; only the extension spends the pool.
        var found = new PoolRig(shortGuard, 1, 400, true); found.Turn(2000);
        Check(found.Acted == 1 && found.LethalDone.SequenceEqual(new[] { true }) && found.Runner.LateExtendedDecisions == 1
            && Math.Abs(found.Runner.LatePoolSpentMilliseconds - (found.Runner.SearchMilliseconds - nominal)) < 1e-6
            && found.Runner.SearchMilliseconds <= 1000 + 3.5 && found.Log.Any(l => l.Contains(" latePool=8")),
            "late pool did not finish a plausible lethal: " + found.Runner.SearchMilliseconds + " pool=" + found.Runner.LatePoolSpentMilliseconds);
        // Per turn, not per decision: the second decision only gets what is left, the third none; a new turn refills it.
        var turn = new PoolRig(shortGuard, 3, 400, true); turn.Turn(2000);
        Check(turn.Acted == 3 && turn.LethalDone.SequenceEqual(new[] { true, false, false }) && turn.Runner.LateExtendedDecisions == 2
            && Math.Abs(turn.Runner.LatePoolSpentMilliseconds - pool) < 3.5 && turn.Runner.SearchMilliseconds <= 3 * nominal + pool + 3 * 3.5,
            "late pool is not per turn: done=" + string.Join(",", turn.LethalDone) + " pool=" + turn.Runner.LatePoolSpentMilliseconds
            + " search=" + turn.Runner.SearchMilliseconds);
        turn.Acted = 0; turn.LethalDone.Clear(); turn.Turn(2000);
        Check(turn.Acted == 3 && turn.LethalDone.First() && turn.Runner.LatePoolSpentMilliseconds <= pool + 3.5, "late pool not reset by Start");
        // Implausible lethal, or lethal already finished (None), gets the nominal late slice only.
        var implausible = new PoolRig(shortGuard, 1, 400, false); implausible.Turn(2000);
        var none = new PoolRig(shortGuard, 1, 20, true); none.Turn(2000);
        Check(!implausible.LethalDone[0] && implausible.Runner.SearchMilliseconds <= nominal + 3.5 && implausible.Runner.LateExtendedDecisions == 0,
            "implausible lethal extended: " + implausible.Runner.SearchMilliseconds);
        Check(none.LethalDone[0] && none.Runner.SearchMilliseconds <= nominal + 3.5 && none.Runner.LatePoolSpentMilliseconds == 0,
            "finished lethal still spent the pool: " + none.Runner.SearchMilliseconds);
        // Before the late regime (a long nominal window) the pool is not used.
        var early = new PoolRig(WithLiveBudget(NpcCatalog.All[0], 45, 55), 1, 400, true); early.Turn(0);
        Check(early.LethalDone[0] && early.Runner.LatePoolSpentMilliseconds == 0, "pool spent outside the late regime");
        // Nozdormu (15 s deadline binds before the 55 s guard): unchanged, no extension.
        var elite = WithLiveBudget(NpcCatalog.All[0], 45, 55);
        var nozdormu = new PoolRig(elite, 1, 400, true, r => 15000 - r.Now); nozdormu.Turn(10500);
        Check(!nozdormu.LethalDone[0] && nozdormu.Runner.LateExtendedDecisions == 0 && nozdormu.Runner.SearchMilliseconds <= nominal + 3.5,
            "Nozdormu turn extended: " + nozdormu.Runner.SearchMilliseconds);
        // 75 s rope: past the 55 s guard the pool applies, but never into the 5 s hard-deadline reserve.
        var rope = new PoolRig(elite, 1, 400, true, r => 75000 - r.Now); rope.Turn(56000);
        Check(rope.LethalDone[0] && rope.ActedAt[0] < 70000, "rope turn: done=" + rope.LethalDone[0] + " at " + rope.ActedAt[0]);
        var reserve = new PoolRig(elite, 1, 400, true, r => 75000 - r.Now); reserve.Turn(69300);
        Check(!reserve.LethalDone[0] && reserve.ActedAt[0] <= 70000 + 80 && reserve.Runner.LateExtendedDecisions == 1,
            "extension crossed the hard deadline reserve: done=" + reserve.LethalDone[0] + " at " + reserve.ActedAt[0]);

        // Before the guard the pool is never used, even when the turn search budget leaves a decision under 1.5 s.
        var budgetLate = new PoolRig(WithLiveBudget(NpcCatalog.All[0], .4, 55), 1, 400, true); budgetLate.Turn(0);
        Check(!budgetLate.LethalDone[0] && budgetLate.Runner.LateExtendedDecisions == 0 && budgetLate.Runner.SearchMilliseconds <= 400,
            "pool used before the wall guard: " + budgetLate.Runner.SearchMilliseconds);
        // A lethal proven during an extension is played as a lethal, not logged as a clock cut.
        var proven = new PoolRig(shortGuard, 1, 400, true, finds: true); proven.Turn(2000);
        Check(proven.Acted == 1 && proven.LethalDone.Count == 0 && proven.Stops.SequenceEqual(new[] { "Terminal" }) && !proven.Runner.ClockCut
            && proven.Runner.ClockCuts == 0 && proven.Runner.LateExtendedDecisions == 1 && !proven.Log.Any(l => l.Contains("clock-cut=1")),
            "lethal found in an extension was a clock cut: " + string.Join(",", proven.Stops) + " cuts=" + proven.Runner.ClockCuts);
        // An extension interrupted by a human choice (Cancel .. Resume) still spends the pool.
        var interrupted = new PoolRig(shortGuard, 2, 800, true); interrupted.Runner.Start(); interrupted.Now += 2000;
        for (int i = 0; interrupted.Runner.Active && interrupted.Runner.SearchMilliseconds < nominal + 600 && i < 100000; i++)
        { interrupted.Now += 30; interrupted.Runner.Tick(); }
        double before = interrupted.Runner.SearchMilliseconds;
        interrupted.Runner.Cancel();
        Check(interrupted.Runner.LatePoolSpentMilliseconds >= before - nominal - 1 && interrupted.Runner.LateExtendedDecisions == 1,
            "interrupted extension not charged: pool=" + interrupted.Runner.LatePoolSpentMilliseconds + " search=" + before);
        interrupted.Now += 5000; interrupted.Runner.Resume();
        for (int i = 0; interrupted.Runner.Active && i < 100000; i++) { interrupted.Now += 30; interrupted.Runner.Tick(); }
        Check(interrupted.Runner.LatePoolSpentMilliseconds <= pool + 3.5 && interrupted.Runner.SearchMilliseconds <= 3 * nominal + pool + 3 * 3.5,
            "resumed decision refilled the pool: pool=" + interrupted.Runner.LatePoolSpentMilliseconds + " search=" + interrupted.Runner.SearchMilliseconds);

        // Background workers get the same extended deadline as the owner (never longer), only for a plausible lethal.
        foreach (bool plausible in new[] { false, true })
        {
            double now = 0; int acted = 0; DeadlineJob active = null;
            var game = new SabberStoneCore.Model.Game(new GameConfig { Player1HeroClass = CardClass.WARRIOR, Player2HeroClass = CardClass.WARRIOR });
            var end = BotAction.From(EndTurnTask.Any(game.Player2));
            var runner = new NpcTurnRunner(shortGuard, "pool-deadline", () => now, () => acted < 1, () => new GoldenContext(2, acted, 71, shortGuard),
                ctx => active = new DeadlineJob(end, () => now += 10, plausible), reason => throw new Exception("fallback " + reason),
                decision => acted++, () => true);
            runner.Start(); now = 2000;
            for (int i = 0; runner.Active && i < 1000; i++) { now += 10; runner.Tick(); }
            double limit = plausible ? nominal + pool : nominal;
            Check(acted == 1 && active.Stopped && active.Window > limit - 30 && active.Window <= limit && runner.SearchMilliseconds <= limit + 10,
                "worker deadline (plausible=" + plausible + "): window=" + active.Window + " search=" + runner.SearchMilliseconds);
        }

        // Harness comparison switch: the pre-2026-10-27 per-decision floor gives every late decision ~1.4 s.
        try
        {
            GoldenAblation.LateLethal = GoldenAblation.LateLethalTiming.DecisionFloor;
            // 400 nodes x 5 ms: lethal never finishes inside the floor (the lethal scheduler holds 500 nodes).
            var floor = new PoolRig(shortGuard, 3, 400, true, null, 5); floor.Turn(2000);
            Check(floor.Acted == 3 && floor.Runner.SearchMilliseconds >= 3 * 1395 && floor.Runner.SearchMilliseconds <= 3 * 1406,
                "legacy floor: " + floor.Runner.SearchMilliseconds);
            GoldenAblation.LateLethal = GoldenAblation.LateLethalTiming.SharedDeadline;
            var shared = new PoolRig(shortGuard, 1, 400, true); shared.Turn(2000);
            Check(!shared.LethalDone[0] && shared.Runner.SearchMilliseconds <= nominal + 3.5, "shared deadline variant extended");
        }
        finally { GoldenAblation.Reset(); }
    }
    // Deck parallel lethal: worker wall between frames is charged only while workers run. Workers finish 100 ms in; the
    // planner then needs 1000 ms of 30 ms slices separated by 30 ms frames (~2 s wall). The 1257a643 rule charged it all.
    private static void WorkerWallChargedWhileRunning()
    {
        foreach (var timing in new[] { GoldenAblation.LateLethalTiming.Shipped, GoldenAblation.LateLethalTiming.SharedDeadline })
        {
            try
            {
                GoldenAblation.LateLethal = timing;
                double now = 0; int acted = 0;
                var profile = NpcCatalog.All[0];
                var game = new SabberStoneCore.Model.Game(new GameConfig { Player1HeroClass = CardClass.WARRIOR, Player2HeroClass = CardClass.WARRIOR });
                var end = BotAction.From(EndTurnTask.Any(game.Player2));
                WorkerJob job = null;
                var runner = new NpcTurnRunner(profile, "worker-wall", () => now, () => acted < 1, () => new GoldenContext(2, acted, 71, profile),
                    ctx => job = new WorkerJob(end, () => now, () => now += 1, 1000, 100), reason => throw new Exception("fallback " + reason),
                    decision => acted++, () => true);
                runner.Start();
                for (int i = 0; runner.Active && i < 100000; i++) { now += 30; runner.Tick(); }
                bool shipped = timing == GoldenAblation.LateLethalTiming.Shipped;
                // Shipped: the planner's 1000 ms of slices plus at least the frame gaps while the workers ran (>= 2 x 30 ms).
                Check(acted == 1 && !runner.ClockCut && (shipped ? runner.SearchMilliseconds >= 1000 + 2 * 30 && runner.SearchMilliseconds < 1000 + 4 * 30
                    : runner.SearchMilliseconds > 1800),
                    "worker wall charging (" + timing + "): search=" + runner.SearchMilliseconds + " think wall=" + runner.ThinkWallMilliseconds);
            }
            finally { GoldenAblation.Reset(); }
        }
    }
    // Deck parallel lethal through the world decorators (GuardedSkilledPilot > SkilledPilot): the runner must see the
    // background search, wait for running workers and give them its deadline. Before forwarding, each runner step on a
    // parked search cost a turn node, one slice burned the turn's node budget and later decisions fell to "turn-nodes".
    private static void WrappedSkillPilotWaitsForWorkers()
    {
        var profile = WithLiveBudget(NpcCatalog.All[0], 5, 0);
        var game = new SabberStoneCore.Model.Game(new GameConfig { Player1HeroClass = CardClass.WARRIOR, Player2HeroClass = CardClass.WARRIOR,
            Player1Deck = Enumerable.Repeat(Cards.FromId("CS2_182"), 30).ToList(), Player2Deck = Enumerable.Repeat(Cards.FromId("CS2_182"), 30).ToList(),
            StartPlayer = 2, SkipMulligan = true, Shuffle = false });
        game.StartGame();
        var view = FairBotState.Create(game, 2, 7, DeckStyle.Tempo);
        var end = BotAction.From(EndTurnTask.Any(game.Player2));
        double now = 0; int acted = 0; var fallbacks = new List<string>(); var stops = new List<string>(); var log = new List<string>();
        var jobs = new List<ParkedJob>();
        var inner = new ParkedPilot(() => { var j = new ParkedJob(end, () => now, () => now += 1, 100, 300); jobs.Add(j); return j; });
        var perfect = new SkillProfile("test", 1, 0, 1, profile.Budget, 0, 1, 1, new MistakeRule[0]);
        var wrapped = new GuardedSkilledPilot("npc.test", new SkilledPilot(inner, null, perfect, 1), inner);
        var first = wrapped.Begin(view, new GoldenContext(2, 0, 71, profile));
        Check(first is INpcBackgroundSearch b && b.BackgroundClock && first is INpcLethalBound bound && bound.LethalPlausible,
            "decorated job hides the background search or lethal bound");
        jobs.Clear();
        var runner = new NpcTurnRunner(profile, "wrapped-workers", () => now, () => acted < 3, () => new GoldenContext(2, acted, 71, profile),
            ctx => wrapped.Begin(view, ctx), reason => { fallbacks.Add(reason); return new GoldenDecision(end, 0, 0, 0, "Clock", reason, null, "fallback"); },
            decision => { stops.Add(decision.Stop); acted++; }, () => true, log.Add, turnNodes: 2000);
        runner.Start();
        for (int i = 0; runner.Active && i < 100000; i++) { now += 30; runner.Tick(); }
        Check(acted == 3 && fallbacks.Count == 0 && stops.All(x => x == "Nodes") && runner.TurnSearchNodes <= 3 * 100 + 10,
            "decorated decisions burned the turn budget: nodes=" + runner.TurnSearchNodes + " stops=" + string.Join(",", stops)
            + " fallbacks=" + string.Join(",", fallbacks));
        Check(jobs.Count == 3 && jobs.All(j => j.Limit > 0 && j.Limit <= NpcTurnRunner.TurnSearchMilliseconds) && log.Count(l => l.Contains("lethalWorkers=2")) == 3,
            "decorated workers got no runner deadline: " + string.Join(",", jobs.Select(j => j.Limit)));
    }
    private sealed class ParkedPilot : IFrameSlicedGoldenPilot
    {
        private readonly Func<IGoldenDecisionJob> next;
        internal ParkedPilot(Func<IGoldenDecisionJob> next) { this.next = next; }
        public IGoldenDecisionJob Begin(FairBotState view, GoldenContext context) => next();
        public GoldenDecision Decide(FairBotState view, GoldenContext ctx) => throw new NotSupportedException();
        public IReadOnlyList<int> Mulligan(IGoldenMulliganView view, GoldenContext ctx) => new int[0];
    }
    // Like GoldenDecisionJob with parallel lethal: the planner finishes first, then StepNode parks (returns without
    // progress) until the workers finish; a search stopped by nodes before any planner node reports "turn-nodes".
    private sealed class ParkedJob : IGoldenDecisionJob, INpcBackgroundSearch, INpcSearchContinuation, INpcLethalBound
    {
        private readonly BotAction action; private readonly Func<double> clock; private readonly Action step;
        private readonly int plannerNodes; private readonly double runFor; private double started = -1; private int planned; private bool stopped;
        internal double Limit = -1;
        internal ParkedJob(BotAction action, Func<double> clock, Action step, int plannerNodes, double runFor)
        { this.action = action; this.clock = clock; this.step = step; this.plannerNodes = plannerNodes; this.runFor = runFor; }
        public bool LethalPlausible => true;
        public int BackgroundNodes => 0;
        public bool Waiting => BackgroundRunning && planned >= plannerNodes;
        public bool BackgroundClock => true;
        public bool BackgroundRunning => !stopped && (started < 0 || clock() - started < runFor);
        public void LimitBackground(double milliseconds) { Limit = milliseconds; }
        public void PollBackground() { if (started < 0) started = clock(); }
        public void StopBackground() { stopped = true; }
        public bool IsDone => planned >= plannerNodes && !BackgroundRunning;
        public GoldenDecision Result => new GoldenDecision(action, 0, planned, 1, "Nodes", null, null);
        public string LethalResult => BackgroundRunning ? "incomplete" : "none";
        public bool PlanReused => false;
        public void StepNode() { if (started < 0) started = clock(); if (planned < plannerNodes) { planned++; step(); } }
        public GoldenDecision StopSearch(SearchStop stop)
        {
            StopBackground();
            return planned == 0 ? new GoldenDecision(action, 0, 0, 0, stop.ToString(), "turn-nodes", null, "fallback")
                : new GoldenDecision(action, 0, planned, 1, stop.ToString(), null, null);
        }
    }
    private sealed class WorkerJob : IGoldenDecisionJob, INpcBackgroundSearch
    {
        private readonly BotAction action; private readonly Func<double> clock; private readonly Action step;
        private readonly int plannerNodes; private readonly double runFor; private double started = -1; private int planned;
        internal WorkerJob(BotAction action, Func<double> clock, Action step, int plannerNodes, double runFor)
        { this.action = action; this.clock = clock; this.step = step; this.plannerNodes = plannerNodes; this.runFor = runFor; }
        public int BackgroundNodes => 0;
        public bool Waiting => BackgroundRunning && planned >= plannerNodes;
        public bool BackgroundClock => true;
        public bool BackgroundRunning => started < 0 || clock() - started < runFor;
        public void LimitBackground(double milliseconds) { }
        public void PollBackground() { if (started < 0) started = clock(); }
        public void StopBackground() { }
        public bool IsDone => planned >= plannerNodes && !BackgroundRunning;
        public GoldenDecision Result => new GoldenDecision(action, 0, planned, 1, "Nodes", null, null);
        public string LethalResult => "none";
        public bool PlanReused => false;
        public void StepNode() { if (started < 0) started = clock(); if (planned < plannerNodes) { planned++; step(); } }
    }
    private sealed class DeadlineJob : IGoldenDecisionJob, INpcBackgroundSearch, INpcSearchContinuation, INpcLethalBound
    {
        private readonly BotAction action; private readonly Action advance;
        internal double Window; internal bool Stopped;
        internal DeadlineJob(BotAction action, Action advance, bool plausible = false) { this.action = action; this.advance = advance; LethalPlausible = plausible; }
        public bool LethalPlausible { get; }
        public int BackgroundNodes { get; private set; }
        public bool Waiting => !Stopped;
        public bool BackgroundClock => true;
        public bool BackgroundRunning => !Stopped;
        public void LimitBackground(double milliseconds) { Window = milliseconds; }
        public void PollBackground() { BackgroundNodes++; advance(); }
        public void StopBackground() { Stopped = true; }
        public bool IsDone => Stopped;
        public GoldenDecision Result => new GoldenDecision(action, 0, BackgroundNodes, 1, "Clock", null, null);
        public string LethalResult => "incomplete";
        public bool PlanReused => false;
        public void StepNode() { advance(); }
        public GoldenDecision StopSearch(SearchStop stop) { StopBackground(); return Result; }
    }
    private sealed class SteppedJob : INodeJob
    {
        private readonly Action step; private readonly int count; private int nodes;
        internal SteppedJob(Action step, int count) { this.step = step; this.count = count; }
        public bool IsDone => nodes >= count;
        public void StepNode() { nodes++; step(); }
    }
    // Lethal search first (INpcLethalSearch), then a planner that never finishes on its own.
    // finds: a finished lethal search is a proven lethal; the next step completes the decision with it.
    private sealed class LethalFirstJob : IGoldenDecisionJob, INpcLethalSearch, INpcLethalBound
    {
        private readonly BotAction action; private readonly Action step; private readonly bool finds;
        internal LethalFirstJob(BotAction action, INodeJob lethal, Action step, bool plausible = false, bool finds = false)
        { this.action = action; LethalSearch = lethal; this.step = step; LethalPlausible = plausible; this.finds = finds; }
        public bool LethalPlausible { get; }
        public INodeJob LethalSearch { get; }
        public bool IsDone { get; private set; }
        public GoldenDecision Result => IsDone ? new GoldenDecision(action, 1000000, 1, 1, "Terminal", null, null) : null;
        public string LethalResult => LethalSearch.IsDone ? finds ? "found" : "none" : "incomplete";
        public bool PlanReused => false;
        public void StepNode() { if (finds && LethalSearch.IsDone) IsDone = true; else step(); }
    }

    private static void SearchClockBoundary()
    {
        Check(NpcTurnRunner.TurnSearchMilliseconds == 5000, "turn search limit changed");
        Check(NpcCatalog.All.All(p => p.Budget.TurnNodes == 28000), "golden turn budget changed");
        var rig = new Rig(WithLiveBudget(NpcCatalog.All[0], 5, 0)) { NodeCost = 1000 };
        var totals = new List<double>();
        for (int i = 0; rig.Actions.Count < 5 && i < 400; i++)
        {
            int before = rig.Actions.Count; rig.Now += 10000; rig.Runner.Tick();
            if (rig.Actions.Count != before) totals.Add(rig.Runner.SearchMilliseconds);
        }
        // The 5 s turn budget, then the 300 ms late searches (each 1 s node overshoots it).
        Check(totals.Take(5).SequenceEqual(new double[] { 5000, 6000, 7000, 8000, 9000 }), "turn clock: " + string.Join(",", totals));
        Check(rig.Runner.ClockCuts == 5 && rig.Fallbacks.All(f => f == "clock-cut"), "clock cuts per decision");
        var fast = new Rig(WithLiveBudget(NpcCatalog.All[0], 5, 0)) { NodeCost = 285 };
        for (int i = 0; fast.Actions.Count < 2 && i < 400; i++) { fast.Now += 10000; fast.Runner.Tick(); }
        Check(fast.Actions.Count == 2 && !fast.Runner.ClockCut && fast.Fallbacks.Count == 0 && fast.Runner.SearchMilliseconds == 3990,
            "two 2 s searches are within the turn budget");
    }

    // Before the planner starts the runner sizes its node allowance from the measured node rate, so searches finish
    // by nodes inside the clock; later decisions shrink as the turn budget runs down. No cut, no fallback.
    private static void LivePlanNodeCap()
    {
        var profile = WithLiveBudget(NpcCatalog.All[0], 5, 0); double now = 0; int acted = 0; var caps = new List<int>(); var log = new List<string>();
        var game = new SabberStoneCore.Model.Game(new GameConfig { Player1HeroClass = CardClass.WARRIOR, Player2HeroClass = CardClass.WARRIOR });
        var action = BotAction.From(EndTurnTask.Any(game.Player2));
        var runner = new NpcTurnRunner(profile, "plan-cap", () => now, () => acted < 6,
            () => new GoldenContext(2, acted, 71, profile),
            ctx => new CapJob(action, () => now += 1, caps),
            reason => throw new Exception("fallback " + reason),
            decision => { Check(decision.Stop == "Nodes", "capped decision stop"); acted++; }, () => true, log.Add);
        runner.Start();
        for (int i = 0; runner.Active && i < 100000; i++) { now += 16; runner.Tick(); }
        Check(!runner.Active && acted == 6 && !runner.ClockCut && runner.ClockCuts == 0, "capped searches were clock-cut");
        // Rate 1 node/ms: 0.8 x (5000 - 30 - 1000 reserve), then 0.8 x what is left of the turn, then the late floor.
        Check(caps.Count == 6 && caps[0] == 3176 && caps[1] == 1411 && caps[2] == 258 && caps.Skip(3).All(c => c == 216),
            "plan caps " + string.Join(",", caps));
        Check(runner.CappedDecisions == 6 && Math.Abs(runner.NodeRate - 1) < 1e-9, "node rate " + runner.NodeRate);
        Check(log.Any(line => line.Contains(" turn-summary ") && line.Contains("cappedDecisions=6") && line.Contains("clockCut=0")),
            "turn summary omitted caps");
        // A fast client (2.5 nodes/ms) gets the full plan budget on its first decision.
        now = 0; acted = 0; caps.Clear();
        var quick = new NpcTurnRunner(profile, "plan-cap-fast", () => now, () => acted < 1,
            () => new GoldenContext(2, acted, 71, profile), ctx => new CapJob(action, () => now += .4, caps),
            reason => throw new Exception("fallback " + reason), decision => acted++, () => true);
        quick.Start();
        for (int i = 0; quick.Active && i < 100000; i++) { now += 16; quick.Tick(); }
        Check(caps.Count == 1 && caps[0] >= profile.Budget.PlanNodes && quick.CappedDecisions == 0, "fast client cap " + string.Join(",", caps));

        // Node-budget path: a GoldenDecisionJob without a live cap searches exactly as before; a cap bounds the planner.
        var deck = Enumerable.Repeat(Cards.FromId("CS2_182"), 30).ToList();
        var real = new SabberStoneCore.Model.Game(new GameConfig { Player1HeroClass = CardClass.WARRIOR, Player2HeroClass = CardClass.WARRIOR,
            Player1Deck = deck, Player2Deck = deck.ToList(), StartPlayer = 2, SkipMulligan = true, Shuffle = false });
        real.StartGame();
        Func<Func<int>, GoldenDecision> decide = cap => {
            var pilot = new GoldenPilot(profile);
            var job = (GoldenDecisionJob)pilot.Begin(pilot.Options.FairViewFactory(real, 2, 7, DeckStyle.Tempo), new GoldenContext(real.Turn, 1, 7, profile));
            if (cap != null) job.CapPlanNodes(cap);
            for (int i = 0; !job.IsDone && i < 100000; i++) job.StepNode();
            return job.Result;
        };
        GoldenDecision plain = decide(null), again = decide(null), uncapped = decide(() => -1), capped = decide(() => 40);
        Check(plain.Nodes == again.Nodes && plain.Action.Equals(again.Action) && uncapped.Nodes == plain.Nodes
            && uncapped.Action.Equals(plain.Action), "uncapped golden decision changed");
        Check(capped.Nodes < plain.Nodes && capped.Nodes <= 40 + profile.Budget.LethalNodes + 2, "live cap ignored: " + capped.Nodes + " vs " + plain.Nodes);
    }
    // Idle board: 30 ms of search per frame, more while the rest of the frame keeps 25 fps; animating board: 10 ms.
    private static void AdaptiveSlices()
    {
        var slow = new SliceRig(true, 60); var fast = new SliceRig(true, 5); var zero = new SliceRig(true, 0); var busy = new SliceRig(false, 5);
        Check(slow.Slices.Skip(1).All(x => x == 30) && slow.Slices[0] == 30, "slow idle slices " + string.Join(",", slow.Slices));
        Check(fast.Slices[0] == 30 && fast.Slices.Skip(2).All(x => x == 35), "fast idle slices " + string.Join(",", fast.Slices));
        Check(zero.Slices.Skip(2).All(x => x == 40), "max idle slice " + string.Join(",", zero.Slices));
        Check(busy.Slices.All(x => x == 10), "animating slices " + string.Join(",", busy.Slices));
        Check(slow.Log.Any(line => line.Contains("msPerFrame=") && line.Contains("frameOtherMs=60.0")), "frame telemetry missing");
    }
    // One long search (1 ms per node, 400 nodes) with a fixed non-search frame time between ticks.
    private sealed class SliceRig
    {
        internal readonly List<double> Slices = new List<double>();
        internal readonly List<string> Log = new List<string>();
        internal SliceRig(bool idle, double other)
        {
            var profile = WithLiveBudget(NpcCatalog.All[0], 5, 0); double now = 0; int acted = 0;
            var game = new SabberStoneCore.Model.Game(new GameConfig { Player1HeroClass = CardClass.MAGE, Player2HeroClass = CardClass.MAGE });
            var action = BotAction.From(EndTurnTask.Any(game.Player2));
            var runner = new NpcTurnRunner(profile, "slices", () => now, () => acted < 1, () => new GoldenContext(2, acted, 71, profile),
                ctx => new CapJob(action, () => now += 1, new List<int>(), 400), reason => throw new Exception("fallback " + reason),
                decision => acted++, () => idle, Log.Add);
            runner.Start();
            while (runner.Active && runner.State != NpcTurnState.Thinking) { now += 16; runner.Tick(); }
            while (runner.Active && Slices.Count < 50)
            {
                double before = runner.SearchMilliseconds; runner.Tick();
                if (runner.SearchMilliseconds > before && runner.State == NpcTurnState.Thinking) Slices.Add(runner.SearchMilliseconds - before);
                now += runner.State == NpcTurnState.Thinking ? other : 16;
            }
        }
    }
    // Every decision line carries heap and deepest-line telemetry; one crossing NpcDecisionCost logs one WARNING line.
    // A real golden decision reports the deepest line its searches built.
    private static void DecisionCostLog()
    {
        var profile = WithLiveBudget(NpcCatalog.All[0], 5, 0); double now = 0; int acted = 0; var log = new List<string>();
        var game = new SabberStoneCore.Model.Game(new GameConfig { Player1HeroClass = CardClass.WARRIOR, Player2HeroClass = CardClass.WARRIOR });
        var action = BotAction.From(EndTurnTask.Any(game.Player2));
        var runner = new NpcTurnRunner(profile, "decision-cost", () => now, () => acted < 2,
            () => new GoldenContext(2, acted, 71, profile), ctx => new DepthJob(action, acted == 0 ? NpcDecisionCost.OutlierDepth + 2 : 3),
            reason => throw new Exception("fallback " + reason), decision => acted++, () => true, log.Add);
        runner.Start();
        for (int i = 0; runner.Active && i < 100000; i++) { now += 16; runner.Tick(); }
        var decisions = log.Where(l => l.Contains(" action=") && !l.Contains(" WARNING ")).ToArray();
        var warnings = log.Where(l => l.Contains(" WARNING decision-cost=")).ToArray();
        Check(acted == 2 && decisions.Length == 2 && decisions.All(l => l.Contains(" heapMB=") && l.Contains(" heapGrowthMB=")), "decision cost fields: " + string.Join(" | ", log));
        Check(decisions[0].Contains(" deepest=50") && decisions[1].Contains(" deepest=3"), "decision deepest: " + string.Join(" | ", decisions));
        Check(warnings.Length == 1 && warnings[0].Contains("decision-cost=depth turn=2 turnDecision=1 ") && warnings[0].Contains(" deepest=50 "),
            "decision cost warning: " + string.Join(" | ", warnings));

        var deck = Enumerable.Repeat(Cards.FromId("CS2_182"), 30).ToList();
        var real = new SabberStoneCore.Model.Game(new GameConfig { Player1HeroClass = CardClass.WARRIOR, Player2HeroClass = CardClass.WARRIOR,
            Player1Deck = deck, Player2Deck = deck.ToList(), StartPlayer = 2, SkipMulligan = true, Shuffle = false });
        real.StartGame();
        var pilot = new GoldenPilot(profile);
        var job = (GoldenDecisionJob)pilot.Begin(pilot.Options.FairViewFactory(real, 2, 7, DeckStyle.Tempo), new GoldenContext(real.Turn, 1, 7, profile));
        while (!job.IsDone) job.StepNode();
        Check(job.Deepest > 0 && pilot.LastDeepest == job.Deepest && job.Deepest < NpcDecisionCost.OutlierDepth, "golden deepest " + job.Deepest + "/" + pilot.LastDeepest);
    }
    private sealed class DepthJob : IGoldenDecisionJob, INpcSearchDepth
    {
        private readonly BotAction action;
        internal DepthJob(BotAction action, int deepest) { this.action = action; Deepest = deepest; }
        public int Deepest { get; }
        public bool IsDone { get; private set; }
        public GoldenDecision Result { get; private set; }
        public string LethalResult => "none";
        public bool PlanReused => false;
        public void StepNode() { IsDone = true; Result = new GoldenDecision(action, 0, 1, 1, "Exhausted", null, null); }
    }

    private sealed class CapJob : IGoldenDecisionJob, INpcPlanNodeCap
    {
        private readonly BotAction action; private readonly Action step; private readonly List<int> caps;
        private Func<int> cap; private int nodes, allowance = -1; private readonly int uncapped;
        private readonly int before;
        internal CapJob(BotAction action, Action step, List<int> caps, int uncapped = 5000, int before = 30)
        { this.action = action; this.step = step; this.caps = caps; this.uncapped = uncapped; this.before = before; }
        public void CapPlanNodes(Func<int> cap) { this.cap = cap; }
        public bool IsDone { get; private set; }
        public GoldenDecision Result { get; private set; }
        public string LethalResult => "none";
        public bool PlanReused => false;
        // `before` (30) lethal-like nodes, then the planner starts and asks for its allowance (uncapped: 5000 nodes).
        public void StepNode()
        {
            nodes++; step();
            if (nodes == before) { allowance = cap?.Invoke() ?? -1; caps.Add(allowance); if (allowance < 0 || allowance > uncapped) allowance = uncapped; }
            if (allowance >= 0 && nodes >= before + allowance) { IsDone = true; Result = new GoldenDecision(action, 0, nodes, 1, "Nodes", null, null); }
        }
    }

    private static void ClockCutUsesContinuations()
    {
        var profile = WithLiveBudget(NpcCatalog.All[0], 5, 0); double now = 0; int acted = 0, expanded = 0, stopped = 0, fallback = 0;
        var game = new SabberStoneCore.Model.Game(new GameConfig { Player1HeroClass = CardClass.WARRIOR, Player2HeroClass = CardClass.WARRIOR });
        var action = BotAction.From(EndTurnTask.Any(game.Player2));
        var runner = new NpcTurnRunner(profile, "cut-plan", () => now, () => acted < 3,
            () => new GoldenContext(2, acted, 71, profile),
            ctx => new ContinuationJob(action, () => { expanded++; now += 30000; }, () => stopped++),
            reason => { fallback++; throw new Exception("discarded searched continuation"); },
            decision => { Check(decision.Stop == "Clock" && decision.FallbackReason == null, "cut plan trace"); acted++; }, () => true);
        runner.Start(); runner.RunSynchronously();
        Check(runner.ClockCut && runner.ClockCuts == 3 && acted == 3 && stopped == 3 && expanded == 3 && fallback == 0,
            "each cut decision must take the searched continuation, never the fallback");
        now = 0; acted = 0; fallback = 0;
        var fallbackRunner = new NpcTurnRunner(profile, "empty-cut", () => now, () => acted < 1,
            () => new GoldenContext(2, 1, 7, profile),
            ctx => new ContinuationJob(action, () => now += 30000, () => { }, true),
            reason => { fallback++; return new GoldenDecision(action, 0, 0, 0, "Clock", reason, null, "fallback"); },
            decision => acted++, () => true);
        fallbackRunner.Start(); fallbackRunner.RunSynchronously();
        Check(fallback == 1 && acted == 1, "empty clock-cut continuation uses host safe fallback");
    }
    private sealed class ContinuationJob : IGoldenDecisionJob, INpcSearchContinuation
    {
        private readonly BotAction action;
        private readonly Action expand, stop; private readonly bool empty;
        internal ContinuationJob(BotAction action, Action expand, Action stop, bool empty = false) { this.action = action; this.expand = expand; this.stop = stop; this.empty = empty; }
        public bool IsDone { get; private set; }
        public GoldenDecision Result { get; private set; }
        public string LethalResult => "incomplete";
        public bool PlanReused => true;
        public void StepNode() { expand(); }
        public GoldenDecision StopSearch(SearchStop reason)
        { stop(); IsDone = true; return Result = new GoldenDecision(action, 0, 1, 1, reason.ToString(), empty ? "clock-cut" : null, null, empty ? "fallback" : "search"); }
    }

    private static void ReachIdleWait(Rig rig)
    {
        for (int i = 0; rig.Runner.State != NpcTurnState.WaitForIdle && i < 1000; i++)
        { rig.Now += 10; rig.Runner.Tick(); }
        Check(rig.Runner.State == NpcTurnState.WaitForIdle, "runner never checked idle");
    }

    private static void BusyIdleWaitsPerAction()
    {
        var rig = new Rig(WithLiveBudget(NpcCatalog.All[0], 5, 0)) { Idle = false, NodeCost = 0, Busy = "big-card" };
        for (int action = 0; action < 3; action++)
        {
            ReachIdleWait(rig);
            Check(rig.Actions.Count == action, "acted before checking idle");
            double started = rig.Now;
            rig.Now = started + NpcTurnRunner.IdleWaitMilliseconds - 1; rig.Runner.Tick();
            Check(rig.Actions.Count == action && rig.Runner.State == NpcTurnState.WaitForIdle,
                "busy client did not delay action for four seconds");
            rig.Now = started + NpcTurnRunner.IdleWaitMilliseconds; rig.Runner.Tick();
            Check(rig.Actions.Count == action + 1 && rig.Runner.IdleTimedOut,
                "busy client delayed action beyond four seconds");
            Check(rig.Log.Count(line => line.Contains("idle-timeout")) == action + 1,
                "action timeout not logged once");
            Check(rig.Log.Last(line => line.Contains("idle-timeout")).EndsWith(" busy=big-card", StringComparison.Ordinal),
                "timeout must name the busy native condition");
            Check(rig.Runner.IdleTimeouts == action + 1 && rig.Runner.IdleWaits == 0, "timeout accounting");
        }
    }

    // Live 2026-10-25 target: on a settled board the idle wait ends on the first tick, so the turn's wall time is the
    // personality pacing (PreTurn/Action pauses) plus search, nothing else; the turn summary line reports it.
    private static void IdleBoardHasNoWaitOverhead()
    {
        foreach (var profile in NpcCatalog.All)
        {
            var rig = new Rig(profile) { NodeCost = 0 };
            double frame = 16;
            rig.Run(false, frame);
            var runner = rig.Runner;
            Check(runner.IdleTimeouts == 0 && runner.IdleWaits == rig.Actions.Count
                && runner.IdleWaitedMilliseconds <= frame * runner.IdleWaits,
                profile.Id + ": idle board waited " + runner.IdleWaitedMilliseconds + " ms over " + runner.IdleWaits + " waits");
            // One frame per state change at most: pre-turn, then per action pause/think/act.
            double overhead = rig.Now - runner.ArtificialDelayMilliseconds;
            Check(overhead <= frame * (4 * rig.Actions.Count + 4), profile.Id + ": per-action overhead " + overhead + " ms on an idle board");
            var summary = rig.Log.SingleOrDefault(line => line.Contains(" turn-summary "));
            Check(summary != null && summary.Contains("actions=" + rig.Actions.Count) && summary.Contains("idleTimeouts=0"),
                profile.Id + ": turn summary " + summary);
        }
    }

    private static void IdleRecoversAfterTimeout()
    {
        var rig = new Rig(WithLiveBudget(NpcCatalog.All[0], 5, 0)) { Idle = false, NodeCost = 0 };
        ReachIdleWait(rig);
        rig.Now += NpcTurnRunner.IdleWaitMilliseconds; rig.Runner.Tick();
        Check(rig.Actions.Count == 1, "timeout did not release first action");
        ReachIdleWait(rig);
        rig.Now += 1000; rig.Runner.Tick();
        Check(rig.Actions.Count == 1, "timeout bypassed next idle check");
        rig.Idle = true; rig.Runner.Tick();
        Check(rig.Actions.Count == 2, "recovered idle did not release next action");
        Check(rig.Log.Count(line => line.Contains("idle-timeout")) == 1, "recovered idle logged timeout");
    }

    private static void FreshTurnChecksIdle()
    {
        var rig = new Rig(WithLiveBudget(NpcCatalog.All[0], 5, 0)) { Idle = false, NodeCost = 0 };
        ReachIdleWait(rig);
        rig.Now += NpcTurnRunner.IdleWaitMilliseconds; rig.Runner.Tick();
        Check(rig.Runner.IdleTimedOut, "fixture did not time out");
        rig.Runner.Cancel(); rig.Actions.Clear(); rig.Runner.Start();
        Check(!rig.Runner.IdleTimedOut, "fresh turn retained idle timeout");
        ReachIdleWait(rig);
        rig.Now += NpcTurnRunner.IdleWaitMilliseconds - 1; rig.Runner.Tick();
        Check(rig.Actions.Count == 0, "fresh turn bypassed idle check");
        rig.Idle = true; rig.Runner.Tick();
        Check(rig.Actions.Count == 1 && !rig.Runner.IdleTimedOut, "fresh turn did not resume on idle");
    }

    private static void DeckOnlyLethalStartupMode()
    {
        string run = "4d93167d-fc51-4ba0-a79f-64e524ce5a27";
        try
        {
            var deck = OfflineGuard.ResolveHeldLaunch(@"STEAMDECK\steamuser", "STEAMDECK",
                @"C:\hs-native-ui-"+@"prototype\client\Hearthstone.exe", @"C:\users\steamuser\AppData\Local",
                new[] { "-hs-native-ui-run", run, "-hs-native-ui-host", "deck" }, false, true);
            GoldenPilot.ConfigureLethalHost(deck.Deck);
            Check(GoldenPilot.ParallelLethalEnabled, "validated Deck did not enable parallel lethal");
            foreach (int lane in new[] { 0, 1, 2, 3 })
            {
                var windows = OfflineGuard.ResolveHeldLaunch(@"LAB\HSNativeUIProbe", "LAB",
                    OfflineGuard.LaneRoot(lane) + @"\client\Hearthstone.exe", LabTestPaths.LocalData,
                    new[] { "-hs-native-ui-run", run, "-hs-native-ui-lane", lane.ToString() }, false);
                GoldenPilot.ConfigureLethalHost(windows.Deck);
                Check(!GoldenPilot.ParallelLethalEnabled, "Windows lane silently enabled parallel lethal");
            }
        }
        finally { GoldenPilot.ParallelLethalEnabled = false; }
    }

    private static void LethalOutsideTurnBudget()
    {
        try
        {
            foreach (bool parallel in new[] { false, true })
            { GoldenPilot.ParallelLethalEnabled = parallel; LethalOutsideTurnBudgetMode(); }
        }
        finally { GoldenPilot.ParallelLethalEnabled = false; }
    }
    private static void LethalOutsideTurnBudgetMode()
    {
        var deck = Enumerable.Repeat(Cards.FromId("CS2_182"), 30).ToList();
        var game = new SabberStoneCore.Model.Game(new GameConfig { Player1HeroClass = CardClass.WARRIOR, Player2HeroClass = CardClass.WARRIOR,
            Player1Deck = deck, Player2Deck = deck.ToList(), StartPlayer = 2, SkipMulligan = true, Shuffle = false });
        game.StartGame();
        game.Player1.Hero.Damage = 29;
        var minion = (SabberStoneCore.Model.Entities.Minion)SabberStoneCore.Model.Entities.Entity.FromCard(game.Player2,
            Cards.FromId("CS2_182"), zone: game.Player2.BoardZone);
        minion.IsExhausted = false;
        var profile = NpcCatalog.All[0]; var pilot = new GoldenPilot(profile);
        GoldenDecision result = null; int fallback = 0; var modeLog = new List<string>();
        var runner = new NpcTurnRunner(profile, "lethal-no-turn-nodes", () => 0, () => result == null,
            () => new GoldenContext(game.Turn, 1, 7, profile),
            context => pilot.Begin(pilot.Options.FairViewFactory(game, 2, 7, DeckStyle.Tempo), context),
            reason => { fallback++; return new GoldenDecision(BotAction.From(EndTurnTask.Any(game.Player2)), 0, 0, 0, "Forced", reason, null, "fallback"); },
            decision => result = decision, () => true, log: modeLog.Add, turnNodes: 0);
        runner.Start(); runner.RunSynchronously();
        Check(fallback == 0 && result != null && result.Action.Type == PlayerTaskType.MINION_ATTACK
            && result.Stop == "Terminal", "turn budget skipped independently capped lethal search");
        Check(modeLog.Any(line => line.Contains("lethalWorkers=" + (GoldenPilot.ParallelLethalEnabled ? 2 : 1))),
            "decision telemetry omitted actual lethal worker mode");
    }

    private static void RunnerFailures()
    {
        var failed = new Rig(WithLiveBudget(NpcCatalog.All[0], 5, 0)) { ThrowAct = true };
        failed.Runner.Tick(true); failed.Runner.Tick(true);
        try { failed.Runner.Tick(true); } catch (IOException) { }
        Check(failed.Runner.State != NpcTurnState.Act, "failed action retained for retry");
        failed.Runner.Tick(true);
        Check(failed.Actions.Count == 1, "failed send processed action twice");

        var crossing = new Rig(WithLiveBudget(NpcCatalog.All[0], 5, 0)) { NodeCost = 715 }; // 7 nodes: 5005 ms, the last crosses 5 s
        crossing.Runner.Tick(true); crossing.Runner.Tick(true);
        Check(crossing.Fallbacks.Count == 0, "clock cut replaced result completed in crossing slice");
        crossing.Runner.Tick(true);
        Check(crossing.Actions.Count == 1, "crossing result not acted");

        var failedFallback = new Rig(WithLiveBudget(NpcCatalog.All[0], 5, 0)) { NodeCost = 6000, ThrowFallback = true };
        failedFallback.Runner.Tick(true);
        try { failedFallback.Runner.Tick(true); } catch (IOException) { }
        Check(!failedFallback.Runner.Active, "throwing fallback left runner retrying");
        Check(failedFallback.Fallbacks.Count == 1, "throwing clock fallback called twice");

        var resumed = new Rig(WithLiveBudget(NpcCatalog.All[0], 5, 0));
        resumed.Runner.Tick(true); resumed.Runner.Tick();
        double search = resumed.Runner.SearchMilliseconds, delay = resumed.Runner.ArtificialDelayMilliseconds;
        resumed.Runner.Cancel(); resumed.Runner.Resume();
        Check(resumed.Runner.State == NpcTurnState.Thinking, "cancelled turn cannot resume");
        Check(resumed.Runner.SearchMilliseconds == search && resumed.Runner.ArtificialDelayMilliseconds == delay,
            "resume reset turn totals");
        var budget = new Rig(NpcCatalog.All[0], turnNodes: 7);
        budget.Runner.Tick(true); budget.Runner.Tick();
        budget.Runner.Cancel(); budget.Runner.Resume(); budget.Runner.Tick(true);
        Check(budget.Steps == 7 && budget.Fallbacks.SequenceEqual(new[] { "turn-nodes" }), "resume refunded spent nodes");
        var recovery = new Rig(NpcCatalog.All[0], turnNodes: 20) { ThrowSearch = true };
        recovery.Runner.Tick(true); recovery.Runner.Tick(true); recovery.Runner.Tick(true);
        recovery.Runner.Tick(true); recovery.Runner.Tick(true); recovery.Runner.Tick(true);
        Check(recovery.Fallbacks.Count == 1 && recovery.Fallbacks[0].Contains("injected-search") && recovery.Steps >= 8
            && recovery.Runner.TurnSearchNodes >= 8, "search failure preserves remaining node budget and charges failed step");
        var counted = new Rig(NpcCatalog.All[0], turnNodes: 100) { ThrowWrapped = true, SpendFallback = true };
        counted.Runner.Tick(true); counted.Runner.Tick(true); counted.Runner.Tick(true);
        Check(counted.Fallbacks.Single() == "InvalidOperationException:injected-original"
            && counted.Log.Any(line => line.Contains("nodes=2 ")) && counted.Runner.TurnSearchNodes == 2,
            "fallback preserves original error and reports failed and reserved nodes");
    }

    // An endless free loop (Farseer Wo + a 0-cost Ancestral Healing) keeps choosing a non-ending action: the turn ends
    // at MaxTurnActions through the "action-limit" fallback (NativeMatch plays END_TURN), never at the 75 s deadline.
    private static void ActionLimitEndsTheTurn()
    {
        var profile = NpcCatalog.All[0];
        var game = new SabberStoneCore.Model.Game(new GameConfig { Player1HeroClass = CardClass.MAGE, Player2HeroClass = CardClass.MAGE });
        var action = BotAction.From(EndTurnTask.Any(game.Player2));
        int searched = 0; var fallbacks = new List<string>(); bool ended = false;
        var runner = new NpcTurnRunner(profile, "action-limit", () => 0, () => !ended && searched + fallbacks.Count < 4 * NpcTurnRunner.MaxTurnActions,
            () => new GoldenContext(2, searched + 1, 71, profile), ctx => new LoopJob(action),
            reason => { fallbacks.Add(reason); return new GoldenDecision(action, 0, 0, 0, "Forced", reason, null, "fallback"); },
            decision => { if (decision.FallbackReason == "action-limit") ended = true; else searched++; }, () => true);
        runner.Start(); runner.RunSynchronously();
        Check(ended && searched == NpcTurnRunner.MaxTurnActions && fallbacks.Count == 1 && fallbacks[0] == "action-limit",
            $"loop turn ends at the action limit: searched {searched}, fallbacks {string.Join(",", fallbacks)}");
    }
    private sealed class LoopJob : IGoldenDecisionJob
    {
        private readonly BotAction action;
        internal LoopJob(BotAction action) { this.action = action; }
        public bool IsDone { get; private set; }
        public GoldenDecision Result => new GoldenDecision(action, 1, 1, 1, "Nodes", null, null);
        public string LethalResult => "none";
        public bool PlanReused => false;
        public void StepNode() { IsDone = true; }
    }

    // #238: the NPC's pick of an opposing choice waits for the client, not for the runner's artificial-delay budget.
    private static void OpposingChoicePacingRules()
    {
        const double beat = 1500;
        double inf = double.PositiveInfinity;
        // Dealt, quiet client: the pick goes only after a full beat from the deal, whatever else happened.
        var dealt = new OpposingChoicePacing();
        Check(dealt.Hold(100, 100, beat, true, true, null, inf) == beat, "dealt: full beat");
        Check(Math.Abs(dealt.Hold(700, 100, beat, true, true, null, inf) - (beat - 600)) < 1e-9, "dealt: time since the deal counts");
        Check(dealt.Hold(100 + beat, 100, beat, true, true, null, inf) == 0, "dealt: beat over");
        // The deal wait needs 3 s of unbroken idle; any busy frame resets it.
        var busy = new OpposingChoicePacing();
        for (double t = 0; t < 20000; t += 100)
            if (busy.Hold(t, -1, beat, false, true, null, inf) != 100 && t < OpposingChoicePacing.WaitCapMilliseconds)
                throw new Exception("OpposingChoicePacing: a busy client released the pick at " + t);
        Check(busy.Hold(OpposingChoicePacing.WaitCapMilliseconds, -1, beat, false, true, null, inf) == 0, "busy forever: released at the hard cap");
        var idleLater = new OpposingChoicePacing();
        Check(idleLater.Hold(0, -1, beat, false, true, null, inf) == 100 && idleLater.Hold(4900, -1, beat, false, true, null, inf) == 100, "busy: holds past the old 3 s");
        Check(idleLater.Hold(5000, -1, beat, true, true, null, inf) == 100 && idleLater.Hold(7999, -1, beat, true, true, null, inf) == 100,
            "idle clock starts when the client goes idle");
        Check(idleLater.Hold(8000, -1, beat, true, true, null, inf) == 0, "idle for 3 s without a deal: goes");
        var interrupted = new OpposingChoicePacing();
        interrupted.Hold(0, -1, beat, true, true, null, inf);
        interrupted.Hold(2000, -1, beat, false, true, null, inf);
        Check(interrupted.Hold(2100, -1, beat, true, true, null, inf) == 100
            && interrupted.Hold(5099, -1, beat, true, true, null, inf) == 100, "busy frame resets the idle wait");
        Check(interrupted.Hold(5100, -1, beat, true, true, null, inf) == 0, "release after 3 s of unbroken idle");
        // A busy spell of the source holds a dealt pick, bounded; a throwing probe counts as ended.
        var spell = new OpposingChoicePacing(); bool active = true;
        Check(spell.Hold(0, 0, beat, true, true, () => active, inf) == 100 && spell.Hold(3999, 0, beat, true, true, () => active, inf) == 100, "source spell active: holds");
        active = false;
        Check(spell.Hold(4000, 0, beat, true, true, () => active, inf) == 0, "source spell ended: goes");
        var never = new OpposingChoicePacing();
        Check(never.Hold(0, 0, beat, true, true, () => true, inf) == 100 && never.Hold(OpposingChoicePacing.SpellWaitMilliseconds, 0, beat, true, true, () => true, inf) == 0,
            "a spell that never ends holds only for its cap");
        var throws = new OpposingChoicePacing();
        Check(throws.Hold(0, 0, beat, true, true, () => throw new InvalidOperationException("probe"), inf) == beat, "a throwing probe counts as ended");
        // Near the turn's deadline the waits give way; the beat remains.
        var late = new OpposingChoicePacing();
        Check(late.Hold(0, -1, beat, false, true, () => true, OpposingChoicePacing.DeadlineMarginMilliseconds) == 0, "turn deadline: no wait for the deal");
        Check(late.Released == "deadline", "turn deadline: release reason");
        // A beat that would end past the deadline is skipped: the NPC's own pick is submitted, not the timer's default.
        var tight = new OpposingChoicePacing();
        Check(tight.Hold(0, 0, beat, true, true, () => true, 100) == 0 && tight.Released == "deadline", "turn deadline: no wait for the spell, no beat");
        var roomy = new OpposingChoicePacing();
        Check(roomy.Hold(0, 0, beat, true, true, null, 4000) == beat, "a beat that fits before the deadline stays");
        var edge = new OpposingChoicePacing();
        Check(edge.Hold(0, 0, beat, true, true, null, beat + OpposingChoicePacing.BeatDeadlineMarginMilliseconds - 1) == 0, "a beat ending inside the margin is skipped");
        // Gate by the engine's decision recipe, including hero and weapon battlecries, not by card type.
        foreach (var (cardId, expected) in new[] { ("TLC_100", true), ("CAP_405", true), ("CATA_470", true),
            ("CATA_190h", true), ("JAIL_458", true), ("UNG_941", false), ("LOE_006", false) })
        {
            bool decision = Cards.FromId(cardId).Power?.PowerTask is DecisionBattlecryTask;
            Check(decision == expected, cardId + " decision-battlecry classification");
            var pacing = new OpposingChoicePacing(); int probes = 0;
            Func<bool> probe = () => { probes++; return true; };
            Check(pacing.Hold(0, 0, beat, true, decision, probe, inf) == (expected ? 100 : beat), cardId + " spell wait gate");
            Check(probes == (expected ? 1 : 0), cardId + " probes only decision battlecries");
            Check(pacing.Hold(beat, 0, beat, true, decision, probe, inf) == (expected ? 100 : 0), cardId + " hold after beat");
            Check(expected || pacing.SpellWaitedMilliseconds == 0, cardId + " skips spell wait entirely");
        }
        // Release reasons and waits, for the NPC_CHOICE_HOLD log line.
        var byDeal = new OpposingChoicePacing();
        byDeal.Hold(0, 0, beat, true, true, null, inf); byDeal.Hold(beat, 0, beat, true, true, null, inf);
        Check(byDeal.Released == "deal" && byDeal.WaitedMilliseconds == beat && byDeal.SpellWaitedMilliseconds == 0, "release reason deal");
        var bySpell = new OpposingChoicePacing(); bool on = true;
        bySpell.Hold(0, 0, beat, true, true, () => on, inf); bySpell.Hold(1000, 0, beat, true, true, () => on, inf); on = false;
        Check(bySpell.Hold(3000, 0, beat, true, true, () => on, inf) == 0 && bySpell.Released == "spell" && bySpell.SpellWaitedMilliseconds == 3000, "release reason spell, spell wait");
        var byCap = new OpposingChoicePacing();
        byCap.Hold(0, 0, beat, true, true, () => true, inf);
        Check(byCap.Hold(OpposingChoicePacing.SpellWaitMilliseconds, 0, beat, true, true, () => true, inf) == 0 && byCap.Released == "cap"
            && byCap.SpellWaitedMilliseconds == OpposingChoicePacing.SpellWaitMilliseconds, "release reason cap");
        var gone = new OpposingChoicePacing(); gone.Hold(0, -1, beat, false, true, null, inf); gone.Abandon(700);
        Check(gone.Released == "canact" && gone.WaitedMilliseconds == 700, "release reason canact");

        // Through the runner with the 4 s artificial-delay budget spent: the beat is not cut by it.
        foreach (bool spellEnds in new[] { false, true })
        {
            var profile = WithLiveBudget(NpcCatalog.All[0], 5, 0);
            double now = 0, dealt0 = 500, spellEnd = 3000, acted = -1; bool actedNow = false;
            var pacing = new OpposingChoicePacing();
            var game = new SabberStoneCore.Model.Game(new GameConfig { Player1HeroClass = CardClass.MAGE, Player2HeroClass = CardClass.MAGE });
            var action = BotAction.From(EndTurnTask.Any(game.Player2));
            var runner = new NpcTurnRunner(profile, "choice-pacing", () => now, () => !actedNow, () => new GoldenContext(2, 1, 71, profile),
                ctx => new LoopJob(action), reason => new GoldenDecision(action, 0, 0, 0, "Forced", reason, null, "fallback"),
                decision => { actedNow = true; acted = now; }, () => true, null, turnNodes: 2000000,
                actedCardDwell: act => 0,
                actHold: act => pacing.Hold(now, now >= dealt0 ? dealt0 : -1, beat, true, true, () => spellEnds && now < spellEnd, inf));
            runner.Start();
            typeof(NpcTurnRunner).GetProperty(nameof(NpcTurnRunner.ArtificialDelayMilliseconds)).SetValue(runner, 4000.0);
            for (int i = 0; runner.Active && i < 100000; i++) { now += 20; runner.Tick(); }
            Check(acted >= dealt0 + beat && (!spellEnds || acted >= spellEnd), "runner at an exhausted budget still waits: spell=" + spellEnds + " acted=" + acted);
            Check(acted < Math.Max(dealt0 + beat, spellEnds ? spellEnd : 0) + 1500, "the hold is bounded: acted=" + acted);
            Check(runner.ArtificialDelayMilliseconds == 4000, "the choice wait spends no budget");
        }
        Console.WriteLine("PASS opposing choice pacing: unbroken idle deal wait, decision-battlecry spell gate, beat outside the budget, all bounded");
    }

    private sealed class FakeClock
    {
        private long bits;
        internal FakeClock(double initial = 0) { bits = BitConverter.DoubleToInt64Bits(initial); }
        internal double Now => BitConverter.Int64BitsToDouble(System.Threading.Interlocked.Read(ref bits));
        internal void Set(double value) => System.Threading.Interlocked.Exchange(ref bits, BitConverter.DoubleToInt64Bits(value));
        internal void Advance(double delta)
        {
            while (true)
            {
                long prev = System.Threading.Interlocked.Read(ref bits);
                double next = BitConverter.Int64BitsToDouble(prev) + delta;
                if (System.Threading.Interlocked.CompareExchange(ref bits, BitConverter.DoubleToInt64Bits(next), prev) == prev)
                    return;
            }
        }
    }

    // Forwards every decision-job contract while advancing a deterministic clock and asserting thread ownership.
    private sealed class ClockedDecisionJob : IGoldenDecisionJob, INpcThinkingCandidates, INpcLethalSearch,
        INpcSearchContinuation, INpcPassValidation, INpcPlanNodeCap, INpcPreparedDecision, INpcBackgroundSearch,
        INpcSearchDepth, INpcLethalBound
    {
        private readonly IGoldenDecisionJob inner;
        private readonly Action onOwnerStep;
        private readonly Action onLethalStep;
        private readonly LethalStepProxy lethalProxy;
        internal ClockedDecisionJob(IGoldenDecisionJob inner, Action onOwnerStep, Action onLethalStep = null)
        {
            this.inner = inner;
            this.onOwnerStep = onOwnerStep;
            this.onLethalStep = onLethalStep ?? onOwnerStep;
            if ((inner as INpcLethalSearch)?.LethalSearch != null) lethalProxy = new LethalStepProxy(this);
        }
        public bool IsDone => inner.IsDone;
        public GoldenDecision Result => inner.Result;
        public string LethalResult => inner.LethalResult;
        public bool PlanReused => inner.PlanReused;
        public void StepNode() { onOwnerStep?.Invoke(); inner.StepNode(); }
        public IReadOnlyList<BotAction> Candidates => (inner as INpcThinkingCandidates)?.Candidates ?? Array.Empty<BotAction>();
        public INodeJob LethalSearch => lethalProxy;
        public GoldenDecision StopSearch(SearchStop stop) => (inner as INpcSearchContinuation)?.StopSearch(stop);
        public bool Validating => (inner as INpcPassValidation)?.Validating == true;
        public GoldenDecision StopValidation() => (inner as INpcPassValidation)?.StopValidation();
        public void CapPlanNodes(Func<int> cap) => (inner as INpcPlanNodeCap)?.CapPlanNodes(cap);
        public bool Preparing => (inner as INpcPreparedDecision)?.Preparing == true;
        public int BackgroundNodes => (inner as INpcBackgroundSearch)?.BackgroundNodes ?? 0;
        public bool Waiting => (inner as INpcBackgroundSearch)?.Waiting == true;
        public bool BackgroundClock => (inner as INpcBackgroundSearch)?.BackgroundClock == true;
        public bool BackgroundRunning => (inner as INpcBackgroundSearch)?.BackgroundRunning == true;
        public void LimitBackground(double milliseconds) => (inner as INpcBackgroundSearch)?.LimitBackground(milliseconds);
        public void PollBackground() => (inner as INpcBackgroundSearch)?.PollBackground();
        public void StopBackground() => (inner as INpcBackgroundSearch)?.StopBackground();
        public int Deepest => (inner as INpcSearchDepth)?.Deepest ?? 0;
        public bool LethalPlausible => (inner as INpcLethalBound)?.LethalPlausible == true;

        private sealed class LethalStepProxy : INodeJob
        {
            private readonly ClockedDecisionJob parent;
            internal LethalStepProxy(ClockedDecisionJob parent) { this.parent = parent; }
            public bool IsDone => (parent.inner as INpcLethalSearch)?.LethalSearch?.IsDone ?? true;
            public void StepNode() { parent.onLethalStep?.Invoke(); (parent.inner as INpcLethalSearch)?.LethalSearch?.StepNode(); }
        }
    }

    // Pumps an off-thread runner deterministically on a FakeClock: waits for the active worker to finish/park
    // before advancing the frame clock so CPU scheduling speed never changes test timings.
    private static void DriveRunnerDeterministic(NpcTurnRunner runner, FakeClock clock, Func<BackgroundDecisionJob> activeBg,
        double frameMs = 16, int maxFrames = 50000, Action onFrame = null)
    {
        for (int i = 0; runner.Active && i < maxFrames; i++)
        {
            var bg = activeBg?.Invoke();
            if (bg != null)
            {
                var spin = System.Diagnostics.Stopwatch.StartNew();
                while (bg.OffloadRunning)
                {
                    onFrame?.Invoke();
                    Check(spin.ElapsedMilliseconds < 15000, "offload worker timed out in deterministic test");
                    System.Threading.Thread.Sleep(1);
                }
            }
            if (runner.State != NpcTurnState.Thinking || bg == null || !bg.OffloadRunning)
                clock.Advance(frameMs);
            runner.Tick();
            onFrame?.Invoke();
        }
        Check(!runner.Active, "deterministic runner did not finish");
    }

    private static SabberStoneCore.Model.Game BuildSimpleParityGame(int seed = 424242)
    {
        var deck = Enumerable.Repeat(Cards.FromId("CS2_182"), 15)
            .Concat(Enumerable.Repeat(Cards.FromId("CS2_120"), 15)).ToList();
        var game = new SabberStoneCore.Model.Game(new GameConfig
        {
            Player1HeroClass = CardClass.MAGE,
            Player2HeroClass = CardClass.WARRIOR,
            Player1Deck = deck.ToList(),
            Player2Deck = deck.ToList(),
            StartPlayer = 1,
            RandomSeed = seed,
            SkipMulligan = true,
            History = true,
            Logging = false,
            EnableCorpses = false
        });
        game.StartGame();
        if (game.Step == Step.BEGIN_MULLIGAN) game.MainBegin();
        game.Player1.BaseMana = 6; game.Player1.UsedMana = 0;
        return game;
    }

    // Off-thread live search: full-runner multi-decision parity across every shipped NpcCatalog profile,
    // exact NodeScheduler/lethal/OwnerNodes/UnscheduledNodes accounting, fault draining, zero main-thread stepping,
    // and packet-free simulation clone reveal tracking.
    private static void BackgroundDecisionJobParityAndAccounting()
    {
        int mainThread = Environment.CurrentManagedThreadId;
        foreach (var profile in NpcCatalog.All)
        {
            var syncGame = BuildSimpleParityGame(424242);
            var bgGame = BuildSimpleParityGame(424242);
            var syncPilot = new GoldenPilot(profile);
            var bgPilot = new GoldenPilot(profile);
            var syncDecisions = new List<GoldenDecision>();
            var bgDecisions = new List<GoldenDecision>();
            var syncLog = new List<string>();
            var bgLog = new List<string>();
            var faults = new List<string>();
            var syncClock = new FakeClock();
            var bgClock = new FakeClock();
            int syncIdx = 0, bgIdx = 0;
            int mainThreadSteps = 0;
            BackgroundDecisionJob currentBg = null;

            var syncRunner = new NpcTurnRunner(profile, "parity-sync-" + profile.Id, () => syncClock.Now,
                () => syncGame.CurrentPlayer == syncGame.Player1 && syncGame.State == State.RUNNING,
                () => new GoldenContext(syncGame.Turn, ++syncIdx, unchecked(997 * syncGame.Turn + syncIdx * 31), profile),
                c =>
                {
                    var view = syncPilot.Options.FairViewFactory(syncGame, 1, c.ArtificialSeed, DeckStyle.Tempo);
                    var inner = syncPilot.Begin(view, c);
                    return new ClockedDecisionJob(inner, () => syncClock.Advance(0.5));
                },
                reason => throw new Exception("unexpected sync fallback: " + reason),
                d =>
                {
                    syncDecisions.Add(d);
                    var task = d.Action.Resolve(syncGame.Player1.Options());
                    syncGame.Process(task);
                },
                () => true, syncLog.Add);
            syncRunner.Start();
            DriveRunnerDeterministic(syncRunner, syncClock, null, frameMs: 16);

            var bgRunner = new NpcTurnRunner(profile, "parity-bg-" + profile.Id, () => bgClock.Now,
                () => bgGame.CurrentPlayer == bgGame.Player1 && bgGame.State == State.RUNNING,
                () => new GoldenContext(bgGame.Turn, ++bgIdx, unchecked(997 * bgGame.Turn + bgIdx * 31), profile),
                c =>
                {
                    var view = bgPilot.Options.FairViewFactory(bgGame, 1, c.ArtificialSeed, DeckStyle.Tempo);
                    var inner = bgPilot.Begin(view, c);
                    var clocked = new ClockedDecisionJob(inner, () =>
                    {
                        if (Environment.CurrentManagedThreadId == mainThread) System.Threading.Interlocked.Increment(ref mainThreadSteps);
                        bgClock.Advance(0.5);
                    });
                    currentBg = new BackgroundDecisionJob(clocked, r => view.FaultReporter = r, faults.Add);
                    if (bgIdx == 1) view.FaultReporter?.Invoke("buffered-fault-" + profile.Id);
                    return currentBg;
                },
                reason => throw new Exception("unexpected bg fallback: " + reason),
                d =>
                {
                    bgDecisions.Add(d);
                    var task = d.Action.Resolve(bgGame.Player1.Options());
                    bgGame.Process(task);
                },
                () => true, bgLog.Add);
            bgRunner.Start();
            DriveRunnerDeterministic(bgRunner, bgClock, () => currentBg, frameMs: 16);

            Check(mainThreadSteps == 0, profile.Id + ": worker job stepped on main thread (" + mainThreadSteps + " steps)");
            Check(syncDecisions.Count >= 2 && bgDecisions.Count == syncDecisions.Count,
                profile.Id + ": decision count mismatch sync=" + syncDecisions.Count + " bg=" + bgDecisions.Count);
            for (int i = 0; i < syncDecisions.Count; i++)
            {
                Check(bgDecisions[i].Action.Equals(syncDecisions[i].Action),
                    profile.Id + " decision " + i + " action mismatch: sync=" + syncDecisions[i].Action + " bg=" + bgDecisions[i].Action);
                Check(bgDecisions[i].Stop == syncDecisions[i].Stop,
                    profile.Id + " decision " + i + " stop mismatch: sync=" + syncDecisions[i].Stop + " bg=" + bgDecisions[i].Stop);
                Check(bgDecisions[i].SearchInfo.PlanNodeCap == syncDecisions[i].SearchInfo.PlanNodeCap,
                    profile.Id + " decision " + i + " planCap mismatch: sync=" + syncDecisions[i].SearchInfo.PlanNodeCap + " bg=" + bgDecisions[i].SearchInfo.PlanNodeCap);
                Check(bgDecisions[i].SearchInfo.UnscheduledNodes == syncDecisions[i].SearchInfo.UnscheduledNodes,
                    profile.Id + " decision " + i + " unscheduledNodes mismatch: sync=" + syncDecisions[i].SearchInfo.UnscheduledNodes + " bg=" + bgDecisions[i].SearchInfo.UnscheduledNodes);
            }
            Check(bgRunner.TurnSearchNodes == syncRunner.TurnSearchNodes && bgRunner.OwnerNodes == syncRunner.OwnerNodes,
                profile.Id + ": node accounting mismatch sync=(turn=" + syncRunner.TurnSearchNodes + ",owner=" + syncRunner.OwnerNodes
                + ") bg=(turn=" + bgRunner.TurnSearchNodes + ",owner=" + bgRunner.OwnerNodes + ")");
            Check(bgRunner.LatePoolSpentMilliseconds == 0 && syncRunner.LatePoolSpentMilliseconds == 0,
                profile.Id + ": unexpected latePool spend: " + bgRunner.LatePoolSpentMilliseconds);
            var bgDecisionLines = bgLog.Where(l => l.Contains(" action=") && !l.Contains(" WARNING ")).ToArray();
            Check(bgDecisionLines.Length == bgDecisions.Count && bgDecisionLines.All(l => l.Contains(" lethalWorkers=1 ")),
                profile.Id + ": desktop offload must log lethalWorkers=1: " + string.Join(" | ", bgDecisionLines));
            Check(faults.Count == 1 && faults[0] == "buffered-fault-" + profile.Id,
                profile.Id + ": worker fault buffer did not drain on main thread");
        }

        // Packet-free simulation clones preserve public hand reveals and forget them once the card leaves hand.
        var game = BuildSimpleParityGame(424242);
        var handCard = game.Player1.HandZone[0];
        handCard[GameTag.REVEALED] = 1;
        var fork = game.CloneExact(history: false);
        Check(fork.PowerHistory != null && fork.PowerHistory.Full.Count == 0, "packet-free clone should keep an empty PowerHistory");
        Check(fork.PowerHistory.TryGetPublicHandReveal(handCard.Id, game.Player1.PlayerId, out string revealedId, out _)
            && revealedId == handCard.Card.Id, "packet-free clone lost public hand reveal");
        var forkedCard = fork.IdEntityDic[handCard.Id];
        forkedCard[GameTag.ZONE] = (int)SabberStoneCore.Enums.Zone.GRAVEYARD;
        Check(fork.PowerHistory.Full.Count == 0, "packet-free clone should not emit PowerHistory entries");
        Check(!fork.PowerHistory.TryGetPublicHandReveal(handCard.Id, game.Player1.PlayerId, out _, out _),
            "packet-free clone did not forget public hand reveal after leaving hand");

        // A game created without history clones with PowerHistory == null; FairBotState.Apply must not throw.
        var deck = Enumerable.Repeat(Cards.FromId("CS2_182"), 15)
            .Concat(Enumerable.Repeat(Cards.FromId("CS2_120"), 15)).ToList();
        var noHistory = new SabberStoneCore.Model.Game(new GameConfig
        {
            Player1HeroClass = CardClass.MAGE,
            Player2HeroClass = CardClass.WARRIOR,
            Player1Deck = deck.ToList(),
            Player2Deck = deck.ToList(),
            StartPlayer = 1,
            RandomSeed = 424242,
            SkipMulligan = true,
            History = false,
            Logging = false,
            EnableCorpses = false
        });
        noHistory.StartGame();
        if (noHistory.Step == Step.BEGIN_MULLIGAN) noHistory.MainBegin();
        var noHistView = FairBotState.Create(noHistory, 1, 424242, DeckStyle.Tempo);
        var nextState = noHistView.Apply(noHistView.Actions[0]);
        Check(nextState != null, "FairBotState.Apply failed on history=false game");
        Console.WriteLine("PASS BackgroundDecisionJob full-runner parity (all 3 profiles), accounting, fault draining and packet-free clone reveals");
    }

    // Deferred CapPlanNodes: (1) multi-turn simulated human-turn delay does not read stale sliceStart or crush PlanNodeCap;
    // (2) measurable lethal search time before planner start is subtracted from decisionLimit (and measured on decision 1)
    // so sync and background runners compute identical PlanNodeCap values.
    private static void BackgroundPlanCapMultiTurnAndLethalTime()
    {
        var profile = WithLiveBudget(NpcCatalog.All[0], 5, 0);
        var game = BuildSimpleParityGame(777);
        var action = BotAction.From(EndTurnTask.Any(game.Player1));

        // Part A: Multi-turn with 60 s human-turn delay between turns (nodeRate > 0 from Turn 1).
        var syncCaps = new List<int>();
        var bgCaps = new List<int>();
        foreach (bool useBg in new[] { false, true })
        {
            var clock = new FakeClock();
            int acted = 0, turn = 1;
            BackgroundDecisionJob active = null;
            var caps = useBg ? bgCaps : syncCaps;
            var runner = new NpcTurnRunner(profile, "cap-multiturn-" + useBg, () => clock.Now, () => acted < 1,
                () => new GoldenContext(turn, acted + 1, 71, profile),
                c =>
                {
                    var inner = new DeferrableLethalCapJob(action, () => clock.Advance(1.0), caps, lethalSteps: 40, planSteps: 100);
                    if (!useBg) return inner;
                    return active = new BackgroundDecisionJob(inner, null, null);
                },
                reason => throw new Exception("unexpected fallback: " + reason),
                d => acted++, () => true);

            // Turn 1 establishes nodeRate == 1.0 node/ms (140 nodes in 140 ms).
            runner.Start();
            DriveRunnerDeterministic(runner, clock, useBg ? () => active : (Func<BackgroundDecisionJob>)null, frameMs: 16);
            Check(runner.NodeRate > 0.9 && runner.NodeRate < 1.1, "turn 1 nodeRate expected ~1.0, got " + runner.NodeRate);

            // Simulate a 60-second human turn delay, then start Turn 2.
            clock.Advance(60000);
            acted = 0; turn = 3; active = null;
            runner.Start();
            DriveRunnerDeterministic(runner, clock, useBg ? () => active : (Func<BackgroundDecisionJob>)null, frameMs: 16);
        }
        Check(syncCaps.Count == 2 && bgCaps.Count == 2, "expected 2 caps each");
        // Turn 1 (nodeRate == 0): bg measures the exact 40 completed lethal nodes / 40 ms = 1.0 node/ms -> 3168
        // (sync includes the 1 in-flight scheduler.Step(1) node before step() advances the clock -> 41/40 = 3247).
        Check(bgCaps[0] == 3168, "turn 1 bg PlanNodeCap expected 3168 (40/40 ms), got " + bgCaps[0]);
        Check(bgCaps[1] == syncCaps[1],
            "turn 2 PlanNodeCap mismatch after 60s human delay: sync=" + string.Join(",", syncCaps) + " bg=" + string.Join(",", bgCaps));
        Check(bgCaps[1] > NpcTurnRunner.MinLivePlanNodes * 10,
            "stale sliceStart crushed turn 2 PlanNodeCap to " + bgCaps[1]);

        // Part B: Second decision with measurable lethal time (500 ms lethal before planner) on a real GoldenPilot.
        var syncDecisionCaps = new List<int>();
        var bgDecisionCaps = new List<int>();
        var syncActions = new List<BotAction>();
        var bgActions = new List<BotAction>();
        foreach (bool useBg in new[] { false, true })
        {
            var g = BuildSimpleParityGame(909);
            var pilot = new GoldenPilot(profile);
            var clock = new FakeClock();
            int idx = 0;
            BackgroundDecisionJob active = null;
            var caps = useBg ? bgDecisionCaps : syncDecisionCaps;
            var acts = useBg ? bgActions : syncActions;
            var runner = new NpcTurnRunner(profile, "cap-lethal-" + useBg, () => clock.Now,
                () => g.CurrentPlayer == g.Player1 && g.State == State.RUNNING,
                () => new GoldenContext(g.Turn, ++idx, unchecked(997 * g.Turn + idx * 31), profile),
                c =>
                {
                    var view = pilot.Options.FairViewFactory(g, 1, c.ArtificialSeed, DeckStyle.Tempo);
                    var inner = pilot.Begin(view, c);
                    // Make lethal steps noticeably slower (10 ms each) and owner steps 1 ms each so lethal time
                    // materially shifts PlanNodeCap between job start and planner start.
                    var clocked = new ClockedDecisionJob(inner, () => clock.Advance(1.0), () => clock.Advance(10.0));
                    if (!useBg) return clocked;
                    return active = new BackgroundDecisionJob(clocked, r => view.FaultReporter = r, null);
                },
                reason => throw new Exception("unexpected fallback: " + reason),
                d =>
                {
                    caps.Add(d.SearchInfo.PlanNodeCap);
                    acts.Add(d.Action);
                    g.Process(d.Action.Resolve(g.Player1.Options()));
                },
                () => true);
            // Seed nodeRate so decision 1 & 2 both evaluate LivePlanNodes against decisionLimit - lethalSpent.
            runner.SeedNodeRate(1.0);
            runner.Start();
            DriveRunnerDeterministic(runner, clock, useBg ? () => active : (Func<BackgroundDecisionJob>)null, frameMs: 16);
        }
        Check(syncDecisionCaps.Count >= 2 && bgDecisionCaps.SequenceEqual(syncDecisionCaps),
            "PlanNodeCap with measurable lethal diverged: sync=" + string.Join(",", syncDecisionCaps) + " bg=" + string.Join(",", bgDecisionCaps));
        Check(bgActions.Count == syncActions.Count && bgActions.Zip(syncActions, (a, b) => a.Equals(b)).All(x => x),
            "chosen actions with measurable lethal diverged");
        Console.WriteLine("PASS BackgroundDecisionJob deferred CapPlanNodes: multi-turn human delay and measurable lethal search parity");
    }

    private sealed class DeferrableLethalCapJob : IGoldenDecisionJob, INpcLethalSearch, INpcPlanNodeCap, INpcSearchContinuation
    {
        private readonly BotAction action;
        private readonly Action step;
        private readonly List<int> caps;
        private readonly SteppedJob lethal;
        private readonly int planSteps;
        private Func<int> capFn;
        private int planned;
        private bool gotCap;
        internal DeferrableLethalCapJob(BotAction action, Action step, List<int> caps, int lethalSteps, int planSteps)
        {
            this.action = action; this.step = step; this.caps = caps; this.planSteps = planSteps;
            lethal = new SteppedJob(step, lethalSteps);
        }
        public INodeJob LethalSearch => lethal;
        public void CapPlanNodes(Func<int> cap) { capFn = cap; }
        public bool IsDone { get; private set; }
        public GoldenDecision Result { get; private set; }
        public string LethalResult => lethal.IsDone ? "none" : "incomplete";
        public bool PlanReused => false;
        public void StepNode()
        {
            if (IsDone) return;
            if (!lethal.IsDone) { lethal.StepNode(); return; }
            if (!gotCap)
            {
                int live = capFn?.Invoke() ?? -1;
                if (live == NpcTurnRunner.DeferPlanCap) return;
                caps.Add(live);
                gotCap = true;
            }
            planned++; step();
            if (planned >= planSteps)
            {
                IsDone = true;
                Result = new GoldenDecision(action, 0, planned, 1, "Nodes", null, null);
                Result.SearchInfo.PlanNodeCap = caps.Count > 0 ? caps[caps.Count - 1] : 0;
            }
        }
        public GoldenDecision StopSearch(SearchStop stop)
        {
            IsDone = true;
            return Result = new GoldenDecision(action, 0, planned, 1, stop.ToString(), null, null);
        }
    }

    // Late-lethal pool separation and deadline restart:
    // (1) Plausible lethal finishing before wall guard -> planning past wall guard gets latePool=0 (and DecisionFloor uses 300 ms).
    // (2) Starting past wall guard with plausible lethal -> late-lethal pool granted on initial launch.
    // (3) Starting before wall guard and crossing wall guard mid-lethal -> worker pauses on initial deadline, runner extends
    //     and restarts worker off-thread (never falling back to main-thread stepping).
    private static void BackgroundLateLethalPoolAndDeadlineRestart()
    {
        int mainThread = Environment.CurrentManagedThreadId;
        var shortGuard = WithLiveBudget(NpcCatalog.All[0], 45, 2);
        var game = BuildSimpleParityGame(313);
        var end = BotAction.From(EndTurnTask.Any(game.Player1));

        // Case 1: Lethal finishes quickly BEFORE wall guard; planning continues past wall guard.
        // latePool MUST stay 0 and log must show lethalWorkers=1.
        {
            var clock = new FakeClock();
            int acted = 0, mainSteps = 0;
            var log = new List<string>();
            BackgroundDecisionJob active = null;
            var runner = new NpcTurnRunner(shortGuard, "bg-no-plan-pool", () => clock.Now, () => acted < 1,
                () => new GoldenContext(2, 1, 71, shortGuard),
                c =>
                {
                    // 10 lethal steps x 10 ms = 100 ms (finishes well before 2000 ms wall guard), then endless planning (10 ms/step).
                    var inner = new PlausibleLethalThenEndlessPlanJob(end, lethalSteps: 10,
                        onStep: () =>
                        {
                            if (Environment.CurrentManagedThreadId == mainThread) System.Threading.Interlocked.Increment(ref mainSteps);
                            clock.Advance(10);
                        });
                    return active = new BackgroundDecisionJob(inner, null, null);
                },
                reason => new GoldenDecision(end, 0, 0, 0, "Clock", reason, null, "fallback"),
                d => acted++, () => true, log.Add);
            runner.Start();
            // Advance close to wall guard (1850 ms), so lethal finishes before 2000 ms and planning crosses 2000 ms.
            clock.Set(1850);
            DriveRunnerDeterministic(runner, clock, () => active, frameMs: 10);
            Check(acted == 1 && mainSteps == 0, "case 1: acted=" + acted + " mainSteps=" + mainSteps);
            Check(runner.LatePoolSpentMilliseconds == 0 && runner.LateExtendedDecisions == 0,
                "planning past wall guard must not spend late-lethal pool: spent=" + runner.LatePoolSpentMilliseconds);
            Check(log.Any(l => l.Contains(" latePool=0 ") && l.Contains(" lethalWorkers=1 ")),
                "case 1 telemetry mismatch: " + string.Join(" | ", log));
        }

        // Case 1b: DecisionFloor ablation: planning past wall guard gets 300 ms floor, NOT 1500 ms lethal floor.
        try
        {
            GoldenAblation.LateLethal = GoldenAblation.LateLethalTiming.DecisionFloor;
            var clock = new FakeClock();
            int acted = 0;
            BackgroundDecisionJob active = null;
            var runner = new NpcTurnRunner(shortGuard, "bg-floor-plan", () => clock.Now, () => acted < 1,
                () => new GoldenContext(2, 1, 71, shortGuard),
                c =>
                {
                    var inner = new PlausibleLethalThenEndlessPlanJob(end, lethalSteps: 5, onStep: () => clock.Advance(10));
                    return active = new BackgroundDecisionJob(inner, null, null);
                },
                reason => new GoldenDecision(end, 0, 0, 0, "Clock", reason, null, "fallback"),
                d => acted++, () => true);
            runner.Start();
            clock.Set(2100); // already past 2000 ms wall guard
            DriveRunnerDeterministic(runner, clock, () => active, frameMs: 10);
            Check(acted == 1 && runner.SearchMilliseconds <= 210,
                "DecisionFloor planning past wall guard must honor fallback reserve (200 ms), not lethal floor: search=" + runner.SearchMilliseconds);
        }
        finally { GoldenAblation.Reset(); }

        // Case 2: Decision starts PAST wall guard with plausible lethal still running -> initial launch grants late-lethal pool!
        {
            var clock = new FakeClock();
            int acted = 0, mainSteps = 0;
            GoldenDecision chosen = null;
            BackgroundDecisionJob active = null;
            var runner = new NpcTurnRunner(shortGuard, "bg-initial-pool", () => clock.Now, () => acted < 1,
                () => new GoldenContext(2, 1, 71, shortGuard),
                c =>
                {
                    // 70 lethal steps x 10 ms = 700 ms (> 300 ms nominal, < 1800 ms nominal + pool), then finds lethal!
                    var inner = new PlausibleLethalThenEndlessPlanJob(end, lethalSteps: 70, findsLethal: true,
                        onStep: () =>
                        {
                            if (Environment.CurrentManagedThreadId == mainThread) System.Threading.Interlocked.Increment(ref mainSteps);
                            clock.Advance(10);
                        });
                    return active = new BackgroundDecisionJob(inner, null, null);
                },
                reason => throw new Exception("unexpected fallback: " + reason),
                d => { chosen = d; acted++; }, () => true);
            runner.Start();
            clock.Set(2500); // past 2000 ms wall guard
            DriveRunnerDeterministic(runner, clock, () => active, frameMs: 10);
            Check(acted == 1 && mainSteps == 0 && runner.LethalFound && !runner.ClockCut,
                "initial past-wall plausible lethal must receive late-lethal pool: found=" + runner.LethalFound + " cut=" + runner.ClockCut);
            Check(runner.LatePoolSpentMilliseconds >= 350 && runner.LateExtendedDecisions == 1,
                "late-lethal pool spend not charged: pool=" + runner.LatePoolSpentMilliseconds + " ext=" + runner.LateExtendedDecisions);
            Check(chosen.Stop == "Terminal", "expected Terminal lethal stop, got " + chosen.Stop);
        }

        // Case 3: Decision starts BEFORE wall guard (initial window = 300 ms, no late pool yet), lethal runs across wall guard
        // -> worker pauses on initial deadline, runner extends via late-lethal pool and restarts worker off-thread!
        {
            var clock = new FakeClock();
            int acted = 0, mainSteps = 0;
            BackgroundDecisionJob active = null;
            var runner = new NpcTurnRunner(shortGuard, "bg-deadline-restart", () => clock.Now, () => acted < 1,
                () => new GoldenContext(2, 1, 71, shortGuard),
                c =>
                {
                    // Starts at t=1900 (WallLeft=100 -> initial window ~200-300 ms, LatePoolLeft=0).
                    // Lethal takes 60 steps x 10 ms = 600 ms -> hits initial deadline, runner extends & restarts worker!
                    var inner = new PlausibleLethalThenEndlessPlanJob(end, lethalSteps: 60, findsLethal: true,
                        onStep: () =>
                        {
                            if (Environment.CurrentManagedThreadId == mainThread) System.Threading.Interlocked.Increment(ref mainSteps);
                            clock.Advance(10);
                        });
                    return active = new BackgroundDecisionJob(inner, null, null);
                },
                reason => throw new Exception("unexpected fallback: " + reason),
                d => acted++, () => true);
            runner.Start();
            clock.Set(1900); // WallLeft = 100 ms > 0 at launch
            DriveRunnerDeterministic(runner, clock, () => active, frameMs: 10);
            Check(acted == 1 && mainSteps == 0 && runner.LethalFound && !runner.ClockCut,
                "worker must restart off-thread on late-pool extension without main-thread stepping: found=" + runner.LethalFound + " main=" + mainSteps);
            Check(runner.LatePoolSpentMilliseconds > 0, "expected late-pool charge after restart: " + runner.LatePoolSpentMilliseconds);
        }
        Console.WriteLine("PASS BackgroundDecisionJob late-lethal pool isolation, initial grant, DecisionFloor and off-thread deadline restart");
    }

    private sealed class PlausibleLethalThenEndlessPlanJob : IGoldenDecisionJob, INpcLethalSearch, INpcLethalBound, INpcSearchContinuation
    {
        private readonly BotAction action;
        private readonly Action onStep;
        private readonly SteppedJob lethal;
        private readonly bool findsLethal;
        private int planned;
        internal PlausibleLethalThenEndlessPlanJob(BotAction action, int lethalSteps, Action onStep, bool findsLethal = false)
        {
            this.action = action; this.onStep = onStep; this.findsLethal = findsLethal;
            lethal = new SteppedJob(onStep, lethalSteps);
        }
        public bool LethalPlausible => true;
        public INodeJob LethalSearch => lethal;
        public bool IsDone { get; private set; }
        public GoldenDecision Result { get; private set; }
        public string LethalResult => lethal.IsDone ? (findsLethal ? "found" : "none") : "incomplete";
        public bool PlanReused => false;
        public void StepNode()
        {
            if (IsDone) return;
            if (!lethal.IsDone) { lethal.StepNode(); return; }
            if (findsLethal)
            {
                IsDone = true;
                Result = new GoldenDecision(action, 1000000, planned, 1, "Terminal", null, null);
                return;
            }
            planned++; onStep();
        }
        public GoldenDecision StopSearch(SearchStop stop)
        {
            IsDone = true;
            return Result = new GoldenDecision(action, 0, planned, 1, stop.ToString(), null, null);
        }
    }

    // Cancel mid-worker + Resume (no scheduler refund), worker exception fallback (no scheduler refund),
    // GuardedSkilledPilot concurrent polling/recovery without data races, and lethal-found separate accounting.
    private static void BackgroundCancelFaultRaceAndLethalAccounting()
    {
        var profile = WithLiveBudget(NpcCatalog.All[0], 5, 0);
        var game = BuildSimpleParityGame(555);
        var end = BotAction.From(EndTurnTask.Any(game.Player1));

        // 1. Cancel() while worker is actively running -> Resume() must NOT refund spent nodes from scheduler.
        {
            var clock = new FakeClock();
            var reachedGate = new System.Threading.ManualResetEventSlim(false);
            var releaseGate = new System.Threading.ManualResetEventSlim(false);
            int acted = 0, jobNum = 0, secondJobRemainingBudget = -1;
            BackgroundDecisionJob active = null;
            var runner = new NpcTurnRunner(profile, "bg-cancel-resume", () => clock.Now, () => acted < 1,
                () => new GoldenContext(2, acted + 1, 71, profile),
                c =>
                {
                    jobNum++;
                    if (jobNum == 1)
                    {
                        var gated = new GatedOwnerJob(end, stepsBeforeGate: 15, reachedGate, releaseGate);
                        return active = new BackgroundDecisionJob(gated, null, null);
                    }
                    // Second decision after Resume(): observe remaining scheduler budget via a 5-step job.
                    var simple = new CountingOwnerJob(end, totalSteps: 5);
                    return active = new BackgroundDecisionJob(simple, null, null);
                },
                reason => throw new Exception("unexpected fallback: " + reason),
                d => acted++, () => true, turnNodes: 50); // turnNodes=50 -> fallbackNodes=0, scheduler budget=50
            runner.Start();
            // Advance past PreTurnPause into Thinking and launch worker 1.
            for (int i = 0; runner.State != NpcTurnState.Thinking && i < 200; i++) { clock.Advance(100); runner.Tick(); }
            runner.Tick(); // launches worker 1
            Check(reachedGate.Wait(5000), "worker did not reach cancel gate");
            // Cancel while worker is actively blocked at step 15!
            var cancelTask = System.Threading.Tasks.Task.Run(() =>
            {
                System.Threading.Thread.Sleep(5);
                releaseGate.Set();
            });
            runner.Cancel();
            cancelTask.Wait(5000);
            Check(runner.State == NpcTurnState.Cancelled, "runner must be Cancelled");
            var schedField = typeof(NpcTurnRunner).GetField("scheduler", BindingFlags.Instance | BindingFlags.NonPublic);
            var schedAfterCancel = (NodeScheduler)schedField.GetValue(runner);
            secondJobRemainingBudget = schedAfterCancel.RemainingNodes;
            Check(secondJobRemainingBudget <= 35 && secondJobRemainingBudget > 0,
                "Cancel() refunded worker steps! remaining=" + secondJobRemainingBudget + " (expected <= 35 of 50)");
            clock.Advance(500);
            runner.Resume();
            DriveRunnerDeterministic(runner, clock, () => active, frameMs: 16);
            Check(acted == 1 && runner.State == NpcTurnState.Complete, "resumed turn did not complete");
        }

        // 2. Worker exception -> falls back cleanly AND keeps spent worker steps debited in scheduler.
        {
            var clock = new FakeClock();
            int acted = 0;
            var fallbacks = new List<string>();
            BackgroundDecisionJob active = null;
            var runner = new NpcTurnRunner(profile, "bg-fault", () => clock.Now, () => acted < 1,
                () => new GoldenContext(2, 1, 71, profile),
                c => active = new BackgroundDecisionJob(new FaultingOwnerJob(end, failAtStep: 12), null, null),
                reason => { fallbacks.Add(reason); return new GoldenDecision(end, 0, 0, 0, "Forced", reason, null, "fallback"); },
                d => acted++, () => true, turnNodes: 50);
            runner.Start();
            DriveRunnerDeterministic(runner, clock, () => active, frameMs: 16);
            var schedField = typeof(NpcTurnRunner).GetField("scheduler", BindingFlags.Instance | BindingFlags.NonPublic);
            var sched = (NodeScheduler)schedField.GetValue(runner);
            Check(acted == 1 && fallbacks.Count == 1 && fallbacks[0].Contains("injected-worker-fault"),
                "worker exception did not trigger fallback: " + string.Join(",", fallbacks));
            Check(sched.Nodes == 12 && sched.RemainingNodes == 38,
                "faulted worker steps were refunded! nodes=" + sched.Nodes + " remaining=" + sched.RemainingNodes);
        }

        // 3. GuardedSkilledPilot concurrent polling & recovery (no data race when worker mutates current).
        {
            var clock = new FakeClock();
            int acted = 0;
            var plain = new GoldenPilot(profile);
            var throwingSkilled = new ParkedPilot(() => new FaultingOwnerJob(end, failAtStep: 3, notImplemented: true));
            var guarded = new GuardedSkilledPilot("npc.race", throwingSkilled, plain);
            var view = plain.Options.FairViewFactory(game, 1, 123, DeckStyle.Tempo);
            BackgroundDecisionJob active = null;
            var runner = new NpcTurnRunner(profile, "bg-guarded-race", () => clock.Now, () => acted < 1,
                () => new GoldenContext(game.Turn, 1, 123, profile),
                c => active = new BackgroundDecisionJob(guarded.Begin(view, c), r => view.FaultReporter = r, null),
                reason => throw new Exception("GuardedSkilledPilot should recover to plain pilot, not fallback: " + reason),
                d => acted++, () => true);
            runner.Start();
            DriveRunnerDeterministic(runner, clock, () => active, frameMs: 16, onFrame: () =>
            {
                if (active == null) return;
                // Hammer every snapshot property from main thread while worker runs & recovers.
                _ = active.Candidates;
                _ = active.LethalResult;
                _ = active.PlanReused;
                _ = active.Deepest;
                _ = active.InnerBackgroundNodes;
                _ = active.LethalActive;
                _ = active.Validating;
            });
            Check(acted == 1 && guarded.Disabled, "GuardedSkilledPilot did not recover cleanly off-thread");
        }

        // 4. Lethal found mid-search: serial lethal steps stay in lethalNodes (NOT OwnerNodes), works even with 0 owner budget.
        {
            var clock = new FakeClock();
            int acted = 0;
            GoldenDecision chosen = null;
            BackgroundDecisionJob active = null;
            var runner = new NpcTurnRunner(profile, "bg-lethal-zero-owner", () => clock.Now, () => acted < 1,
                () => new GoldenContext(2, 1, 71, profile),
                c => active = new BackgroundDecisionJob(new PlausibleLethalThenEndlessPlanJob(end, lethalSteps: 25, onStep: () => clock.Advance(1), findsLethal: true), null, null),
                reason => throw new Exception("unexpected fallback: " + reason),
                d => { chosen = d; acted++; }, () => true, turnNodes: 0);
            runner.Start();
            DriveRunnerDeterministic(runner, clock, () => active, frameMs: 16);
            Check(acted == 1 && runner.LethalFound && chosen.Stop == "Terminal", "lethal with 0 owner budget failed");
            Check(runner.OwnerNodes == 0 && runner.TurnSearchNodes == 25 && chosen.Nodes == 25,
                "serial lethal misattributed to OwnerNodes: owner=" + runner.OwnerNodes + " turn=" + runner.TurnSearchNodes + " decision=" + chosen.Nodes);
        }
        Console.WriteLine("PASS BackgroundDecisionJob cancel/resume no-refund, worker exception fallback, GuardedSkilledPilot race-free recovery, and lethal accounting");
    }

    private sealed class GatedOwnerJob : IGoldenDecisionJob
    {
        private readonly BotAction action;
        private readonly int stepsBeforeGate;
        private readonly System.Threading.ManualResetEventSlim reached;
        private readonly System.Threading.ManualResetEventSlim release;
        private int steps;
        internal GatedOwnerJob(BotAction action, int stepsBeforeGate, System.Threading.ManualResetEventSlim reached, System.Threading.ManualResetEventSlim release)
        { this.action = action; this.stepsBeforeGate = stepsBeforeGate; this.reached = reached; this.release = release; }
        public bool IsDone => false;
        public GoldenDecision Result => new GoldenDecision(action, 0, steps, 1, "Nodes", null, null);
        public string LethalResult => "none";
        public bool PlanReused => false;
        public void StepNode()
        {
            steps++;
            if (steps == stepsBeforeGate) { reached.Set(); release.Wait(5000); }
            else if (steps > stepsBeforeGate) System.Threading.Thread.Sleep(50);
        }
    }

    private sealed class CountingOwnerJob : IGoldenDecisionJob
    {
        private readonly BotAction action;
        private readonly int totalSteps;
        private int steps;
        internal CountingOwnerJob(BotAction action, int totalSteps) { this.action = action; this.totalSteps = totalSteps; }
        public bool IsDone => steps >= totalSteps;
        public GoldenDecision Result => new GoldenDecision(action, 0, steps, 1, "Nodes", null, null);
        public string LethalResult => "none";
        public bool PlanReused => false;
        public void StepNode() { steps++; }
    }

    private sealed class FaultingOwnerJob : IGoldenDecisionJob
    {
        private readonly BotAction action;
        private readonly int failAtStep;
        private readonly bool notImplemented;
        private int steps;
        internal FaultingOwnerJob(BotAction action, int failAtStep, bool notImplemented = false)
        { this.action = action; this.failAtStep = failAtStep; this.notImplemented = notImplemented; }
        public bool IsDone => false;
        public GoldenDecision Result => null;
        public string LethalResult => "none";
        public bool PlanReused => false;
        public void StepNode()
        {
            steps++;
            if (steps >= failAtStep)
                throw notImplemented ? (Exception)new NotImplementedException("stub-skill") : new InvalidOperationException("injected-worker-fault");
        }
    }

    // Pass validation wall guard & off-thread clock-cut validation, idle frame gap after worker exit (no false clock cut),
    // final snapshot ordering (Deepest/PlanReused/Result), and BackgroundDecisionJob.WrapIfEligible gating rules.
    private static void BackgroundPassValidationIdleGapAndWrappingGate()
    {
        int mainThread = Environment.CurrentManagedThreadId;

        // 1. Pass validation (both natural entry past wall guard and clock-cut-triggered validation) runs off-thread
        //    and enforces WallLeft guard without falling back to main-thread stepping.
        foreach (string mode in new[] { "natural-complete", "natural-wall-expired", "clock-cut-offthread" })
        {
            var profile = NpcCatalog.All[0];
            var deck = Enumerable.Repeat(Cards.FromId("CS2_182"), 30).ToList();
            var game = new SabberStoneCore.Model.Game(new GameConfig
            {
                Player1HeroClass = CardClass.WARRIOR,
                Player2HeroClass = CardClass.MAGE,
                Player1Deck = deck,
                Player2Deck = deck.ToList(),
                StartPlayer = 1,
                SkipMulligan = true,
                Shuffle = false,
                RandomSeed = 7
            });
            game.StartGame();
            foreach (var player in new[] { game.Player1, game.Player2 })
                foreach (var card in player.HandZone.ToArray()) { player.HandZone.Remove(card); player.SetasideZone.Add(card); }
            game.Player1.BaseMana = 2; game.Player1.UsedMana = 0;
            var own = (SabberStoneCore.Model.Entities.Minion)SabberStoneCore.Model.Entities.Entity.FromCard(game.Player1, Cards.FromId("CS2_182"), zone: game.Player1.BoardZone);
            own[GameTag.ATK] = 3; own[GameTag.HEALTH] = 3; own.IsExhausted = false;
            var enemy = (SabberStoneCore.Model.Entities.Minion)SabberStoneCore.Model.Entities.Entity.FromCard(game.Player2, Cards.FromId("CS2_182"), zone: game.Player2.BoardZone);
            enemy[GameTag.ATK] = 1; enemy[GameTag.HEALTH] = 1; enemy[GameTag.TAUNT] = 1;
            game.SummonedMinions.Clear();
            var pilot = new GoldenPilot(profile);
            var view = pilot.Options.FairViewFactory(game, 1, 71, DeckStyle.Control);
            pilot.Job(view, new GoldenContext(game.Turn, 1, 71, profile));
            var power = view.Actions.Single(a => a.Type == PlayerTaskType.HERO_POWER);
            var end = view.Actions.Single(a => a.Type == PlayerTaskType.END_TURN);
            pilot.Accept(view, new[] { power, end }, 0, LethalOutcome.Incomplete, true);
            pilot.ChargePlan(int.MaxValue);
            view = view.Apply(power);
            var innerJob = pilot.Job(view, new GoldenContext(game.Turn, 2, 71, profile));

            var clock = new FakeClock();
            int acted = 0, mainSteps = 0;
            GoldenDecision selected = null;
            BackgroundDecisionJob active = null;
            var runner = new NpcTurnRunner(profile, "bg-val-" + mode, () => clock.Now, () => acted == 0,
                () => new GoldenContext(game.Turn, 2, 71, profile),
                c =>
                {
                    var clocked = new ClockedDecisionJob(innerJob, () =>
                    {
                        if (Environment.CurrentManagedThreadId == mainThread) System.Threading.Interlocked.Increment(ref mainSteps);
                        if (mode == "clock-cut-offthread" && !innerJob.Validating) clock.Advance(45000);
                        else clock.Advance(1);
                    });
                    return active = new BackgroundDecisionJob(clocked, r => view.FaultReporter = r, null);
                },
                reason => throw new Exception("validation discarded: " + reason),
                d => { selected = d; acted++; }, () => true);
            runner.Start();
            if (mode == "natural-wall-expired") clock.Set(55001);
            DriveRunnerDeterministic(runner, clock, () => active, frameMs: 1);
            Check(acted == 1 && mainSteps == 0, "bg validation stepped on main thread: mode=" + mode + " main=" + mainSteps);
            if (mode == "natural-wall-expired")
            {
                Check(selected.SearchInfo.ValidationDeadline && selected.SearchInfo.UnscheduledNodes == 0,
                    "expired wall guard must stop validation before running reserve nodes: unscheduled=" + selected.SearchInfo.UnscheduledNodes);
                Check(selected.Action.Type == PlayerTaskType.END_TURN, "expired validation must keep safe pass fallback");
            }
            else
            {
                Check(!selected.SearchInfo.ValidationDeadline && selected.SearchInfo.ValidationCompared && selected.SearchInfo.UnscheduledNodes > 0,
                    "off-thread validation did not complete and account reserve nodes: mode=" + mode + " unscheduled=" + selected.SearchInfo.UnscheduledNodes);
                Check(selected.Action.Type == PlayerTaskType.MINION_ATTACK, "off-thread validation missed winning attack: mode=" + mode);
            }
        }

        // 2. Idle frame gap after worker finishes early is NOT billed and does NOT trigger a false ClockCut,
        //    and Deepest / PlanReused / Result are published cleanly before IsDone.
        {
            var profile = WithLiveBudget(NpcCatalog.All[0], 0.1, 0); // 100 ms turn budget -> 300 ms LateDecisionMilliseconds floor
            var game = BuildSimpleParityGame(123);
            var end = BotAction.From(EndTurnTask.Any(game.Player1));
            var clock = new FakeClock();
            int acted = 0;
            GoldenDecision chosen = null;
            var log = new List<string>();
            BackgroundDecisionJob active = null;
            var runner = new NpcTurnRunner(profile, "bg-idle-gap", () => clock.Now, () => acted < 1,
                () => new GoldenContext(2, 1, 71, profile),
                c =>
                {
                    var inner = new FastCompleteDepthJob(end, steps: 9, msPerStep: 10, clock: clock, deepest: 7, reused: true);
                    return active = new BackgroundDecisionJob(inner, null, null);
                },
                reason => throw new Exception("unexpected fallback: " + reason),
                d => { chosen = d; acted++; }, () => true, log.Add);
            runner.Start();
            // Advance past PreTurnPause without spending search time.
            for (int i = 0; runner.State != NpcTurnState.Thinking && i < 200; i++) { clock.Advance(100); runner.Tick(); }
            double thinkStart = clock.Now;
            runner.Tick(); // launches worker at thinkStart; worker runs 90 ms (9 x 10 ms) and finishes at thinkStart + 90.
            var spin = System.Diagnostics.Stopwatch.StartNew();
            while (active.OffloadRunning && spin.ElapsedMilliseconds < 5000) System.Threading.Thread.Sleep(1);
            Check(active.IsDone && active.Deepest == 7 && active.PlanReused && active.Result != null,
                "final snapshots must be published before IsDone");
            // Simulate a 260 ms idle frame gap after worker exit (pushing wall to thinkStart + 350 > 300 ms floor!).
            clock.Set(thinkStart + 350);
            runner.Tick(); // consumes finished decision -> WaitForIdle
            while (runner.Active) { clock.Advance(16); runner.Tick(); }
            Check(acted == 1 && !runner.ClockCut && runner.ClockCuts == 0,
                "post-completion idle gap caused false ClockCut! searchMs=" + runner.SearchMilliseconds);
            Check(runner.SearchMilliseconds <= 91, "post-completion idle gap was billed as search time: " + runner.SearchMilliseconds);
            Check(log.Any(l => l.Contains(" deepest=7 ") && l.Contains(" reuse=1 ")),
                "Deepest or PlanReused lost across IsDone boundary: " + string.Join(" | ", log));
        }

        // 3. BackgroundDecisionJob.WrapIfEligible gating rules (SynchronousNpc, BackgroundNpc, Ready/Done, already wrapped, Steam Deck parallel).
        {
            var game = BuildSimpleParityGame(456);
            var end = BotAction.From(EndTurnTask.Any(game.Player1));
            var unfinished = new CountingOwnerJob(end, 10);
            var doneJob = new CountingOwnerJob(end, 0);
            var deckParallel = new DeadlineJob(end, () => { });
            Check(ReferenceEquals(BackgroundDecisionJob.WrapIfEligible(unfinished, synchronousNpc: true, backgroundNpc: true, null, null), unfinished),
                "SynchronousNpc=true must not wrap");
            Check(ReferenceEquals(BackgroundDecisionJob.WrapIfEligible(unfinished, synchronousNpc: false, backgroundNpc: false, null, null), unfinished),
                "BackgroundNpc=false must not wrap");
            Check(ReferenceEquals(BackgroundDecisionJob.WrapIfEligible(doneJob, synchronousNpc: false, backgroundNpc: true, null, null), doneJob),
                "already-done job (e.g. ReadyNpcDecision) must not wrap");
            Check(ReferenceEquals(BackgroundDecisionJob.WrapIfEligible(deckParallel, synchronousNpc: false, backgroundNpc: true, null, null), deckParallel),
                "Steam Deck parallel lethal job (BackgroundClock/Waiting) must not wrap");
            var wrapped = BackgroundDecisionJob.WrapIfEligible(unfinished, synchronousNpc: false, backgroundNpc: true, null, null);
            Check(wrapped is BackgroundDecisionJob, "eligible live serial job should wrap in BackgroundDecisionJob");
            Check(ReferenceEquals(BackgroundDecisionJob.WrapIfEligible(wrapped, synchronousNpc: false, backgroundNpc: true, null, null), wrapped),
                "already-wrapped BackgroundDecisionJob must not double-wrap");
        }
        Console.WriteLine("PASS BackgroundDecisionJob pass validation off-thread/wall-guard, idle gap no-false-cut, snapshot ordering, and WrapIfEligible gate");
    }

    private sealed class FastCompleteDepthJob : IGoldenDecisionJob, INpcSearchDepth
    {
        private readonly BotAction action;
        private readonly int steps;
        private readonly double msPerStep;
        private readonly FakeClock clock;
        private int done;
        internal FastCompleteDepthJob(BotAction action, int steps, double msPerStep, FakeClock clock, int deepest, bool reused)
        { this.action = action; this.steps = steps; this.msPerStep = msPerStep; this.clock = clock; Deepest = deepest; PlanReused = reused; }
        public int Deepest { get; }
        public bool PlanReused { get; }
        public bool IsDone => done >= steps;
        public GoldenDecision Result => IsDone ? new GoldenDecision(action, 0, done, 1, "Nodes", null, null) : null;
        public string LethalResult => "none";
        public void StepNode() { done++; clock.Advance(msPerStep); }
    }

    // Regression tests from adversarial review:
    // (1) StopValidation() racing with inner finishing validation or transitioning out of validation (no NRE or double-count).
    // (2) Concurrent runner.Tick() / SyncOffload() while worker is inside StepNode() before returning DeferPlanCap (strictly monotonic).
    // (3) Overflow lethal steps past lethalBudget still charge late-lethal pool.
    // (4) begin(current) exceeding decisionLimit cuts without launching a worker step.
    // (5) Real SkilledPilot (with mistakes enabled) wrapped in BackgroundDecisionJob matches sync runner.
    private static void BackgroundAdversarialReviewRegressions()
    {
        var game = BuildSimpleParityGame(8181);
        var end = BotAction.From(EndTurnTask.Any(game.Player1));

        // 1. StopValidation() race: worker exits validation (completes OR transitions to non-validating phase) during JoinWorker().
        foreach (bool finishesOnExit in new[] { true, false })
        {
            var profile = WithLiveBudget(NpcCatalog.All[0], 45, 2);
            var clock = new FakeClock();
            var inStep = new System.Threading.ManualResetEventSlim(false);
            var finishStep = new System.Threading.ManualResetEventSlim(false);
            int acted = 0;
            GoldenDecision chosen = null;
            BackgroundDecisionJob active = null;
            var runner = new NpcTurnRunner(profile, "bg-stopval-race-" + finishesOnExit, () => clock.Now, () => acted < 1,
                () => new GoldenContext(2, 1, 71, profile),
                c =>
                {
                    var inner = new RacingValidationJob(end, finishesOnExit, inStep, finishStep);
                    return active = new BackgroundDecisionJob(inner, null, null);
                },
                reason => throw new Exception("StopValidation race fell back: " + reason),
                d => { chosen = d; acted++; }, () => true);
            runner.Start();
            for (int i = 0; runner.State != NpcTurnState.Thinking && i < 200; i++) { clock.Advance(100); runner.Tick(); }
            runner.Tick(); // starts validation offload while WallLeft > 0
            Check(inStep.Wait(5000), "validation worker did not reach gate");
            // Expire WallLeft while worker is inside its final validation step, then release while StopValidation() calls JoinWorker().
            clock.Set(2500);
            var releaseTask = System.Threading.Tasks.Task.Run(() => { System.Threading.Thread.Sleep(5); finishStep.Set(); });
            runner.Tick(); // sees publishedValidating == true && WallLeft <= 0 -> calls StopValidation() -> JoinWorker()!
            releaseTask.Wait(5000);
            while (runner.Active) { clock.Advance(16); runner.Tick(); }
            Check(acted == 1 && chosen != null, "StopValidation race failed to produce decision (finishes=" + finishesOnExit + ")");
            Check(finishesOnExit ? !chosen.SearchInfo.ValidationDeadline : chosen.Stop == "Clock",
                "StopValidation race unexpected outcome (finishes=" + finishesOnExit + "): stop=" + chosen.Stop + " deadline=" + chosen.SearchInfo.ValidationDeadline);
            Check(finishesOnExit ? (!runner.ClockCut && runner.ClockCuts == 0) : (runner.ClockCut && runner.ClockCuts == 1),
                "StopValidation ClockCut mismatch (finishes=" + finishesOnExit + "): cut=" + runner.ClockCut + " cuts=" + runner.ClockCuts);
        }

        // 2. Concurrent runner.Tick() / SyncOffload() while worker is inside StepNode() right before DeferPlanCap.
        {
            var profile = WithLiveBudget(NpcCatalog.All[0], 5, 0);
            var capsContended = new List<int>();
            var capsUncontended = new List<int>();
            int schedContended = -1, schedUncontended = -1;
            foreach (bool contend in new[] { false, true })
            {
                var clock = new FakeClock();
                var beforeDefer = new System.Threading.ManualResetEventSlim(false);
                var allowDefer = new System.Threading.ManualResetEventSlim(!contend);
                int acted = 0;
                BackgroundDecisionJob active = null;
                var caps = contend ? capsContended : capsUncontended;
                var runner = new NpcTurnRunner(profile, "bg-cap-race-" + contend, () => clock.Now, () => acted < 1,
                    () => new GoldenContext(2, 1, 71, profile),
                    c =>
                    {
                        var inner = new GatedDeferCapJob(end, () => clock.Advance(1.0), caps, lethalSteps: 40, planSteps: 50,
                            beforeDefer: contend ? beforeDefer : null, allowDefer: contend ? allowDefer : null);
                        return active = new BackgroundDecisionJob(inner, null, null);
                    },
                    reason => throw new Exception("unexpected fallback: " + reason),
                    d => acted++, () => true);
                runner.Start();
                if (contend)
                {
                    for (int i = 0; runner.State != NpcTurnState.Thinking && i < 200; i++) { clock.Advance(100); runner.Tick(); }
                    runner.Tick(); // launches worker -> runs 40 lethal steps -> blocks inside StepNode() right before DeferPlanCap
                    Check(beforeDefer.Wait(5000), "worker did not reach pre-DeferPlanCap gate");
                    // Pump main-thread Tick() (which calls SyncOffload()) WHILE worker is inside StepNode() before DeferPlanCap!
                    runner.Tick();
                    runner.Tick();
                    allowDefer.Set();
                }
                DriveRunnerDeterministic(runner, clock, () => active, frameMs: 16);
                var schedField = typeof(NpcTurnRunner).GetField("scheduler", BindingFlags.Instance | BindingFlags.NonPublic);
                int usedNodes = ((NodeScheduler)schedField.GetValue(runner)).Nodes;
                if (contend) schedContended = usedNodes; else schedUncontended = usedNodes;
            }
            Check(schedContended == schedUncontended && capsContended.SequenceEqual(capsUncontended),
                "concurrent SyncOffload during DeferPlanCap shifted accounting: sched=(" + schedUncontended + " vs " + schedContended
                + ") caps=(" + string.Join(",", capsUncontended) + " vs " + string.Join(",", capsContended) + ")");
        }

        // 3. Overflow lethal steps past lethalBudget still charge late-lethal pool when crossing nominalDeadlineMs.
        {
            var shortGuard = WithLiveBudget(NpcCatalog.All[0], 45, 2);
            var clock = new FakeClock();
            int acted = 0;
            BackgroundDecisionJob active = null;
            // lethalBudget = 500 + 128 = 628; use 700 lethal steps (1 ms each = 700 ms > 300 ms nominal) so the last 72
            // steps run through the owner overflow path while lethalPending == true.
            var runner = new NpcTurnRunner(shortGuard, "bg-overflow-lethal-pool", () => clock.Now, () => acted < 1,
                () => new GoldenContext(2, 1, 71, shortGuard),
                c =>
                {
                    var inner = new PlausibleLethalThenEndlessPlanJob(end, lethalSteps: 700, onStep: () => clock.Advance(1), findsLethal: true);
                    return active = new BackgroundDecisionJob(inner, null, null);
                },
                reason => throw new Exception("unexpected fallback: " + reason),
                d => acted++, () => true);
            runner.Start();
            clock.Set(2500); // past 2000 ms wall guard
            DriveRunnerDeterministic(runner, clock, () => active, frameMs: 10);
            Check(acted == 1 && runner.LethalFound && runner.LateExtendedDecisions == 1 && runner.LatePoolSpentMilliseconds >= 350,
                "overflow lethal steps failed to charge late-lethal pool: spent=" + runner.LatePoolSpentMilliseconds + " ext=" + runner.LateExtendedDecisions);
        }

        // 4. begin(current) advancing clock past decisionLimit must cut immediately without spawning any worker step.
        {
            var profile = WithLiveBudget(NpcCatalog.All[0], 0.5, 0); // 500 ms decision limit
            var clock = new FakeClock();
            int acted = 0, innerSteps = 0;
            BackgroundDecisionJob active = null;
            var runner = new NpcTurnRunner(profile, "bg-begin-expired", () => clock.Now, () => acted < 1,
                () => new GoldenContext(2, 1, 71, profile),
                c =>
                {
                    clock.Advance(600); // setup alone exceeded the 500 ms limit!
                    var inner = new ClockedDecisionJob(new CountingOwnerJob(end, 10),
                        () => System.Threading.Interlocked.Increment(ref innerSteps));
                    return active = new BackgroundDecisionJob(inner, null, null);
                },
                reason => new GoldenDecision(end, 0, 0, 0, "Clock", reason, null, "fallback"),
                d => acted++, () => true);
            runner.Start();
            DriveRunnerDeterministic(runner, clock, () => active, frameMs: 16);
            Check(acted == 1 && runner.ClockCut && innerSteps == 0,
                "expired begin(current) still stepped worker: steps=" + innerSteps + " cut=" + runner.ClockCut);
        }

        // 5. Real SkilledPilot (with mistake rules enabled) wrapped in BackgroundDecisionJob matches sync runner.
        {
            var profile = NpcCatalog.All[0];
            var skills = SkillCatalog.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", "npc", "skills-v1.json")));
            var skill = skills.Tiers[Math.Min(1, skills.Tiers.Count - 1)];
            var syncActions = new List<BotAction>();
            var bgActions = new List<BotAction>();
            int syncTurnNodes = 0, bgTurnNodes = 0;
            foreach (bool useBg in new[] { false, true })
            {
                var g = BuildSimpleParityGame(73737);
                var plain = new GoldenPilot(profile);
                var skilled = new GuardedSkilledPilot("npc.skilled-parity", new SkilledPilot(plain, null, skill, 73737), plain);
                var clock = new FakeClock();
                int idx = 0;
                BackgroundDecisionJob active = null;
                var acts = useBg ? bgActions : syncActions;
                var runner = new NpcTurnRunner(profile, "skilled-parity-" + useBg, () => clock.Now,
                    () => g.CurrentPlayer == g.Player1 && g.State == State.RUNNING,
                    () => new GoldenContext(g.Turn, ++idx, unchecked(997 * g.Turn + idx * 31), profile),
                    c =>
                    {
                        var view = skilled.Options.FairViewFactory(g, 1, c.ArtificialSeed, DeckStyle.Tempo);
                        var inner = skilled.Begin(view, c);
                        var clocked = new ClockedDecisionJob(inner, () => clock.Advance(0.5));
                        if (!useBg) return clocked;
                        return active = new BackgroundDecisionJob(clocked, r => view.FaultReporter = r, null);
                    },
                    reason => throw new Exception("unexpected skilled fallback: " + reason),
                    d => { acts.Add(d.Action); g.Process(d.Action.Resolve(g.Player1.Options())); },
                    () => true);
                runner.Start();
                DriveRunnerDeterministic(runner, clock, useBg ? () => active : (Func<BackgroundDecisionJob>)null, frameMs: 16);
                if (useBg) bgTurnNodes = runner.TurnSearchNodes; else syncTurnNodes = runner.TurnSearchNodes;
            }
            Check(syncActions.Count >= 2 && bgActions.Count == syncActions.Count
                && bgActions.Zip(syncActions, (a, b) => a.Equals(b)).All(x => x),
                "real SkilledPilot offload parity mismatch: sync=" + string.Join(",", syncActions) + " bg=" + string.Join(",", bgActions));
            Check(bgTurnNodes == syncTurnNodes,
                "real SkilledPilot offload node accounting mismatch: sync=" + syncTurnNodes + " bg=" + bgTurnNodes);
        }

        // 6. SyncOffload + UsedLatePool re-run AFTER observing job.IsDone (worker publishes final step + UsedLatePool between PollOffload and IsDone).
        {
            var profile = WithLiveBudget(NpcCatalog.All[0], 45, 1);
            var clock = new FakeClock();
            int acted = 0;
            GoldenDecision chosen = null;
            double completeAt = 0;
            var stub = new PostPollCompletionJob(end, clock, () => completeAt);
            var runner = new NpcTurnRunner(profile, "bg-post-poll-isdone", () => clock.Now, () => acted < 1,
                () => new GoldenContext(2, 1, 71, profile),
                c => stub,
                reason => throw new Exception("unexpected post-poll fallback: " + reason),
                d => { chosen = d; acted++; }, () => true);
            runner.Start();
            for (int i = 0; runner.State != NpcTurnState.Thinking && i < 200; i++) { clock.Advance(100); runner.Tick(); }
            // Move past TurnWallSeconds (1000 ms) so late-lethal pool applies.
            double pastWall = Math.Max(clock.Now, 1500);
            completeAt = pastWall + 450;
            clock.Set(pastWall);
            runner.Tick(); // launches stub at pastWall; stub finishes at pastWall + 450 (450 ms > 200 ms nominal).
            clock.Set(completeAt);
            runner.Tick(); // PollOffload sees old counters (0, UsedLatePool=false), then IsDone flips final counts + UsedLatePool=true!
            while (runner.Active) { clock.Advance(16); runner.Tick(); }
            Check(acted == 1 && chosen != null, "post-poll completion did not produce decision");
            Check(runner.TurnSearchNodes == 12, "post-IsDone SyncOffload missed final owner/lethal nodes: " + runner.TurnSearchNodes);
            Check(runner.LatePoolSpentMilliseconds > 0, "post-IsDone SyncOffload missed UsedLatePool: " + runner.LatePoolSpentMilliseconds);
        }

        // 7. OffloadSearchWindow clamps late-lethal pool extension to hard-deadline headroom (never enters 5 s reserve).
        {
            var profile = WithLiveBudget(NpcCatalog.All[0], 45, 1); // wall guard at 1000 ms
            var clock = new FakeClock();
            int acted = 0;
            double turnEndAt = 100000;
            BackgroundDecisionJob active = null;
            var runner = new NpcTurnRunner(profile, "bg-hard-deadline-clamp", () => clock.Now, () => acted < 1,
                () => new GoldenContext(2, 1, 71, profile),
                c =>
                {
                    var inner = new PlausibleLethalThenEndlessPlanJob(end, lethalSteps: 200, onStep: () => clock.Advance(10.0));
                    return active = new BackgroundDecisionJob(inner, null, null);
                },
                reason => new GoldenDecision(end, 0, 0, 0, "Clock", reason, null),
                d => acted++, () => true,
                turnDeadlineLeft: () => turnEndAt - clock.Now);
            runner.Start();
            for (int i = 0; runner.State != NpcTurnState.Thinking && i < 200; i++) { clock.Advance(100); runner.Tick(); }
            double pastWall = Math.Max(clock.Now, 1500);
            turnEndAt = pastWall + NpcTurnRunner.DeadlineReserveMilliseconds + 250; // 250 ms hard headroom (< 1500 ms pool!)
            clock.Set(pastWall);
            runner.Tick(); // starts worker: nominalRemaining (~200 ms) + clamped pool = 250 ms total -> stops at pastWall + 250!
            var spin = System.Diagnostics.Stopwatch.StartNew();
            while (active.OffloadRunning && spin.ElapsedMilliseconds < 5000) System.Threading.Thread.Sleep(1);
            Check(clock.Now >= pastWall + 240 && clock.Now <= pastWall + 260,
                "OffloadSearchWindow hard-deadline clamp wrong: stopped at +" + (clock.Now - pastWall) + " ms (expected ~250 ms)");
            active.StopOffload();
            runner.Cancel();
        }
        Console.WriteLine("PASS BackgroundDecisionJob adversarial regressions: StopValidation race, monotonic DeferPlanCap, overflow lethal pool, expired begin, real SkilledPilot parity, post-IsDone sync, and hard-deadline clamp");
    }

    private sealed class PostPollCompletionJob : IGoldenDecisionJob, INpcOffloadSearch, INpcLethalBound
    {
        private readonly BotAction action;
        private readonly FakeClock clock;
        private readonly Func<double> completeAt;
        private int state; // 0=idle, 1=running, 2=done
        private int ownerNodes, lethalNodes;
        private bool usedLatePool;
        private double finishedAt = -1;
        internal PostPollCompletionJob(BotAction action, FakeClock clock, Func<double> completeAt)
        { this.action = action; this.clock = clock; this.completeAt = completeAt; }
        public bool LethalPlausible => true;
        public bool OffloadRunning => state == 1;
        public bool HasInnerLethalSearch => true;
        public bool LethalActive => state == 1;
        public bool NeedsPlanCap => false;
        public bool OwnerBudgetExhausted => false;
        public bool UsedLatePool => usedLatePool;
        public bool LastStopCutWork => false;
        public int WorkerOwnerNodes => ownerNodes;
        public int WorkerLethalNodes => lethalNodes;
        public int WorkerValidationNodes => 0;
        public int InnerBackgroundNodes => 0;
        public double WorkerFinishedAt => finishedAt;
        public void ConfigureOffload(Func<double> c, int ob, int lb) { }
        public void ProvidePlanCap(int cap) { }
        public void StartOffload(double windowMs, bool validationMode, double nominalWindowMs) { state = 1; }
        public void PollOffload() { }
        public void StopOffload() { state = 2; }
        public bool IsDone
        {
            get
            {
                double target = completeAt();
                if (state == 1 && clock.Now >= target)
                {
                    // Simulate worker publishing final step + UsedLatePool + StateCompleted between PollOffload() and IsDone!
                    ownerNodes = 5;
                    lethalNodes = 7;
                    usedLatePool = true;
                    finishedAt = target;
                    state = 2;
                }
                return state == 2;
            }
        }
        public GoldenDecision Result => state == 2 ? new GoldenDecision(action, 0, 5, 1, "Nodes", null, null) : null;
        public string LethalResult => "none";
        public bool PlanReused => false;
        public void StepNode() { }
    }

    private sealed class RacingValidationJob : IGoldenDecisionJob, INpcPassValidation, INpcSearchContinuation
    {
        private readonly BotAction action;
        private readonly bool finishesOnExit;
        private readonly System.Threading.ManualResetEventSlim inStep;
        private readonly System.Threading.ManualResetEventSlim finishStep;
        private bool validating = true;
        private bool done;
        internal RacingValidationJob(BotAction action, bool finishesOnExit,
            System.Threading.ManualResetEventSlim inStep, System.Threading.ManualResetEventSlim finishStep)
        { this.action = action; this.finishesOnExit = finishesOnExit; this.inStep = inStep; this.finishStep = finishStep; }
        public bool Validating => validating && !done;
        public bool IsDone => done;
        public GoldenDecision Result { get; private set; }
        public string LethalResult => "none";
        public bool PlanReused => false;
        public void StepNode()
        {
            inStep.Set();
            finishStep.Wait(5000);
            validating = false;
            if (finishesOnExit)
            {
                Result = new GoldenDecision(action, 1, 1, 1, "Nodes", null, null);
                done = true;
            }
        }
        public GoldenDecision StopValidation()
        {
            // Mirrors GoldenDecisionJob/SkilledJob: calling StopValidation after validation already exited is invalid!
            if (!validating || done) throw new NullReferenceException("StopValidation called after validation already ended");
            validating = false; done = true;
            Result = new GoldenDecision(action, 0, 1, 1, "Clock", null, null);
            Result.SearchInfo.ValidationDeadline = true;
            return Result;
        }
        public GoldenDecision StopSearch(SearchStop stop)
        {
            validating = false; done = true;
            return Result = new GoldenDecision(action, 0, 1, 1, stop.ToString(), null, null);
        }
    }

    private sealed class GatedDeferCapJob : IGoldenDecisionJob, INpcLethalSearch, INpcPlanNodeCap, INpcSearchContinuation
    {
        private readonly BotAction action;
        private readonly Action step;
        private readonly List<int> caps;
        private readonly SteppedJob lethal;
        private readonly int planSteps;
        private readonly System.Threading.ManualResetEventSlim beforeDefer;
        private readonly System.Threading.ManualResetEventSlim allowDefer;
        private Func<int> capFn;
        private int planned;
        private bool gotCap, gated;
        internal GatedDeferCapJob(BotAction action, Action step, List<int> caps, int lethalSteps, int planSteps,
            System.Threading.ManualResetEventSlim beforeDefer, System.Threading.ManualResetEventSlim allowDefer)
        {
            this.action = action; this.step = step; this.caps = caps; this.planSteps = planSteps;
            this.beforeDefer = beforeDefer; this.allowDefer = allowDefer;
            lethal = new SteppedJob(step, lethalSteps);
        }
        public INodeJob LethalSearch => lethal;
        public void CapPlanNodes(Func<int> cap) { capFn = cap; }
        public bool IsDone { get; private set; }
        public GoldenDecision Result { get; private set; }
        public string LethalResult => lethal.IsDone ? "none" : "incomplete";
        public bool PlanReused => false;
        public void StepNode()
        {
            if (IsDone) return;
            if (!lethal.IsDone) { lethal.StepNode(); return; }
            if (!gotCap)
            {
                if (!gated && beforeDefer != null)
                {
                    gated = true;
                    beforeDefer.Set();
                    allowDefer.Wait(5000);
                }
                int live = capFn?.Invoke() ?? -1;
                if (live == NpcTurnRunner.DeferPlanCap) return;
                caps.Add(live);
                gotCap = true;
            }
            planned++; step();
            if (planned >= planSteps)
            {
                IsDone = true;
                Result = new GoldenDecision(action, 0, planned, 1, "Nodes", null, null);
                Result.SearchInfo.PlanNodeCap = caps.Count > 0 ? caps[caps.Count - 1] : 0;
            }
        }
        public GoldenDecision StopSearch(SearchStop stop)
        {
            IsDone = true;
            return Result = new GoldenDecision(action, 0, planned, 1, stop.ToString(), null, null);
        }
    }

    private sealed class Job : IGoldenDecisionJob
    {
        private readonly Rig rig;
        private int nodes;
        internal Job(Rig rig) { this.rig = rig; }
        public bool IsDone => nodes == 7;
        public GoldenDecision Result => new GoldenDecision(rig.Action, 1, nodes, 1, "Nodes", null, null);
        public string LethalResult => "none";
        public bool PlanReused => false;
        public void StepNode() { nodes++; rig.Steps++; rig.Now += rig.NodeCost; if (rig.ThrowSearch) { rig.ThrowSearch = false; throw new InvalidOperationException("injected-search"); } if (rig.ThrowWrapped) { rig.ThrowWrapped = false; throw new SimulationFailureException(rig.Action, new InvalidOperationException("injected-original")); } }
    }

    private sealed class Rig
    {
        internal double Now, NodeCost = 3;
        internal int Steps;
        internal bool Idle = true, ThrowAct, ThrowFallback, ThrowSearch, ThrowWrapped, SpendFallback;
        internal string Busy;
        internal readonly List<string> Actions = new List<string>(), Fallbacks = new List<string>(), Log = new List<string>();
        internal readonly NpcTurnRunner Runner;
        internal readonly BotAction Action;
        internal Rig(NpcProfile profile, int? turnNodes = null)
        {
            var game = new SabberStoneCore.Model.Game(new GameConfig { Player1HeroClass = CardClass.MAGE, Player2HeroClass = CardClass.MAGE });
            Action = BotAction.From(EndTurnTask.Any(game.Player2));
            Runner = new NpcTurnRunner(profile, "same-match", () => Now, () => Actions.Count < 30,
                () => new GoldenContext(2, Actions.Count + 1, 997 * 2 + (Actions.Count + 1) * 31, profile),
                ctx => new Job(this), reason => { Fallbacks.Add(reason); if (SpendFallback) Check(Runner.SpendFallbackNode(), "fallback reservation unavailable"); if (ThrowFallback) throw new IOException("fallback failed"); return new GoldenDecision(Action, 0, 0, 0, "Forced", reason, null, "fallback"); },
                decision => { Actions.Add(decision.Action.ToString()); if (ThrowAct) throw new IOException("send failed"); }, () => Idle, Log.Add, turnNodes: turnNodes,
                busyReason: () => Busy);
            Runner.Start();
            Check(Runner.ArtificialDelayMilliseconds >= profile.Personality.PreTurnMinSeconds * 1000
                && Runner.ArtificialDelayMilliseconds <= profile.Personality.PreTurnMaxSeconds * 1000, "wrong profile pacing");
        }
        internal void Run(bool sync, double frame = 10)
        {
            if (sync) Runner.RunSynchronously();
            else for (int i = 0; Runner.Active && i < 10000; i++) { Now += frame; Runner.Tick(); }
            Check(!Runner.Active, "runner did not finish");
        }
    }
}
