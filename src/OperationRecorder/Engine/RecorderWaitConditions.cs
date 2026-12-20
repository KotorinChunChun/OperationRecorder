using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace OpRec
{
    internal sealed record RecordedWaitCandidate(WaitTarget OriginTarget, WaitTarget NextTarget, WaitClause Clause,
        WaitObservation Observation, string Source = "manual-observation", bool Confirmed = false);

    // 振り分けスレッドで、前の入力から次の入力までの観測を保持する。
    internal sealed class RecordedWaitInterval
    {
        sealed record TargetRun(WaitNode Node, WaitRequirement Requirement, long? LastUnmet, long? FirstMet,
            bool InitiallyMet, bool CurrentlyMet);
        readonly Dictionary<long, TargetRun> targets = new();
        readonly long initialCheck;
        readonly bool startedLate;
        readonly WaitTarget originTarget;
        bool gap;
        string failureReason;
        long lastCheck;
        internal long Origin { get; }
        internal long Deadline => Origin + WaitConditionEvaluator.DefaultTimeoutMs;

        internal RecordedWaitInterval(long origin, long ms, WaitSnapshot snapshot, long handle)
        {
            Origin = origin;
            initialCheck = lastCheck = ms;
            startedLate = ms - origin > WaitConditionEvaluator.PollIntervalMs;
            gap = !snapshot.Complete;
            failureReason = snapshot.Reason;
            if (gap) return;
            originTarget = snapshot.Nodes.SingleOrDefault(node => node.Instance == handle)?.Target;
            foreach (var node in snapshot.Nodes)
            {
                if (snapshot.Nodes.Count(other => WaitSnapshot.Matches(node.Target, other.Target)) != 1) continue;
                var requirement = node.Target.Role == WaitRole.OwnedWindow ? WaitRequirement.Closed : WaitRequirement.VisibleAndEnabled;
                bool met = requirement != WaitRequirement.Closed && node.Visible && node.Enabled;
                targets.Add(node.Instance, new(node, requirement, met ? null : ms, met ? ms : null, met, met));
            }
        }

        internal void Observe(long ms, WaitSnapshot snapshot)
        {
            if (ms < lastCheck || ms >= Deadline) return;
            lastCheck = ms;
            if (!snapshot.Complete) { gap = true; failureReason = snapshot.Reason; return; }
            foreach (var handle in targets.Keys.ToArray())
            {
                var run = targets[handle];
                var matched = snapshot.Nodes.Where(node => WaitSnapshot.Matches(run.Node.Target, node.Target)).Take(2).ToArray();
                if (matched.Length > 1 || matched.Length == 0 && run.Requirement != WaitRequirement.Closed ||
                    matched.Length == 1 && (matched[0].Instance != handle || matched[0].Parent != run.Node.Parent))
                { targets.Remove(handle); continue; }
                bool met = run.Requirement == WaitRequirement.Closed ? matched.Length == 0 : matched[0].Visible && matched[0].Enabled;
                if (!met)
                    targets[handle] = run with { LastUnmet = ms, FirstMet = null, CurrentlyMet = false };
                else if (!run.CurrentlyMet)
                    targets[handle] = run with { FirstMet = ms, CurrentlyMet = true };
            }
        }

        internal RecordedWaitCandidate[] Finish(long nextInput, long handle, bool readyAtInput)
        {
            if (nextInput <= Origin || nextInput >= Deadline || lastCheck > nextInput || originTarget == null ||
                !targets.TryGetValue(handle, out var next)) return [];
            return targets.Values.Where(run => run.Node.Instance == handle || run.CurrentlyMet && !run.InitiallyMet)
                .OrderByDescending(run => run.Node.Instance == handle).ThenByDescending(run => run.FirstMet).Take(16)
                .Select(run => new RecordedWaitCandidate(originTarget, next.Node.Target, new(run.Node.Target, run.Requirement),
                    new(gap ? WaitStatus.Unknown : run.CurrentlyMet && (run.Node.Instance != handle || readyAtInput)
                            ? WaitStatus.Met : WaitStatus.Unmet,
                        Origin, initialCheck, run.LastUnmet, run.FirstMet, nextInput, run.InitiallyMet,
                        startedLate, gap, gap ? failureReason ?? "observation-gap" : null, Deadline))).ToArray();
        }

        internal void ForgetControl(long handle)
        {
            if (targets.TryGetValue(handle, out var run) && run.Node.Target.Role == WaitRole.Control)
                targets.Remove(handle);
        }

        internal WaitObservation Diagnostic(long nextInput)
        {
            if (nextInput <= Origin) return null;
            if (nextInput >= Deadline) return new(WaitStatus.TimedOutUnknown, Origin, initialCheck, NextInputMs: nextInput,
                StartedLate: startedLate, ObservationGap: gap, Reason: "manual-interval-ended", DeadlineMs: Deadline);
            if (lastCheck > nextInput || gap) return new(WaitStatus.Unknown, Origin, initialCheck, NextInputMs: nextInput,
                StartedLate: startedLate, ObservationGap: true, Reason: failureReason ?? "condition-unproven", DeadlineMs: Deadline);
            return null;
        }
    }

    public sealed partial class Recorder
    {
        RecordedWaitInterval waitInterval;
        IntPtr waitRoot;
        uint waitPid;
        long nextWaitPoll;

        void RecordWaitCandidates(Dictionary<string, object> result, Raw input, IntPtr root, IntPtr handle, uint pid)
        {
            var sample = input.InputState;
            var sampledTarget = handle == root ? sample?.Window : sample?.Control;
            bool targetKnown = sampledTarget != null && sampledTarget.Handle == handle && sampledTarget.Root == root && sampledTarget.Pid == pid;
            if (targetKnown && waitRoot == root && waitPid == pid)
            {
                var candidates = waitInterval?.Finish(input.Ts, handle.ToInt64(),
                    sampledTarget.State.Visible && sampledTarget.State.Enabled && !sampledTarget.State.Minimized);
                if (candidates?.Length > 0)
                    result["waitCandidates"] = JsonSerializer.SerializeToElement(candidates, WaitConditionEvaluator.Json);
                var diagnostic = waitInterval?.Diagnostic(input.Ts);
                if (diagnostic != null)
                    result["waitObservation"] = JsonSerializer.SerializeToElement(diagnostic, WaitConditionEvaluator.Json);
            }
            waitInterval = null;
            if (!targetKnown || !InScope(root)) return;
            waitRoot = root;
            waitPid = pid;
            var snapshot = ReadWaitSnapshot();
            long now = sw.ElapsedMilliseconds;
            waitInterval = new(input.Ts, now, snapshot, handle.ToInt64());
            nextWaitPoll = now + WaitConditionEvaluator.PollIntervalMs;
        }

        WaitSnapshot ReadWaitSnapshot() => InScope(waitRoot)
            ? NativeWaitSnapshot.ReadScoped(waitRoot, waitPid, Mode != CaptureMode.Window, hwnd => InScope(hwnd))
            : new(false, null, "scope-unavailable");

        void ObservePendingWait(Raw notification = null)
        {
            long now = sw.ElapsedMilliseconds;
            if (waitInterval == null || now >= waitInterval.Deadline) return;
            if (notification != null)
            {
                // 破棄済みHWNDも起点と同じ範囲だった可能性があるため、現在の構成を再取得する。
                if (notification.Type == RawType.WindowDestroy)
                {
                    if (notification.Fg == waitRoot) { waitInterval = null; return; }
                    waitInterval.ForgetControl(notification.Fg.ToInt64());
                }
                else if (WinUtil.PidOf(notification.Fg) != waitPid ||
                    !NativeWaitSnapshot.Related(waitRoot, notification.Fg, Mode != CaptureMode.Window)) return;
            }
            else if (now < nextWaitPoll) return;
            var snapshot = ReadWaitSnapshot();
            now = sw.ElapsedMilliseconds;
            waitInterval.Observe(now, snapshot);
            nextWaitPoll = now + WaitConditionEvaluator.PollIntervalMs;
        }
    }
}
