using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace OpRec
{
    public enum WaitState { Unknown, Unmet, Met }
    public enum WaitRole { Root, Control, OwnedWindow }
    public enum WaitRequirement { Visible, VisibleAndEnabled, Closed }
    public enum WaitStatus { Unknown, Unmet, Met, TimedOutUnknown, TimedOutUnmet }

    public sealed record WaitTarget(WaitRole Role, string ClassName, int? ControlId = null);
    public sealed record WaitClause(WaitTarget Target, WaitRequirement Requirement);
    public sealed record WaitNode(long Instance, WaitTarget Target, bool Visible, bool Enabled, long Parent = 0);
    public sealed record WaitSnapshot(bool Complete, IReadOnlyList<WaitNode> Nodes, string Reason = null, bool OwnedWindowsIncluded = true)
    {
        public WaitState Evaluate(IReadOnlyList<WaitClause> all)
        {
            if (!Complete || Nodes == null || all == null || all.Count == 0) return WaitState.Unknown;
            bool unmet = false;
            foreach (var clause in all)
            {
                if (clause?.Target == null || !Enum.IsDefined(clause.Requirement) ||
                    clause.Target.Role == WaitRole.OwnedWindow && !OwnedWindowsIncluded) return WaitState.Unknown;
                var nodes = Nodes.Where(node => Matches(clause.Target, node.Target)).Take(2).ToArray();
                if (nodes.Length > 1) return WaitState.Unknown;
                if (clause.Requirement == WaitRequirement.Closed)
                    unmet |= nodes.Length == 1;
                else
                    unmet |= nodes.Length == 0 || !nodes[0].Visible ||
                        clause.Requirement == WaitRequirement.VisibleAndEnabled && !nodes[0].Enabled;
            }
            return unmet ? WaitState.Unmet : WaitState.Met;
        }

        internal static bool Matches(WaitTarget selector, WaitTarget target) =>
            selector.Role == target.Role && selector.ClassName == target.ClassName &&
            (selector.ControlId == null || selector.ControlId == target.ControlId);
    }

    public sealed record WaitObservation(WaitStatus Status, long OriginMs, long? InitialCheckMs = null,
        long? LastUnmetMs = null, long? FirstMetMs = null, long? NextInputMs = null,
        bool InitiallyMet = false, bool StartedLate = false, bool ObservationGap = false, string Reason = null, long? DeadlineMs = null)
    {
        public long? MeasuredWaitMs => Status == WaitStatus.Met && !InitiallyMet && !StartedLate && !ObservationGap &&
            InitialCheckMs <= LastUnmetMs && LastUnmetMs < FirstMetMs && OriginMs <= InitialCheckMs &&
            (DeadlineMs == null || FirstMetMs < DeadlineMs) &&
            (NextInputMs == null || FirstMetMs <= NextInputMs) ? FirstMetMs - OriginMs : null;

        public long? TimeToInputMs => Status == WaitStatus.Met && FirstMetMs <= NextInputMs ? NextInputMs - FirstMetMs : null;
    }

    public sealed record WaitDefinition(string Origin, string NextAction, string ComparisonGroup, WaitClause[] All,
        string ConditionText, bool Confirmed, int? TimeoutMs = null, bool LongRunning = false,
        bool IdentifyCondition = false, bool Variable = false);

    public static class WaitConditionEvaluator
    {
        public const int DefaultTimeoutMs = 10_000;
        public const int LongTimeoutMs = 60_000;
        public const int PollIntervalMs = 50;

        internal static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
        };

        public static bool IsConfirmed(WaitDefinition definition) => definition is { Confirmed: true } &&
            !string.IsNullOrWhiteSpace(definition.Origin) && !string.IsNullOrWhiteSpace(definition.NextAction) &&
            !string.IsNullOrWhiteSpace(definition.ComparisonGroup) && !string.IsNullOrWhiteSpace(definition.ConditionText) &&
            definition.TimeoutMs is null or > 0 && definition.All is { Length: > 0 and <= 16 } &&
            definition.All.All(clause => clause?.Target is { } target &&
                Enum.IsDefined(target.Role) && Enum.IsDefined(clause.Requirement) &&
                !string.IsNullOrWhiteSpace(target.ClassName) && target.ClassName.Length <= 256 &&
                (target.Role == WaitRole.Control || target.ControlId == null) &&
                (clause.Requirement != WaitRequirement.Closed || target.Role == WaitRole.OwnedWindow));

        public static int EffectiveTimeout(WaitDefinition definition, int applicationLimitMs, int callerLimitMs)
        {
            if (!IsConfirmed(definition)) throw new ArgumentException("wait-condition-unconfirmed", nameof(definition));
            if (applicationLimitMs <= 0 || callerLimitMs <= 0) throw new ArgumentOutOfRangeException(nameof(callerLimitMs));
            return Math.Min(Math.Min(applicationLimitMs, callerLimitMs),
                definition.TimeoutMs ?? (definition.LongRunning ? LongTimeoutMs : DefaultTimeoutMs));
        }

        public static Task<WaitObservation> ObserveAsync(WaitDefinition definition, int applicationLimitMs, int callerLimitMs,
            Func<CancellationToken, Task<WaitSnapshot>> read, SemaphoreSlim relevantNotification = null,
            CancellationToken cancellation = default)
        {
            return ObserveFromAsync(definition, Environment.TickCount64, applicationLimitMs, callerLimitMs, read,
                relevantNotification, cancellation);
        }

        public static Task<WaitObservation> ObserveFromAsync(WaitDefinition definition, long originTickMs,
            int applicationLimitMs, int callerLimitMs, Func<CancellationToken, Task<WaitSnapshot>> read,
            SemaphoreSlim relevantNotification = null, CancellationToken cancellation = default)
        {
            ArgumentNullException.ThrowIfNull(read);
            if (originTickMs < 0 || originTickMs > Environment.TickCount64) throw new ArgumentOutOfRangeException(nameof(originTickMs));
            int timeout = EffectiveTimeout(definition, applicationLimitMs, callerLimitMs);
            long deadline = originTickMs + timeout;
            return ObserveCore(definition, originTickMs, timeout, () => Environment.TickCount64, ReadWithinDeadline,
                async (delay, token) =>
                {
                    if (relevantNotification == null) await Task.Delay(delay, token).ConfigureAwait(false);
                    else await relevantNotification.WaitAsync(delay, token).ConfigureAwait(false);
                }, cancellation);

            async Task<WaitSnapshot> ReadWithinDeadline(CancellationToken token)
            {
                long remaining = deadline - Environment.TickCount64;
                if (remaining <= 0) throw new TimeoutException();
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
                var attemptToken = attempt.Token;
                try
                {
                    return await Task.Run(() => read(attemptToken), attemptToken)
                        .WaitAsync(TimeSpan.FromMilliseconds(remaining), token).ConfigureAwait(false);
                }
                finally { attempt.Cancel(); }
            }
        }

        internal static async Task<WaitObservation> ObserveCore(WaitDefinition definition, long origin, int timeout,
            Func<long> now, Func<CancellationToken, Task<WaitSnapshot>> read,
            Func<int, CancellationToken, Task> wait, CancellationToken cancellation = default)
        {
            if (!IsConfirmed(definition)) throw new ArgumentException("wait-condition-unconfirmed", nameof(definition));
            long deadline = checked(origin + timeout);
            var observation = new WaitObservation(WaitStatus.Unknown, origin, DeadlineMs: deadline);
            while (now() < deadline)
            {
                cancellation.ThrowIfCancellationRequested();
                WaitSnapshot snapshot = null;
                try
                {
                    snapshot = await read(cancellation).ConfigureAwait(false);
                }
                catch (TimeoutException) { observation = observation with { ObservationGap = true, Reason = "observation-deadline" }; break; }
                catch (Exception) when (!cancellation.IsCancellationRequested)
                {
                    snapshot = new(false, null, "observation-failed");
                }
                long observed = now();
                if (observed >= deadline)
                {
                    observation = observation with { ObservationGap = true, Reason = "observation-deadline" };
                    break;
                }
                bool first = observation.InitialCheckMs == null;
                var state = snapshot?.Evaluate(definition.All) ?? WaitState.Unknown;
                observation = observation with
                {
                    InitialCheckMs = observation.InitialCheckMs ?? observed,
                    StartedLate = observation.StartedLate || first && observed - origin > PollIntervalMs,
                    ObservationGap = observation.ObservationGap || state == WaitState.Unknown,
                    Status = state switch { WaitState.Met => WaitStatus.Met, WaitState.Unmet => WaitStatus.Unmet, _ => WaitStatus.Unknown },
                    Reason = state == WaitState.Unknown ? snapshot?.Reason ?? "condition-unproven" : null
                };
                if (state == WaitState.Met)
                    return observation with { FirstMetMs = observed, InitiallyMet = first };
                if (state == WaitState.Unmet) observation = observation with { LastUnmetMs = observed };
                int delay = (int)Math.Min(PollIntervalMs, Math.Max(0, deadline - now()));
                if (delay > 0) await wait(delay, cancellation).ConfigureAwait(false);
            }
            cancellation.ThrowIfCancellationRequested();
            return observation with { Status = observation.Status == WaitStatus.Unmet && observation.Reason == null
                ? WaitStatus.TimedOutUnmet : WaitStatus.TimedOutUnknown };
        }
    }

    public sealed record WaitStatistics(int MeasuredCount, double? GuideMs, string Confidence,
        int InTenSecondBand, int FailedCount, int TimedOutCount, bool Variable)
    {
        // 対象・条件・起点・利用状況が同一と確認した観測だけを渡す。
        public static WaitStatistics Summarize(IEnumerable<WaitObservation> observations, bool variable = false)
        {
            var runs = observations.ToArray();
            var values = runs.Select(run => run.MeasuredWaitMs).OfType<long>().OrderBy(value => value).ToArray();
            int count = values.Length;
            double? median = count == 0 ? null : values[(count - 1) / 2] / 2d + values[count / 2] / 2d;
            bool wideSpread = count >= 5 &&
                values[3 * (count - 1) / 4] - values[(count - 1) / 4] >= Math.Max(5000, median.Value / 2);
            return new(count, median, count >= 5 ? "standard" : count > 0 ? "provisional" : "none",
                values.Count(value => value is >= 8000 and < 15000),
                runs.Count(run => run.Status is WaitStatus.Unmet or WaitStatus.Unknown),
                runs.Count(run => run.Status is WaitStatus.TimedOutUnmet or WaitStatus.TimedOutUnknown), variable || wideSpread);
        }

        public string UserText(WaitDefinition definition)
        {
            if (!WaitConditionEvaluator.IsConfirmed(definition)) return null;
            string condition = definition.ConditionText.Trim().Replace('\r', ' ').Replace('\n', ' ');
            if (GuideMs == null) return $"「{condition}」を確認します。";
            if (Variable || GuideMs >= 15000) return $"処理に時間がかかります。「{condition}」になるまで待ちます。";
            if (GuideMs <= 200) return null;
            if (GuideMs < 500) return definition.IdentifyCondition ? $"「{condition}」になったことを確認します。" : null;
            if (GuideMs <= 3000) return $"「{condition}」になるまで数秒待ちます。";
            if (GuideMs < 8000) return $"「{condition}」になるまで少し待ちます。";
            return MeasuredCount >= 5 && 5L * InTenSecondBand >= 4L * MeasuredCount
                ? $"「{condition}」になるまで10秒ほど待ちます。" : $"「{condition}」を確認します。";
        }
    }
}
