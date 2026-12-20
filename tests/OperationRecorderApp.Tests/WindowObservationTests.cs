using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using OpRec;
using Xunit;

namespace OperationRecorderApp.Tests
{
    [Collection("管理画面の隔離設定")]
    public class WindowObservationTests
    {
        [Fact, Trait("Category", "Desktop")]
        public void 専用フォームの一覧選択で観測した状態と待ち時間を手順書に出力する()
        {
            if (Environment.GetEnvironmentVariable("OPREC_PASSIVE_WINDOW_TESTS") != "1")
                throw new InvalidOperationException("DESKTOP_BLOCKED: OPREC_PASSIVE_WINDOW_TESTS=1の専用fixture環境が必要です。");
            using var fixture = new RecordingDesktopTests.FixtureProcess();
            fixture.Command("wait-list");
            var clock = Stopwatch.StartNew();
            var snapshot = NativeWaitSnapshot.Read(fixture.Hwnd, (uint)fixture.Pid);
            Assert.True(snapshot.Complete, snapshot.Reason);
            var list = Assert.Single(snapshot.Nodes, node => node.Target.ClassName.Contains(".LISTBOX.", StringComparison.OrdinalIgnoreCase));
            var button = Assert.Single(snapshot.Nodes, node => node.Target.ClassName.Contains(".BUTTON.", StringComparison.OrdinalIgnoreCase));
            Assert.False(button.Enabled);
            var interval = new RecordedWaitInterval(0, clock.ElapsedMilliseconds, snapshot, list.Instance);
            fixture.Command("wait-select");
            Wait(() =>
            {
                var next = NativeWaitSnapshot.Read(fixture.Hwnd, (uint)fixture.Pid);
                interval.Observe(clock.ElapsedMilliseconds, next);
                return next.Complete && next.Nodes.Any(node => node.Instance == button.Instance && node.Enabled);
            });

            Thread.Sleep(320);
            long input = clock.ElapsedMilliseconds;
            fixture.Command("action");
            var candidate = Assert.Single(interval.Finish(input, button.Instance, true), item => item.Clause.Target == button.Target);
            Assert.InRange(candidate.Observation.MeasuredWaitMs ?? -1, 500, 3000);
            Assert.InRange(candidate.Observation.TimeToInputMs ?? -1, 300, 2000);
            var output = Environment.GetEnvironmentVariable("OPREC_RECORDING_ARTIFACTS") ??
                throw new InvalidOperationException("OPREC_RECORDING_ARTIFACTSを指定してください。");
            var session = Path.Combine(output, "wait-condition-fixture-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(session);
            File.WriteAllText(Path.Combine(session, "session.json"), """{"caption":"待ち条件の専用フォーム","description":"専用フォーム内で操作し、Win32の状態を記録した検証"}""");
            JsonObject Operation(int seq, string name, long time) => new()
            {
                ["seq"] = seq, ["kind"] = "click", ["button"] = "left", ["tMs"] = time,
                ["window"] = new JsonObject { ["title"] = "待ち条件の専用フォーム" },
                ["uia"] = new JsonObject { ["name"] = name, ["controlType"] = "ControlType.Button" },
                ["operationContext"] = new JsonObject { ["inputMs"] = time }
            };
            var first = Operation(1, "集計対象", 0);
            var second = Operation(2, "確定", input);
            second["operationContext"]["waitCandidates"] = JsonSerializer.SerializeToNode(new[] { candidate }, WaitConditionEvaluator.Json);
            File.WriteAllLines(Path.Combine(session, "events.jsonl"), new[] { first.ToJsonString(), second.ToJsonString() });
            var definition = WaitConditionTests.Definition(candidate.Clause);
            File.WriteAllText(Path.Combine(session, "wait-conditions.json"), JsonSerializer.Serialize(
                new[] { new WaitConditionReview(1, 2, definition) }, WaitConditionEvaluator.Json));
            var reports = ReportGenerator.Generate(new ReportGenerator.Options { SessionDir = session, Templates = ["user", "ai"],
                TemplateDir = Path.Combine(AppContext.BaseDirectory, "templates") });
            var user = File.ReadAllText(reports[0]);
            Assert.Contains("「確定が有効」になるまで数秒待ちます", user);
            Assert.Contains("クリック", user);
            Assert.DoesNotContain("timeoutMs", user);
            Assert.Contains("measuredWaitMs", File.ReadAllText(reports[1]));
        }

        [Theory, Trait("Category", "Desktop")]
        [InlineData(CaptureMode.App, 3, true)]
        [InlineData(CaptureMode.Window, 1, false)]
        public void 別PIDの表示と切り替えを実通知で記録し対象外を除外する(CaptureMode mode, int expected, bool images)
        {
            if (Environment.GetEnvironmentVariable("OPREC_PASSIVE_WINDOW_TESTS") != "1")
                throw new InvalidOperationException("DESKTOP_BLOCKED: OPREC_PASSIVE_WINDOW_TESTS=1の専用fixture環境が必要です。");
            using var fixture = new RecordingDesktopTests.FixtureProcess();
            fixture.Command("front");
            string root = Path.Combine(Path.GetTempPath(), "oprec-window-" + Guid.NewGuid().ToString("N"));
            var rules = CaptureRules.Defaults(); foreach (var rule in rules.Values) rule.Record = false;
            rules[CaptureRules.WindowChange] = new CaptureRule(true, images, images);
            var recorder = new Recorder { Mode = mode, TargetHwnd = fixture.Hwnd, Hotkeys = null, Rules = rules,
                IntervalMs = 50, BeforeMs = 50, AfterMs = 150 };
            try
            {
                recorder.Start(root); Thread.Sleep(350); Assert.Equal(0, recorder.SavedCount);
                fixture.Command("window-open");
                if (mode == CaptureMode.App) Wait(() => recorder.SavedCount >= 1);
                else { Thread.Sleep(450); Assert.Equal(0, recorder.SavedCount); }
                Thread.Sleep(800); fixture.Command("window-main");
                Wait(() => recorder.SavedCount >= (mode == CaptureMode.App ? 2 : 1));
                fixture.Command("window-secondary");
                if (mode == CaptureMode.App) Wait(() => recorder.SavedCount >= 3);
                using var outside = new RecordingDesktopTests.FixtureProcess();
                outside.Command("front");
                outside.Command("window-open");
                Thread.Sleep(450);
                // 対象外の画面を閉じると対象画面に前面が戻ることがある。除外の判定後に閉じる。
                recorder.Stop();
                var events = File.ReadAllLines(Path.Combine(recorder.SessionDir, "events.jsonl")).Select(x => JsonNode.Parse(x)).ToArray();
                Assert.Equal(expected, events.Length);
                Assert.All(events, e => Assert.Equal(fixture.Pid, e["window"]["pid"].GetValue<int>()));
                Assert.Equal(mode == CaptureMode.App ? new[] { "window-open", "window-switch", "window-switch" } : new[] { "window-switch" },
                    events.Select(e => e["kind"].GetValue<string>()));
                Assert.All(events, e =>
                {
                    foreach (string side in new[] { "before", "after" })
                    {
                        if (!images) Assert.Null(e[side]);
                        else
                        {
                            string file = Path.Combine(recorder.SessionDir, e[side]["file"].GetValue<string>());
                            using var image = System.Drawing.Image.FromFile(file);
                            Assert.True(image.Width > 0 && image.Height > 0);
                        }
                    }
                });
                string evidence = Environment.GetEnvironmentVariable("OPREC_RECORDING_ARTIFACTS");
                if (!string.IsNullOrEmpty(evidence))
                {
                    string destination = Path.Combine(evidence, "window-" + mode + "-" + Guid.NewGuid().ToString("N"));
                    foreach (string file in Directory.GetFiles(recorder.SessionDir, "*", SearchOption.AllDirectories))
                    {
                        string target = Path.Combine(destination, Path.GetRelativePath(recorder.SessionDir, file));
                        Directory.CreateDirectory(Path.GetDirectoryName(target)); File.Copy(file, target);
                    }
                }
            }
            finally
            {
                recorder.Stop(); if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }

        static void Wait(Func<bool> ready)
        {
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < 6000) { if (ready()) return; Thread.Sleep(25); }
            throw new TimeoutException("ウィンドウの実通知を6秒以内に保存できませんでした。");
        }
    }
}
