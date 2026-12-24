using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

// Runs a live Golden/Skilled decision job on a single background worker thread via INpcOffloadSearch,
// keeping Unity's main thread free for smooth rendering while preserving exact NodeScheduler, lethalScheduler,
// pass-validation, late-lethal-pool, and live plan-node-cap parity with the main-thread runner.
//
// Threading invariant (single owner of `inner`):
//   - While workerState == StateRunning, ONLY the worker thread may read or mutate `inner`.
//   - All properties exposed to the main thread read Volatile snapshots published by the worker.
//   - Main-thread handoffs (LivePlanNodes, StopSearch, StopValidation) run ONLY when the worker is paused or joined.
internal sealed class BackgroundDecisionJob : IGoldenDecisionJob, INpcThinkingCandidates,
    INpcSearchContinuation, INpcPassValidation, INpcPlanNodeCap, INpcOffloadSearch,
    INpcSearchDepth, INpcLethalBound
{
    private const int StateIdle = 0;
    private const int StateRunning = 1;
    private const int StatePaused = 2;
    private const int StateCompleted = 3;
    private const int StateFaulted = 4;

    private const int PauseNone = 0;
    private const int PauseNeedsPlanCap = 1;
    private const int PauseEnteringValidation = 2;
    private const int PauseDeadlineReached = 3;
    private const int PauseOwnerBudgetExhausted = 4;
    private const int PauseFaulted = 5;

    private readonly IGoldenDecisionJob inner;
    private readonly Action<string> originalFaultReporter;
    private readonly List<string> bufferedFaults = new List<string>();
    private readonly object faultLock = new object();
    private readonly bool lethalPlausible;
    private readonly bool hasInnerLethalSearch;
    private readonly bool hasInnerBackground;

    private Func<double> clock = DefaultClock;
    private int ownerBudget = int.MaxValue;
    private int lethalBudget = int.MaxValue;

    private Task worker;
    private int workerState;
    private int pauseReason;
    private int cancelled;
    private int workerOwnerNodes;
    private int workerLethalNodes;
    private int workerValidationNodes;
    private int usedLatePool;
    private long deadlineBits = BitConverter.DoubleToInt64Bits(double.PositiveInfinity);
    private long nominalDeadlineBits = BitConverter.DoubleToInt64Bits(double.PositiveInfinity);
    private long workerFinishedAtBits = BitConverter.DoubleToInt64Bits(-1.0);
    private bool runValidationMode;

    // Deferred plan-cap handoff: only written on main thread while paused, read/cleared on worker thread while running.
    private bool hasProvidedCap;
    private int providedCap;
    private bool needsPlanCap;

    private Exception workerError;
    private BotAction[] publishedCandidates = Array.Empty<BotAction>();
    private string publishedLethalResult = "unavailable";
    private bool publishedPlanReused;
    private int publishedDeepest;
    private int publishedBackgroundNodes;
    private bool publishedLethalActive;
    private bool publishedValidating;
    private GoldenDecision publishedResult;
    private bool lastStopCutWork;

    internal BackgroundDecisionJob(IGoldenDecisionJob inner,
        Action<Action<string>> rebindFaultReporter, Action<string> originalFaultReporter)
    {
        this.inner = inner ?? throw new ArgumentNullException(nameof(inner));
        this.originalFaultReporter = originalFaultReporter;
        this.lethalPlausible = (inner as INpcLethalBound)?.LethalPlausible == true;
        var initLethal = (inner as INpcLethalSearch)?.LethalSearch;
        this.hasInnerLethalSearch = initLethal != null;
        this.hasInnerBackground = (inner as INpcBackgroundSearch)?.BackgroundClock == true;
        rebindFaultReporter?.Invoke(BufferFault);
        PublishSnapshots();
        if (inner.IsDone)
        {
            Volatile.Write(ref publishedResult, inner.Result);
            Volatile.Write(ref workerState, StateCompleted);
        }
    }

    internal static IGoldenDecisionJob WrapIfEligible(IGoldenDecisionJob job, bool synchronousNpc, bool backgroundNpc,
        Action<Action<string>> rebindFaultReporter, Action<string> originalFaultReporter)
    {
        if (!synchronousNpc && backgroundNpc && job != null && !job.IsDone
            && !(job is INpcOffloadSearch)
            && !((job is INpcBackgroundSearch bg) && (bg.BackgroundClock || bg.Waiting)))
            return new BackgroundDecisionJob(job, rebindFaultReporter, originalFaultReporter);
        return job;
    }

    private static double DefaultClock() => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;

    private void BufferFault(string line)
    {
        if (string.IsNullOrEmpty(line)) return;
        lock (faultLock) bufferedFaults.Add(line);
    }

    private void DrainFaults()
    {
        if (originalFaultReporter == null) return;
        string[] copy;
        lock (faultLock)
        {
            if (bufferedFaults.Count == 0) return;
            copy = bufferedFaults.ToArray();
            bufferedFaults.Clear();
        }
        for (int i = 0; i < copy.Length; i++) originalFaultReporter(copy[i]);
    }

    private static BotAction[] SnapshotCandidates(IGoldenDecisionJob job)
    {
        var list = (job as INpcThinkingCandidates)?.Candidates;
        if (list == null || list.Count == 0) return Array.Empty<BotAction>();
        var copy = new BotAction[list.Count];
        for (int i = 0; i < list.Count; i++) copy[i] = list[i];
        return copy;
    }

    // Must only be called on the worker thread, or on the main thread when the worker is not running.
    private void PublishSnapshots()
    {
        Volatile.Write(ref publishedCandidates, SnapshotCandidates(inner));
        Volatile.Write(ref publishedLethalResult, inner.LethalResult);
        Volatile.Write(ref publishedPlanReused, inner.PlanReused);
        Volatile.Write(ref publishedDeepest, (inner as INpcSearchDepth)?.Deepest ?? 0);
        Volatile.Write(ref publishedBackgroundNodes, (inner as INpcBackgroundSearch)?.BackgroundNodes ?? 0);
        bool done = inner.IsDone;
        bool validating = !done && (inner as INpcPassValidation)?.Validating == true;
        Volatile.Write(ref publishedValidating, validating);
        var currentLethal = (inner as INpcLethalSearch)?.LethalSearch;
        bool lethalActive = !done && !validating && (
            (currentLethal != null && !currentLethal.IsDone)
            || (inner as INpcBackgroundSearch)?.BackgroundRunning == true);
        Volatile.Write(ref publishedLethalActive, lethalActive);
    }

    private int ResolvePlanCap()
    {
        if (hasProvidedCap)
        {
            hasProvidedCap = false;
            return providedCap;
        }
        needsPlanCap = true;
        return NpcTurnRunner.DeferPlanCap;
    }

    private void RunWorker()
    {
        int finalState = StatePaused;
        try
        {
            int localOwnerNodes = Volatile.Read(ref workerOwnerNodes);
            int localLethalNodes = Volatile.Read(ref workerLethalNodes);
            int localValidationNodes = Volatile.Read(ref workerValidationNodes);
            double deadlineMs = BitConverter.Int64BitsToDouble(Volatile.Read(ref deadlineBits));
            double nominalDeadlineMs = BitConverter.Int64BitsToDouble(Volatile.Read(ref nominalDeadlineBits));
            int stepsInThisRun = 0;
            int localPause = PauseNone;
            bool pendingOwnerStep = false;

            try
            {
                if (runValidationMode)
                {
                    while (!inner.IsDone && Volatile.Read(ref cancelled) == 0)
                    {
                        if ((inner as INpcPassValidation)?.Validating != true) break;
                        if (clock() >= deadlineMs)
                        {
                            localPause = PauseDeadlineReached;
                            break;
                        }
                        localValidationNodes++;
                        Interlocked.Exchange(ref workerValidationNodes, localValidationNodes);
                        inner.StepNode();
                        stepsInThisRun++;
                        if (stepsInThisRun == 1 || (stepsInThisRun & 31) == 0)
                            PublishSnapshots();
                    }
                }
                else
                {
                    while (!inner.IsDone && Volatile.Read(ref cancelled) == 0)
                    {
                        if ((inner as INpcPassValidation)?.Validating == true)
                        {
                            localPause = PauseEnteringValidation;
                            break;
                        }
                        if (stepsInThisRun > 0 && clock() >= deadlineMs)
                        {
                            localPause = PauseDeadlineReached;
                            break;
                        }

                        // Separate serial lethal/recheck budget (matches NpcTurnRunner.lethalScheduler).
                        var currentLethal = (inner as INpcLethalSearch)?.LethalSearch;
                        bool lethalPending = currentLethal != null && !currentLethal.IsDone;
                        bool preparing = (inner as INpcPreparedDecision)?.Preparing == true;
                        if (lethalPending
                            && (!preparing || localOwnerNodes >= ownerBudget)
                            && localLethalNodes < lethalBudget)
                        {
                            if (clock() >= nominalDeadlineMs)
                                Interlocked.Exchange(ref usedLatePool, 1);
                            localLethalNodes++;
                            Interlocked.Exchange(ref workerLethalNodes, localLethalNodes);
                            currentLethal.StepNode();
                            stepsInThisRun++;
                            if (clock() >= nominalDeadlineMs)
                                Interlocked.Exchange(ref usedLatePool, 1);
                            bool stillLethal = !currentLethal.IsDone;
                            Volatile.Write(ref publishedLethalActive, stillLethal);
                            if (stepsInThisRun == 1 || (stepsInThisRun & 31) == 0 || !stillLethal)
                                PublishSnapshots();
                            continue;
                        }

                        // Completing a proven lethal is bookkeeping, even after owner allocation is exhausted.
                        if ((hasInnerLethalSearch || hasInnerBackground) && inner.LethalResult == "found" && !inner.IsDone)
                        {
                            inner.StepNode();
                            if (needsPlanCap)
                            {
                                needsPlanCap = false;
                                localPause = PauseNeedsPlanCap;
                                break;
                            }
                            stepsInThisRun++;
                            if ((inner as INpcPassValidation)?.Validating == true)
                            {
                                localPause = PauseEnteringValidation;
                                break;
                            }
                            PublishSnapshots();
                            if (inner.IsDone) break;
                            continue;
                        }

                        // Once lethal search is finished, ordinary planning must never spend a lethal-only extension
                        // (late-lethal pool or DecisionFloor lethal floor).
                        if (!lethalPending && stepsInThisRun > 0 && clock() >= Math.Min(deadlineMs, nominalDeadlineMs))
                        {
                            localPause = PauseDeadlineReached;
                            break;
                        }

                        // Owner budget exhausted: park so main thread runs StopSearch(SearchStop.Nodes).
                        if (localOwnerNodes >= ownerBudget)
                        {
                            localPause = PauseOwnerBudgetExhausted;
                            break;
                        }

                        // Overflow lethal or preparing steps while lethal is still pending can cross nominalDeadlineMs.
                        if (lethalPending && clock() >= nominalDeadlineMs)
                            Interlocked.Exchange(ref usedLatePool, 1);

                        // Publish workerOwnerNodes monotonically: commit on return (when not deferred) or in catch
                        // (matching NodeScheduler.Step charging faulting nodes) so SyncOffload never sees a rollback.
                        pendingOwnerStep = true;
                        inner.StepNode();
                        pendingOwnerStep = false;
                        if (needsPlanCap)
                        {
                            needsPlanCap = false;
                            localPause = PauseNeedsPlanCap;
                            break;
                        }
                        localOwnerNodes++;
                        Interlocked.Exchange(ref workerOwnerNodes, localOwnerNodes);
                        if (lethalPending && clock() >= nominalDeadlineMs)
                            Interlocked.Exchange(ref usedLatePool, 1);
                        stepsInThisRun++;
                        if ((inner as INpcPassValidation)?.Validating == true)
                        {
                            localPause = PauseEnteringValidation;
                            break;
                        }
                        if (stepsInThisRun == 1 || (stepsInThisRun & 31) == 0)
                            PublishSnapshots();
                    }
                }

                PublishSnapshots();
                if (inner.IsDone)
                {
                    Volatile.Write(ref publishedResult, inner.Result);
                    finalState = StateCompleted;
                    localPause = PauseNone;
                }
                else
                {
                    finalState = StatePaused;
                }
                Volatile.Write(ref pauseReason, localPause);
            }
            catch (Exception error) when (!(error is OutOfMemoryException))
            {
                if (pendingOwnerStep)
                {
                    pendingOwnerStep = false;
                    localOwnerNodes++;
                    Interlocked.Exchange(ref workerOwnerNodes, localOwnerNodes);
                }
                Volatile.Write(ref workerError, error);
                Volatile.Write(ref pauseReason, PauseFaulted);
                finalState = StateFaulted;
            }
        }
        finally
        {
            // Publish worker finish timestamp and all snapshots BEFORE releasing workerState.
            Interlocked.Exchange(ref workerFinishedAtBits, BitConverter.DoubleToInt64Bits(clock()));
            Volatile.Write(ref workerState, finalState);
        }
    }

    private void JoinWorker()
    {
        Interlocked.Exchange(ref cancelled, 1);
        var task = worker;
        if (task != null && !task.IsCompleted)
        {
            try { task.Wait(); }
            catch (AggregateException) { }
        }
        worker = null;
        DrainFaults();
    }

    private void RethrowIfFaulted()
    {
        var error = Volatile.Read(ref workerError);
        if (error != null)
        {
            Volatile.Write(ref workerError, null);
            throw error;
        }
    }

    // IGoldenDecisionJob (all properties read thread-safe snapshots; never touch `inner` while running)
    public bool IsDone => Volatile.Read(ref workerState) == StateCompleted;
    public GoldenDecision Result
    {
        get
        {
            if (IsDone) DrainFaults();
            return Volatile.Read(ref publishedResult);
        }
    }
    public string LethalResult => Volatile.Read(ref publishedLethalResult);
    public bool PlanReused => Volatile.Read(ref publishedPlanReused);

    // Direct StepNode calls (outside NpcTurnRunner) never step `inner` synchronously on the caller's thread.
    public void StepNode()
    {
        if (IsDone || OffloadRunning) return;
        RethrowIfFaulted();
        StartOffload(NpcTurnRunner.TurnSearchMilliseconds, Validating, double.PositiveInfinity);
    }

    // INpcThinkingCandidates
    public IReadOnlyList<BotAction> Candidates => Volatile.Read(ref publishedCandidates);

    // INpcPlanNodeCap: defers evaluation until the inner job actually builds its planner/probe.
    public void CapPlanNodes(Func<int> cap)
    {
        if (cap == null) return;
        (inner as INpcPlanNodeCap)?.CapPlanNodes(ResolvePlanCap);
    }

    // INpcOffloadSearch
    public bool OffloadRunning => Volatile.Read(ref workerState) == StateRunning;
    public bool HasInnerLethalSearch => hasInnerLethalSearch;
    public bool LethalActive => Volatile.Read(ref publishedLethalActive);
    public bool NeedsPlanCap => Volatile.Read(ref workerState) == StatePaused
        && Volatile.Read(ref pauseReason) == PauseNeedsPlanCap;
    public bool OwnerBudgetExhausted => Volatile.Read(ref workerState) == StatePaused
        && Volatile.Read(ref pauseReason) == PauseOwnerBudgetExhausted;
    public bool UsedLatePool => Volatile.Read(ref usedLatePool) != 0;
    public bool LastStopCutWork => lastStopCutWork;
    public int WorkerOwnerNodes => Volatile.Read(ref workerOwnerNodes);
    public int WorkerLethalNodes => Volatile.Read(ref workerLethalNodes);
    public int WorkerValidationNodes => Volatile.Read(ref workerValidationNodes);
    public int InnerBackgroundNodes => Volatile.Read(ref publishedBackgroundNodes);
    public double WorkerFinishedAt => BitConverter.Int64BitsToDouble(Volatile.Read(ref workerFinishedAtBits));

    // Telemetry / tests: total worker steps executed on the background thread.
    internal int WorkerNodes => WorkerOwnerNodes + WorkerLethalNodes + WorkerValidationNodes;

    public void ConfigureOffload(Func<double> clock, int ownerBudget, int lethalBudget)
    {
        this.clock = clock ?? DefaultClock;
        this.ownerBudget = Math.Max(0, ownerBudget);
        this.lethalBudget = Math.Max(0, lethalBudget);
    }

    public void ProvidePlanCap(int cap)
    {
        providedCap = cap;
        hasProvidedCap = true;
        Volatile.Write(ref pauseReason, PauseNone);
    }

    public void StartOffload(double windowMilliseconds, bool validationMode, double nominalWindowMilliseconds)
    {
        int state = Volatile.Read(ref workerState);
        if (state == StateCompleted || state == StateRunning || state == StateFaulted) return;
        lastStopCutWork = false;
        double now = clock();
        double deadline = double.IsPositiveInfinity(windowMilliseconds) || double.IsNaN(windowMilliseconds)
            ? double.PositiveInfinity
            : now + Math.Max(0, windowMilliseconds);
        double nominalDeadline = double.IsPositiveInfinity(nominalWindowMilliseconds) || double.IsNaN(nominalWindowMilliseconds)
            ? double.PositiveInfinity
            : now + Math.Max(0, nominalWindowMilliseconds);
        Interlocked.Exchange(ref deadlineBits, BitConverter.DoubleToInt64Bits(deadline));
        Interlocked.Exchange(ref nominalDeadlineBits, BitConverter.DoubleToInt64Bits(nominalDeadline));
        runValidationMode = validationMode;
        Volatile.Write(ref pauseReason, PauseNone);
        Interlocked.Exchange(ref cancelled, 0);
        Interlocked.Exchange(ref workerFinishedAtBits, BitConverter.DoubleToInt64Bits(-1.0));
        Volatile.Write(ref workerState, StateRunning);
        worker = Task.Run(RunWorker);
    }

    public void PollOffload()
    {
        DrainFaults();
        if (OffloadRunning) return;
        RethrowIfFaulted();
    }

    public void StopOffload()
    {
        JoinWorker();
        (inner as INpcBackgroundSearch)?.StopBackground();
    }

    // INpcSearchContinuation
    public GoldenDecision StopSearch(SearchStop stop)
    {
        lastStopCutWork = false;
        JoinWorker();
        RethrowIfFaulted();
        if (inner.IsDone)
        {
            PublishSnapshots();
            var done = inner.Result;
            Volatile.Write(ref publishedResult, done);
            Volatile.Write(ref pauseReason, PauseNone);
            Volatile.Write(ref workerState, StateCompleted);
            return done;
        }
        lastStopCutWork = true;
        var decision = (inner as INpcSearchContinuation)?.StopSearch(stop);
        PublishSnapshots();
        if (decision != null || inner.IsDone)
        {
            var final = decision ?? inner.Result;
            Volatile.Write(ref publishedResult, final);
            Volatile.Write(ref pauseReason, PauseNone);
            Volatile.Write(ref workerState, StateCompleted);
            return final;
        }
        Volatile.Write(ref pauseReason, Validating ? PauseEnteringValidation : PauseNone);
        Volatile.Write(ref workerState, StatePaused);
        return null;
    }

    // INpcPassValidation
    public bool Validating => Volatile.Read(ref publishedValidating);
    public GoldenDecision StopValidation()
    {
        lastStopCutWork = false;
        JoinWorker();
        RethrowIfFaulted();
        if (inner.IsDone)
        {
            PublishSnapshots();
            var done = inner.Result;
            Volatile.Write(ref publishedResult, done);
            Volatile.Write(ref pauseReason, PauseNone);
            Volatile.Write(ref workerState, StateCompleted);
            return done;
        }
        lastStopCutWork = true;
        GoldenDecision decision = (inner as INpcPassValidation)?.Validating == true
            ? ((INpcPassValidation)inner).StopValidation()
            : (inner as INpcSearchContinuation)?.StopSearch(SearchStop.Clock);
        PublishSnapshots();
        if (decision != null || inner.IsDone)
        {
            var final = decision ?? inner.Result;
            Volatile.Write(ref publishedResult, final);
            Volatile.Write(ref pauseReason, PauseNone);
            Volatile.Write(ref workerState, StateCompleted);
            return final;
        }
        Volatile.Write(ref pauseReason, Validating ? PauseEnteringValidation : PauseNone);
        Volatile.Write(ref workerState, StatePaused);
        return null;
    }

    // INpcSearchDepth & INpcLethalBound
    public int Deepest => Volatile.Read(ref publishedDeepest);
    public bool LethalPlausible => lethalPlausible;
}
