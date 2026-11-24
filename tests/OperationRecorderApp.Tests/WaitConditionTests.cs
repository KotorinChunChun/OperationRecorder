using System;
using System.Linq;
using System.Threading.Tasks;
using OpRec;
using Xunit;

namespace OperationRecorderApp.Tests;

public sealed class WaitConditionTests
{
    static readonly WaitTarget Button = new(WaitRole.Control, "Button", 1);
    static readonly WaitTarget Dialog = new(WaitRole.OwnedWindow, "#32770");
    static readonly WaitTarget List = new(WaitRole.Control, "ListBox", 2);
    static readonly WaitClause Enabled = new(Button, WaitRequirement.VisibleAndEnabled);
    static readonly WaitClause Closed = new(Dialog, WaitRequirement.Closed);
    internal static WaitDefinition Definition(params WaitClause[] clauses) =>
        new("一覧の選択", "確定をクリック", "通常利用", clauses.Length == 0 ? [Enabled] : clauses,
            "確定が有効", true, IdentifyCondition: true);

    static WaitSnapshot Snapshot(bool enabled, bool dialog = false) => new(true, dialog
        ? [new(1, Button, true, enabled), new(2, Dialog, true, true)]
        : [new(1, Button, true, enabled)]);

    [Theory]
    [InlineData(100, null)]
    [InlineData(200, null)]
    [InlineData(201, "になったことを確認")]
    [InlineData(499, "になったことを確認")]
    [InlineData(500, "数秒")]
    [InlineData(3000, "数秒")]
    [InlineData(3001, "少し")]
    [InlineData(7999, "少し")]
    [InlineData(8000, "10秒ほど")]
    [InlineData(14999, "10秒ほど")]
    [InlineData(15000, "時間がかかります")]
    public void 丸め前の時間で表示帯を決める(int ms, string expected)
    {
        var stats = WaitStatistics.Summarize(Enumerable.Repeat(Measurement(ms), 5));
        Assert.Equal(ms, stats.GuideMs);
        Assert.Equal(ms, Measurement(ms).MeasuredWaitMs);
        string text = stats.UserText(Definition());
        if (expected == null) Assert.Null(text);
        else Assert.Contains(expected, text);
    }

    static WaitObservation Measurement(int ms) => new(WaitStatus.Met, 0, 0, ms - 1, ms, ms + 200);

    [Fact]
    public void 件数と中央値と八割条件と失敗とばらつきを集計する()
    {
        var definition = Definition();
        var provisional = WaitStatistics.Summarize(Enumerable.Repeat(Measurement(10000), 4));
        Assert.Equal("provisional", provisional.Confidence);
        Assert.DoesNotContain("10秒", provisional.UserText(definition));
        var eighty = WaitStatistics.Summarize([Measurement(7000), Measurement(8000), Measurement(9500),
            Measurement(11000), Measurement(12000), new(WaitStatus.Unknown, 0), new(WaitStatus.TimedOutUnmet, 0)]);
        Assert.Equal(9500, eighty.GuideMs);
        Assert.Equal(5, eighty.MeasuredCount);
        Assert.Equal(4, eighty.InTenSecondBand);
        Assert.Equal(1, eighty.FailedCount);
        Assert.Equal(1, eighty.TimedOutCount);
        Assert.Contains("10秒ほど", eighty.UserText(definition));
        var insufficient = WaitStatistics.Summarize([Measurement(7800), Measurement(7900), Measurement(9000),
            Measurement(10000), Measurement(11000)]);
        Assert.DoesNotContain("10秒", insufficient.UserText(definition));
        var wide = WaitStatistics.Summarize([Measurement(501), Measurement(600), Measurement(9000),
            Measurement(12500), Measurement(14000)]);
        Assert.True(wide.Variable);
        Assert.Contains("時間がかかります", wide.UserText(definition));
        Assert.Null(wide.UserText(definition with { Confirmed = false }));
        Assert.Null(WaitStatistics.Summarize([Measurement(201)]).UserText(definition with { IdentifyCondition = false }));
    }

    [Fact]
    public async Task 初回成立なら通知も目安時間も待たない()
    {
        var result = await WaitConditionEvaluator.ObserveCore(Definition(), 0, 10000,
            () => 0, _ => Task.FromResult(Snapshot(true)), (_, _) => throw new InvalidOperationException());
        Assert.Equal(WaitStatus.Met, result.Status);
        Assert.True(result.InitiallyMet);
        Assert.Null(result.MeasuredWaitMs);
        Assert.Equal("「確定が有効」を確認します。", WaitStatistics.Summarize([result]).UserText(Definition()));
    }

    [Fact]
    public async Task 複合条件は同じ構成で成立し最後の未成立も保存する()
    {
        long now = 0;
        var result = await WaitConditionEvaluator.ObserveCore(Definition(Closed, Enabled), 0, 10000,
            () => now, _ => Task.FromResult(now switch
            {
                0 => Snapshot(true, dialog: true),
                50 => Snapshot(false),
                _ => Snapshot(true)
            }), (delay, _) => { now += delay; return Task.CompletedTask; });
        Assert.Equal(WaitStatus.Met, result.Status);
        Assert.Equal(50, result.LastUnmetMs);
        Assert.Equal(100, result.FirstMetMs);
        Assert.Equal(100, result.MeasuredWaitMs);
        Assert.Equal(40, (result with { NextInputMs = 140 }).TimeToInputMs);
        Assert.Null((result with { NextInputMs = 99 }).MeasuredWaitMs);
    }

    [Fact]
    public void 列挙不完全と同名対象と所有窓の範囲未確認を不明にする()
    {
        Assert.Equal(WaitState.Unknown, new WaitSnapshot(false, [], "window-limit").Evaluate([Closed]));
        Assert.Equal(WaitState.Unknown, new WaitSnapshot(true, [], OwnedWindowsIncluded: false).Evaluate([Closed]));
        Assert.Equal(WaitState.Unknown, new WaitSnapshot(true, [new(1, Button, true, true),
            new(2, Button, true, true)]).Evaluate([Enabled]));
        Assert.Equal(WaitState.Unmet, Snapshot(false).Evaluate([Enabled, Closed]));
    }

    [Theory]
    [InlineData(false, WaitStatus.TimedOutUnmet)]
    [InlineData(true, WaitStatus.TimedOutUnknown)]
    public async Task 未成立と取得失敗の期限超過を区別する(bool failure, WaitStatus status)
    {
        long now = 0;
        var result = await WaitConditionEvaluator.ObserveCore(Definition(), 0, 101, () => now,
            _ => failure ? throw new InvalidOperationException() : Task.FromResult(Snapshot(false)),
            (delay, _) => { now += delay; return Task.CompletedTask; });
        Assert.Equal(101, now);
        Assert.Equal(status, result.Status);
        Assert.Null(result.MeasuredWaitMs);
        Assert.Equal(1, WaitStatistics.Summarize([result]).TimedOutCount);
    }

    [Fact]
    public async Task 観測開始の遅れと期限後の応答を成功測定に使わない()
    {
        long now = 51;
        var late = await WaitConditionEvaluator.ObserveCore(Definition(), 0, 200, () => now,
            _ => Task.FromResult(Snapshot(now > 51)), (delay, _) => { now += delay; return Task.CompletedTask; });
        Assert.True(late.StartedLate);
        Assert.Null(late.MeasuredWaitMs);
        now = 0;
        var overdue = await WaitConditionEvaluator.ObserveCore(Definition(), 0, 101, () => now,
            _ => { now = 101; return Task.FromResult(Snapshot(true)); }, (_, _) => Task.CompletedTask);
        Assert.Equal(WaitStatus.TimedOutUnknown, overdue.Status);
        Assert.Null(overdue.FirstMetMs);
        Assert.Equal(10000, WaitConditionEvaluator.EffectiveTimeout(Definition(), 120000, 120000));
        Assert.Equal(60000, WaitConditionEvaluator.EffectiveTimeout(Definition() with { LongRunning = true }, 120000, 120000));
        Assert.Equal(2300, WaitConditionEvaluator.EffectiveTimeout(Definition() with { TimeoutMs = 5000 }, 9000, 2300));
    }

    [Fact]
    public void 別部品の候補を記録し入力後の観測を採用しない()
    {
        var interval = new RecordedWaitInterval(10, 10, new(true, [new(1, List, true, true), new(2, Button, true, false)]), 1);
        interval.Observe(110, new(true, [new(1, List, true, true), new(2, Button, true, true)]));
        Assert.Empty(interval.Finish(109, 2, true));
        var candidate = Assert.Single(interval.Finish(150, 2, true));
        Assert.False(candidate.Confirmed);
        Assert.Equal(List, candidate.OriginTarget);
        Assert.Equal(Button, candidate.NextTarget);
        Assert.Equal(Button, candidate.Clause.Target);
        Assert.Equal(100, candidate.Observation.MeasuredWaitMs);
        Assert.Equal(40, candidate.Observation.TimeToInputMs);
        var another = Assert.Single(interval.Finish(150, 1, true), row => row.Clause.Target == Button);
        Assert.Equal(List, another.NextTarget);
    }
}
