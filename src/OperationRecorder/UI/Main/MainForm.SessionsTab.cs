using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows.Forms;
using OpRec;

namespace OperationRecorderApp
{
    // 「記録一覧・編集・出力」タブ: 過去の記録を選び、手順と画像(操作前・操作後を横並び)を確認し、
    // 手順の文章や名前・解説を直して、md / HTML を出力する
    public sealed partial class MainForm
    {
        TextBox txtRecordsDir, txtSesCaption, txtSesDescription, txtSesReportDir, txtStepHeadline, txtStepBody;
        Button btnRegenerateBody;
        bool regeneratingBody;
        ListView lvSessions;
        ListBox lbSteps;
        PictureBox picBefore, picAfter;
        RadioButton rbSesLink, rbSesEmbed;
        CheckedListBox clbSesTemplates;
        Label lblSesInfo, lblStepInfo, lblStepEdited;
        Button btnSaveMeta, btnOutHtml, btnOutMd, btnOpenSaveFolder, btnDeleteSession, btnSaveStep, btnResetStep, btnDeleteStep, btnEditTemplates, btnMerge;
        Button btnOutPdf, btnOutDocx;
        Button btnSkillDraft;
        bool documentExporting;
        List<ReportGenerator.StepInfo> currentSteps = new List<ReportGenerator.StepInfo>();

        // 記録を切り替える前に未保存チェックを行う。連番は手順の削除後も変わらない。
        sealed record StepDraft(string Headline, string Body)
        {
            public (string Headline, string Body) Changes(ReportGenerator.StepInfo step)
            {
                string head = Headline.Trim();
                string body = Normalize(Body);
                return (head == (step.OriginalHeadline ?? "") ? null : head,
                    body == Normalize(step.OriginalBody) ? null : body);
            }

            public bool Matches(ReportGenerator.StepInfo step) =>
                Headline.Trim() == (step.Headline ?? "").Trim() && Normalize(Body) == Normalize(step.Body);

            static string Normalize(string text) => (text ?? "").Replace("\r\n", "\n").Trim();
        }

        readonly Dictionary<long, StepDraft> stepDrafts = new();
        bool updatingStepEditor;

        bool HasUnsavedSessionEdits
        {
            get
            {
                var session = displayedSession ?? SelectedSession;
                return stepDrafts.Count > 0 || session != null &&
                    (txtSesCaption.Text.Trim() != (session.Caption ?? "").Trim() ||
                    txtSesDescription.Text.Trim() != (session.Description ?? "").Trim());
            }
        }

        sealed class SessionItem
        {
            public string Dir, Name, Caption, Description, Start, End, Mode, Target;
            public int Steps;
            public List<string> Outputs = new List<string>();   // 記録フォルダにある md / HTML
        }
        SessionItem displayedSession;
        bool restoringSessionSelection, refreshingSessionList;

        void BuildSessionsTab()
        {
            var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
            top.Controls.Add(new Label { Text = "記録を探すフォルダ:", AutoSize = true, Margin = new Padding(3, 8, 3, 3) });
            txtRecordsDir = new TextBox { Width = 520, Text = settings.OutDir };
            var btnBrowse = BrowseButton(txtRecordsDir, "記録が保存されているフォルダ");
            var btnReload = new Button { Text = "一覧を更新", AutoSize = true };
            btnReload.Click += (s, e) => RefreshSessions();
            txtRecordsDir.Leave += (s, e) => RefreshSessions();
            top.Controls.AddRange(new Control[] { txtRecordsDir, btnBrowse, btnReload });
            btnMerge = new Button { Text = "選択した記録を合成…", Name = "composeSessions", AutoSize = true, Enabled = false };
            btnMerge.Click += (s, e) => OpenMerge();
            var resume = new Button { Text = "合成作業を再開…", Name = "resumeComposition", AutoSize = true };
            resume.Click += (s, e) => ResumeMerge();
            top.Controls.AddRange(new Control[] { btnMerge, resume });
            btnSkillDraft = new Button { Name = "analyzeSkillDraft", Text = "手順案を分析…", AutoSize = true, Enabled = false };
            btnSkillDraft.Click += (_, _) =>
            {
                if (SelectedSession is not { } session) return;
                if (HasUnsavedSessionEdits)
                {
                    ShowInfo("編集中の名前・解説・手順文章を記録へ保存してください。");
                    return;
                }
                try { SkillDraftDialog.Analyze(this, session.Dir); }
                catch (Exception error) { ShowWarning("手順案の分析を開けませんでした: " + error.Message); }
            };
            top.Controls.Add(btnSkillDraft);

            var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1 };
            pageSessions.Controls.Add(split);
            pageSessions.Controls.Add(top);
            // SplitterDistance は、実際の幅が決まる前に設定すると小さく丸められるので、表示されてから設定する
            bool splitSized = false;
            split.SizeChanged += (s, e) =>
            {
                if (splitSized || split.Width < 700) return;
                split.SplitterDistance = 340;
                splitSized = true;
            };

            // 左: 記録の一覧
            lvSessions = new ListView { Name = "lvSessions", Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = true, HideSelection = false };
            lvSessions.Columns.Add("記録日時", 145);
            lvSessions.Columns.Add("名前", 100);
            lvSessions.Columns.Add("手順", 45, HorizontalAlignment.Right);
            lvSessions.Columns.Add("出力", 45, HorizontalAlignment.Right);
            lvSessions.SelectedIndexChanged += (s, e) => LoadSelectedSession();
            split.Panel1.Controls.Add(lvSessions);

            // 右: 詳細(中央 = 記録の情報と出力 / 右 = 手順・文章の編集・画像)
            var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            right.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 320));
            right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            split.Panel2.Controls.Add(right);

            var info = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
            right.Controls.Add(info, 0, 0);
            lblSesInfo = Note("左の一覧から記録を選んでください。", 280);
            info.Controls.Add(lblSesInfo);
            info.Controls.Add(Caption("見出しの名前", true));
            txtSesCaption = new TextBox { Width = 280, Name = "txtSesCaption" };
            info.Controls.Add(txtSesCaption);
            info.Controls.Add(Caption("冒頭に載せる解説", true));
            txtSesDescription = new TextBox { Width = 280, Height = 60, Multiline = true, ScrollBars = ScrollBars.Vertical };
            info.Controls.Add(txtSesDescription);
            btnSaveMeta = new Button { Text = "名前・解説を記録に保存", AutoSize = true };
            btnSaveMeta.Click += (s, e) => SaveSessionMeta();
            info.Controls.Add(btnSaveMeta);

            info.Controls.Add(Caption("出力する報告書", true));
            info.Controls.Add(SubCaption("文章の種類(テンプレート。複数選べます)"));
            clbSesTemplates = new CheckedListBox { Width = 280, Height = 64, CheckOnClick = true, HorizontalScrollbar = true };
            info.Controls.Add(clbSesTemplates);
            btnEditTemplates = new Button { Text = "テンプレートを編集…", AutoSize = true };
            btnEditTemplates.Click += (s, e) => OpenTemplateEditor();
            info.Controls.Add(btnEditTemplates);
            info.Controls.Add(SubCaption("画像"));
            info.Controls.Add(ImageChoices(out rbSesLink, out rbSesEmbed));
            info.Controls.Add(Caption("保存するフォルダ(空なら記録フォルダの中)", true));
            txtSesReportDir = new TextBox { Width = 200 };
            info.Controls.Add(Row(txtSesReportDir, BrowseButton(txtSesReportDir, "md / HTML を保存するフォルダ")));
            // 出力したら、すぐ開く
            btnOutHtml = new Button { Text = "HTML で出力", Width = 134, Height = 34, Font = new Font("Yu Gothic UI", 10f, FontStyle.Bold) };
            btnOutHtml.Click += (s, e) => GenerateForSelected(true);
            btnOutMd = new Button { Text = "Markdown で出力", Width = 134, Height = 34, Font = new Font("Yu Gothic UI", 10f, FontStyle.Bold) };
            btnOutMd.Click += (s, e) => GenerateForSelected(false);
            btnOutPdf = new Button { Name = nameof(btnOutPdf), Text = "PDF で出力", AutoSize = true, Height = 34 };
            btnOutDocx = new Button { Name = nameof(btnOutDocx), Text = "DOCX で出力", AutoSize = true, Height = 34 };
            btnOutPdf.Click += async (s, e) => await GenerateDocumentForSelected(pdf: true);
            btnOutDocx.Click += async (s, e) => await GenerateDocumentForSelected(pdf: false);
            info.Controls.Add(Row(btnOutHtml, btnOutMd, btnOutPdf, btnOutDocx));
            btnOpenSaveFolder = new Button { Text = "保存フォルダを開く", AutoSize = true };
            btnOpenSaveFolder.Click += (s, e) => { if (SelectedSession != null) OpenPath(SaveFolderOf(SelectedSession)); };
            info.Controls.Add(btnOpenSaveFolder);
            btnDeleteSession = new Button { Text = "この記録を削除(ごみ箱へ)", AutoSize = true, ForeColor = Color.DarkRed, Margin = new Padding(3, 16, 3, 3) };
            btnDeleteSession.Click += (s, e) => DeleteSelectedSession();
            info.Controls.Add(btnDeleteSession);

            // 右端: 手順の一覧・文章の編集・画像(操作前と操作後を横に並べる)
            var stepCol = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5 };
            stepCol.RowStyles.Add(new RowStyle(SizeType.AutoSize));        // 見出し「手順」
            stepCol.RowStyles.Add(new RowStyle(SizeType.Percent, 30));     // 手順の一覧
            stepCol.RowStyles.Add(new RowStyle(SizeType.AutoSize));        // 文章の編集
            stepCol.RowStyles.Add(new RowStyle(SizeType.AutoSize));        // 画像の見出し
            stepCol.RowStyles.Add(new RowStyle(SizeType.Percent, 70));     // 画像
            right.Controls.Add(stepCol, 1, 0);
            stepCol.Controls.Add(Caption("手順(選ぶと、文章の編集と画像の確認ができます)", true), 0, 0);
            lbSteps = new ListBox { Dock = DockStyle.Fill, HorizontalScrollbar = true, IntegralHeight = false };
            lbSteps.SelectedIndexChanged += (s, e) => ShowSelectedStep();
            stepCol.Controls.Add(lbSteps, 0, 1);

            var editor = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3 };
            editor.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            editor.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            editor.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            editor.Controls.Add(new Label { Text = "見出し", AutoSize = true, Margin = new Padding(3, 7, 3, 3) }, 0, 0);
            txtStepHeadline = new TextBox { Dock = DockStyle.Fill, Name = "txtStepHeadline" };
            editor.Controls.Add(txtStepHeadline, 1, 0);
            editor.Controls.Add(new Label { Text = "本文", AutoSize = true, Margin = new Padding(3, 7, 3, 3) }, 0, 1);
            txtStepBody = new TextBox { Dock = DockStyle.Fill, Name = "txtStepBody", Multiline = true, Height = 54, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true };
            editor.Controls.Add(txtStepBody, 1, 1);
            txtStepHeadline.TextChanged += (_, _) => TrackStepDraft();
            txtStepBody.TextChanged += (_, _) => TrackStepDraft();
            btnRegenerateBody = new Button { Text = "再生成…", AccessibleName = "音声から本文を再生成", AutoSize = true, Anchor = AnchorStyles.Top };
            btnRegenerateBody.Click += async (_, _) => await RegenerateStepBody();
            editor.Controls.Add(btnRegenerateBody, 2, 1);
            btnSaveStep = new Button { Text = "この手順の文章を保存", AutoSize = true };
            btnSaveStep.Click += (s, e) => SaveStepText(false);
            btnResetStep = new Button { Text = "自動の文章に戻す", AutoSize = true };
            btnResetStep.Click += (s, e) => SaveStepText(true);
            btnDeleteStep = new Button { Text = "この手順を削除", AutoSize = true, ForeColor = Color.DarkRed, Margin = new Padding(18, 3, 3, 3) };
            btnDeleteStep.Click += (s, e) => DeleteSelectedStep();
            lblStepEdited = new Label { AutoSize = true, ForeColor = Color.DarkGreen, Margin = new Padding(8, 8, 3, 3) };
            var editBtns = Row(btnSaveStep, btnResetStep, btnDeleteStep, lblStepEdited);
            editBtns.WrapContents = true;   // 幅が足りないときは折り返す(はみ出して列を押し広げないように)
            editBtns.AutoSize = true;
            editBtns.Dock = DockStyle.Fill;
            editor.Controls.Add(editBtns, 1, 2);
            stepCol.Controls.Add(editor, 0, 2);

            lblStepInfo = new Label { AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(3, 6, 3, 3) };
            // 説明は列の幅で折り返す(固定幅だと、ウィンドウが狭いときに右が切れる)
            stepCol.SizeChanged += (s, e) => lblStepInfo.MaximumSize = new Size(Math.Max(200, stepCol.Width - 12), 0);
            stepCol.Controls.Add(lblStepInfo, 0, 3);
            var pics = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2 };
            pics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            pics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            pics.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            pics.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            pics.Controls.Add(new Label { Text = "操作前", AutoSize = true, Font = new Font("Yu Gothic UI", 9.5f, FontStyle.Bold) }, 0, 0);
            pics.Controls.Add(new Label { Text = "操作後", AutoSize = true, Font = new Font("Yu Gothic UI", 9.5f, FontStyle.Bold) }, 1, 0);
            picBefore = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BorderStyle = BorderStyle.FixedSingle, BackColor = Color.White };
            picAfter = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BorderStyle = BorderStyle.FixedSingle, BackColor = Color.White };
            picBefore.DoubleClick += (s, e) => { var st = SelectedStep; if (st?.BeforePath != null) OpenPath(st.BeforePath); };
            picAfter.DoubleClick += (s, e) => { var st = SelectedStep; if (st?.AfterPath != null) OpenPath(st.AfterPath); };
            pics.Controls.Add(picBefore, 0, 1);
            pics.Controls.Add(picAfter, 1, 1);
            stepCol.Controls.Add(pics, 0, 4);

            FillTemplateList(clbSesTemplates, LoadTemplates(), settings.Templates);
            EnableSessionButtons(false);
            EnableStepEditor(false);
        }

        SessionItem SelectedSession => lvSessions.SelectedItems.Count == 1 ? (SessionItem)lvSessions.SelectedItems[0].Tag : null;

        ReportGenerator.StepInfo SelectedStep =>
            lbSteps.SelectedIndex >= 0 && lbSteps.SelectedIndex < currentSteps.Count ? currentSteps[lbSteps.SelectedIndex] : null;

        void EnableSessionButtons(bool on)
        {
            foreach (var c in new Control[] { txtSesCaption, txtSesDescription, btnSaveMeta, btnOutHtml, btnOutMd, btnOutPdf, btnOutDocx, btnOpenSaveFolder, btnDeleteSession })
                c.Enabled = on;
            btnMerge.Enabled = lvSessions.SelectedItems.Count > 0;
            btnSkillDraft.Enabled = on;
        }

        void EnableStepEditor(bool on)
        {
            foreach (var c in new Control[] { txtStepHeadline, txtStepBody, btnSaveStep, btnResetStep, btnDeleteStep }) c.Enabled = on;
            btnRegenerateBody.Enabled = on && !regeneratingBody && SelectedSession is { } session &&
                System.IO.File.Exists(System.IO.Path.Combine(session.Dir, "narration.wav")) &&
                System.IO.File.Exists(System.IO.Path.Combine(session.Dir, "media.json"));
            if (!on) { txtStepHeadline.Text = txtStepBody.Text = lblStepEdited.Text = ""; }
        }

        void RefreshSessions(string select = null)
        {
            if (HasUnsavedSessionEdits)
            {
                statusLabel.Text = "未保存の名前・解説・手順文章を保存してから一覧を更新してください。";
                return;
            }
            string keep = select ?? SelectedSession?.Dir;
            lvSessions.BeginUpdate();
            refreshingSessionList = true;
            try
            {
            lvSessions.Items.Clear();
            string root = txtRecordsDir.Text.Trim();
            if (Directory.Exists(root))
            {
                foreach (var dir in Directory.GetDirectories(root, "session-*").OrderByDescending(d => Path.GetFileName(d), StringComparer.Ordinal))
                {
                    var it = ReadSession(dir);
                    if (it == null) continue;
                    var lvi = new ListViewItem(new[] { it.Start, it.Caption, it.Steps.ToString(), it.Outputs.Count.ToString() }) { Tag = it };
                    lvSessions.Items.Add(lvi);
                    if (keep != null && string.Equals(it.Dir, keep, StringComparison.OrdinalIgnoreCase)) lvi.Selected = true;
                }
            }
            }
            finally { refreshingSessionList = false; lvSessions.EndUpdate(); }
            if (lvSessions.SelectedItems.Count > 0) lvSessions.SelectedItems[0].EnsureVisible();
            LoadSelectedSession();
        }

        static SessionItem ReadSession(string dir)
        {
            string jsonPath = Path.Combine(dir, "session.json");
            if (!File.Exists(jsonPath)) return null;
            try
            {
                var j = JsonNode.Parse(File.ReadAllText(jsonPath, Encoding.UTF8)).AsObject();
                string name = Path.GetFileName(dir);
                var it = new SessionItem
                {
                    Dir = dir, Name = name,
                    Caption = (string)j["caption"] ?? "",
                    Description = (string)j["description"] ?? "",
                    Start = ((string)j["start"] ?? "").Replace('T', ' '),
                    End = ((string)j["end"] ?? "").Replace('T', ' '),
                    Mode = (string)j["mode"] ?? "",
                };
                it.Target = ReportGenerator.TargetText(j);
                string ev = Path.Combine(dir, "events.jsonl");
                it.Steps = File.Exists(ev) ? File.ReadLines(ev, Encoding.UTF8).Count(line => !string.IsNullOrWhiteSpace(line)) : 0;
                it.Outputs = Directory.GetFiles(dir, name + "_*.md").Concat(Directory.GetFiles(dir, name + "_*.html"))
                    .Select(Path.GetFileName).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
                return it;
            }
            catch { return null; }
        }

        void ClearSessionDetail()
        {
            stepDrafts.Clear();
            displayedSession = null;
            lblSesInfo.Text = lvSessions.SelectedItems.Count > 1
                ? lvSessions.SelectedItems.Count + "件の記録を選択中です。「選択した記録を合成…」でまとめられます。個別の編集・削除・出力は1件を選んでください。"
                : "左の一覧から記録を選んでください。Ctrl / Shift キーで複数選択して合成できます。";
            txtSesCaption.Text = txtSesDescription.Text = "";
            lbSteps.Items.Clear();
            SetPictures(null, null);
            currentSteps.Clear();
            EnableSessionButtons(false);
            EnableStepEditor(false);
        }

        void LoadSelectedSession()
        {
            if (restoringSessionSelection || refreshingSessionList) return;
            var it = SelectedSession;
            if (displayedSession != null && HasUnsavedSessionEdits)
            {
                if (it?.Dir == displayedSession.Dir) return;
                // 複数選択へ移ると詳細欄が消えるため、先に未保存の文章を保護する。
                restoringSessionSelection = true;
                try
                {
                    foreach (ListViewItem item in lvSessions.Items)
                        item.Selected = string.Equals(((SessionItem)item.Tag).Dir, displayedSession.Dir, StringComparison.OrdinalIgnoreCase);
                }
                finally { restoringSessionSelection = false; }
                ShowInfo("編集中の名前・解説・手順文章を保存してから、ほかの記録を選択してください。");
                return;
            }
            if (it == null) { ClearSessionDetail(); return; }
            bool sameSession = string.Equals(displayedSession?.Dir, it.Dir, StringComparison.OrdinalIgnoreCase);
            displayedSession = it;
            EnableSessionButtons(true);
            lblSesInfo.Text = "撮影モード: " + it.Mode + " / 対象: " + it.Target;   // 日時・名前・手順数は左の一覧で分かるので出さない
            txtSesCaption.Text = it.Caption;
            txtSesDescription.Text = it.Description;
            ReloadSteps(sameSession ? lbSteps.SelectedIndex : -1);
        }

        void ReloadSteps(int selectIndex)
        {
            var it = SelectedSession;
            // 同じ記録では表示順が変わっても連番を追う。消えた行は次の行、末尾ならその前を選ぶ。
            int topIndex = selectIndex < 0 ? 0 : lbSteps.TopIndex;
            long? selected = selectIndex < 0 ? null : SelectedStep?.Seq;
            long? top = selectIndex < 0 ? null : currentSteps.ElementAtOrDefault(topIndex)?.Seq;
            int RestoreIndex(long? seq, int fallback)
            {
                int index = seq.HasValue ? currentSteps.FindIndex(step => step.Seq == seq.Value) : -1;
                return index >= 0 ? index : Math.Clamp(fallback, 0, currentSteps.Count - 1);
            }

            lbSteps.BeginUpdate();
            try
            {
                lbSteps.Items.Clear();
                try { currentSteps = ReportGenerator.ListSteps(it.Dir); }
                catch (Exception ex) { currentSteps = new List<ReportGenerator.StepInfo>(); lblSesInfo.Text += "\n(手順を読めませんでした: " + ex.Message + ")"; }
                foreach (var st in currentSteps) lbSteps.Items.Add(StepLabel(st));
                if (currentSteps.Count == 0)
                {
                    SetPictures(null, null);
                    EnableStepEditor(false);
                    return;
                }
                lbSteps.SelectedIndex = RestoreIndex(selected, selectIndex);
            }
            finally { lbSteps.EndUpdate(); }
            lbSteps.TopIndex = RestoreIndex(top, topIndex);
        }

        string StepLabel(ReportGenerator.StepInfo step)
        {
            stepDrafts.TryGetValue(step.Seq, out var draft);
            string title = draft?.Headline ?? step.Headline;
            return "手順 " + step.Number + ". " + (string.IsNullOrEmpty(title) ? "(画面キャプチャ)" : title)
                + (draft != null ? "  * 未保存" : step.Edited ? "  ✎" : "");
        }

        void TrackStepDraft()
        {
            if (updatingStepEditor || SelectedStep is not { } step) return;
            var draft = new StepDraft(txtStepHeadline.Text, txtStepBody.Text);
            if (draft.Matches(step)) stepDrafts.Remove(step.Seq);
            else stepDrafts[step.Seq] = draft;
            // 選択行の文字列更新でもSelectedIndexChangedが発生する。
            int top = lbSteps.TopIndex;
            updatingStepEditor = true;
            try
            {
                string label = StepLabel(step);
                if (!Equals(lbSteps.SelectedItem, label)) lbSteps.Items[lbSteps.SelectedIndex] = label;
                UpdateStepMarker(step);
                if (top >= 0 && lbSteps.TopIndex != top) lbSteps.TopIndex = top;
            }
            finally { updatingStepEditor = false; }
        }

        void UpdateStepMarker(ReportGenerator.StepInfo step) =>
            lblStepEdited.Text = stepDrafts.ContainsKey(step.Seq) ? "* 未保存" : step.Edited ? "✎ 手直し済み" : "";

        void ShowSelectedStep()
        {
            if (updatingStepEditor) return;
            var st = SelectedStep;
            if (st == null) { EnableStepEditor(false); SetPictures(null, null); lblStepInfo.Text = ""; return; }
            EnableStepEditor(true);
            stepDrafts.TryGetValue(st.Seq, out var draft);
            updatingStepEditor = true;
            try
            {
                txtStepHeadline.Text = draft?.Headline ?? st.Headline ?? "";
                txtStepBody.Text = draft?.Body ?? (st.Body ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n");
                UpdateStepMarker(st);
            }
            finally { updatingStepEditor = false; }
            // 記録した値(ステップ記録ツールと同じ項目)
            var info = new List<string> { "日時: " + st.TimeText + (st.Screen != null ? "   座標: 画面 " + st.Screen + " / ウィンドウ内 " + st.PointInWindow : "") + (string.IsNullOrEmpty(st.ClassName) ? "" : "   クラス名: " + st.ClassName) };
            info.Add("画面: " + st.WindowTitle);
            if (!string.IsNullOrEmpty(st.Program)) info.Add("プログラム: " + st.Program);
            if (!string.IsNullOrEmpty(st.UiElements)) info.Add("UI 要素: " + st.UiElements);

            lblStepInfo.Text = string.Join("\n", info);
            SetPictures(st.BeforePath, st.AfterPath);
            if (st.BeforeMarks != null && picBefore.Image != null)
            {
                SaveRecordSettings();   // 「出力の設定」タブで変えた印をすぐ反映する
                var marked = new Bitmap(picBefore.Image);
                using (var g = Graphics.FromImage(marked)) MarkPainter.Draw(g, marked.Size, st.BeforeMarks, settings.ToMarkOptions());
                var old = picBefore.Image;
                picBefore.Image = marked;
                old.Dispose();
            }
        }

        void SetPictures(string before, string after)
        {
            SetPicture(picBefore, before);
            SetPicture(picAfter, after);
        }

        // ファイルを掴んだままにしない(記録の削除・画像の編集ができるように)ため、メモリに読み込んでから表示する
        static void SetPicture(PictureBox box, string path)
        {
            var old = box.Image;
            box.Image = null;
            old?.Dispose();
            if (path != null && File.Exists(path))
                box.Image = Image.FromStream(new MemoryStream(File.ReadAllBytes(path)));
        }

        // 手順の見出し・本文を直す(reset = true なら自動の文章に戻す)。記録フォルダの edits.json に保存する
        void SaveStepText(bool reset)
        {
            var it = SelectedSession;
            var st = SelectedStep;
            if (it == null || st == null) return;
            int index = lbSteps.SelectedIndex;
            try
            {
                if (reset) ReportGenerator.SaveStepEdit(it.Dir, st.Seq, null, null);
                else
                {
                    var edit = new StepDraft(txtStepHeadline.Text, txtStepBody.Text).Changes(st);
                    ReportGenerator.SaveStepEdit(it.Dir, st.Seq, edit.Headline, edit.Body);
                }
                stepDrafts.Remove(st.Seq);
                ReloadSteps(index);
                statusLabel.Text = reset ? "手順 " + st.Number + " を自動の文章に戻しました。" : "手順 " + st.Number + " の文章を保存しました。「出力する」で md / HTML に反映されます。";
            }
            catch (Exception ex) { ShowWarning("保存できませんでした: " + ex.Message); }
        }

        // 選んでいる手順を記録から消す(後ろの手順の番号は 1 つずつ繰り上がる)。画像はごみ箱へ移す
        void DeleteSelectedStep()
        {
            var it = SelectedSession;
            var st = SelectedStep;
            if (it == null || st == null) return;
            if (!Confirm("手順 " + st.Number + ". " + st.Headline + "\n\nを記録から削除します。後ろの手順の番号は 1 つずつ繰り上がります。\n(この手順の画像はごみ箱へ移します)よろしいですか?")) return;
            int index = lbSteps.SelectedIndex;
            try
            {
                SetPictures(null, null);   // 表示中の画像を手放してから消す
                SessionEditor.DeleteStep(it.Dir, st.Seq, interaction.RecycleFile);
                stepDrafts.Remove(st.Seq);
                if (HasUnsavedSessionEdits)
                {
                    // 他の手順や記録名の下書きを残したまま件数と手順だけを更新する。
                    ReloadSteps(index);
                    it.Steps = currentSteps.Count;
                    lvSessions.SelectedItems[0].SubItems[2].Text = it.Steps.ToString();
                }
                else RefreshSessions(it.Dir);
                statusLabel.Text = "手順 " + st.Number + " を削除しました。「出力する」で md / HTML に反映されます。";
            }
            catch (Exception ex) { ShowWarning("削除できませんでした: " + ex.Message); }
        }

        // テンプレートのエディタ。選んでいる記録があれば、それに当てはめてプレビューできる
        // 複数の原記録は変更せず、スナップショットから新しい完成記録を作る。
        void OpenMerge()
        {
            var sources = lvSessions.SelectedItems.Cast<ListViewItem>().Select(i => (SessionItem)i.Tag)
                .OrderBy(item => item.Start, StringComparer.Ordinal).ThenBy(item => item.Dir, StringComparer.OrdinalIgnoreCase)
                .Select(item => item.Dir).ToArray();
            if (sources.Length == 0) return;
            if (HasUnsavedSessionEdits) { ShowInfo("未保存の名前・解説・手順文章があります。先に記録へ保存してから合成してください。"); return; }
            try { using (var form = new MergeForm(sources, Path.GetFullPath(txtRecordsDir.Text.Trim()), null, interaction)) ShowComposition(form); }
            catch (Exception ex) { ShowWarning("合成を開けませんでした: " + ex.Message); }
        }

        void ResumeMerge()
        {
            if (HasUnsavedSessionEdits) { ShowInfo("未保存の名前・解説・手順文章があります。先に記録へ保存してから合成を再開してください。"); return; }
            try
            {
                string root = Path.GetFullPath(txtRecordsDir.Text.Trim());
                string drafts = Path.Combine(root, ".compositions");
                string path = interaction.OpenFile(this, "保存した合成作業を選択", "合成作業 (draft.json)|draft.json", Directory.Exists(drafts) ? drafts : root);
                if (path == null) return;
                using (var form = MergeForm.Resume(path, root, null, interaction)) ShowComposition(form);
            }
            catch (Exception ex) { ShowWarning("合成作業を再開できませんでした: " + ex.Message); }
        }

        void ShowComposition(MergeForm form)
        {
            // モーダルで開き、本体の管理停止から未完了の編集を保護する。
            if (form.ShowDialog(this) == DialogResult.OK && form.MergedDir != null)
            {
                RefreshSessions(form.MergedDir);
                statusLabel.Text = "合成した記録を作りました: " + Path.GetFileName(form.MergedDir);
            }
        }

        void OpenTemplateEditor()
        {
            using (var f = new TemplateEditorForm(settings.EffectiveTemplateDir, SelectedSession?.Dir, interaction))
                f.ShowDialog(this);
            var items = LoadTemplates();
            var keep = CheckedTemplates(clbSesTemplates);
            FillTemplateList(clbSesTemplates, items, keep);
            FillTemplateList(clbTemplates, items, settings.Templates);
        }

        void SaveSessionMeta()
        {
            var it = SelectedSession;
            if (it == null) return;
            try
            {
                string jsonPath = Path.Combine(it.Dir, "session.json");
                var j = JsonNode.Parse(File.ReadAllText(jsonPath, Encoding.UTF8)).AsObject();
                j["caption"] = txtSesCaption.Text.Trim();
                j["description"] = txtSesDescription.Text.Trim();
                File.WriteAllText(jsonPath, j.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), new UTF8Encoding(false));
                it.Caption = txtSesCaption.Text.Trim();
                it.Description = txtSesDescription.Text.Trim();
                RefreshSessions(it.Dir);
                statusLabel.Text = "名前・解説を保存しました: " + it.Name;
            }
            catch (Exception ex) { ShowWarning("保存できませんでした: " + ex.Message); }
        }

        // 出力するフォルダ(指定が無ければ記録フォルダ)
        string SaveFolderOf(SessionItem it) => string.IsNullOrWhiteSpace(txtSesReportDir.Text) ? it.Dir : txtSesReportDir.Text.Trim();

        Dictionary<long, JsonObject> SnapshotDrafts()
        {
            var result = new Dictionary<long, JsonObject>();
            foreach (var step in currentSteps)
                if (stepDrafts.TryGetValue(step.Seq, out var draft))
                {
                    var edit = draft.Changes(step);
                    result[step.Seq] = ReportGenerator.StepEdit(edit.Headline, edit.Body);
                }
            return result;
        }

        ReportGenerator.Options SelectedReportOptions(SessionItem item)
        {
            var templates = CheckedTemplates(clbSesTemplates);
            if (templates.Count == 0)
            {
                ShowInfo("出力するテンプレートを 1 つ以上選んでください。");
                return null;
            }
            return new ReportGenerator.Options
            {
                SessionDir = item.Dir, TemplateDir = settings.EffectiveTemplateDir, Templates = templates,
                ReportDir = txtSesReportDir.Text.Trim(), Caption = txtSesCaption.Text.Trim(),
                Description = txtSesDescription.Text.Trim(), Marks = settings.ToMarkOptions(),
                Drafts = SnapshotDrafts(),
            };
        }

        void OpenGeneratedReports(IEnumerable<string> outputs, string sharing)
        {
            statusLabel.Text = "出力しました（" + sharing + "） " + string.Join(", ", outputs.Select(Path.GetFileName));
            foreach (var path in outputs) OpenPath(path);
        }

        // html = true なら HTML、false なら Markdown で出力し、出力したものをすぐ開く
        void GenerateForSelected(bool html)
        {
            var it = SelectedSession;
            if (it == null) return;
            var options = SelectedReportOptions(it);
            if (options == null) return;
            options.EmbedImages = rbSesEmbed.Checked;
            try
            {
                Cursor = Cursors.WaitCursor;
                var mds = new List<string>();
                var htmls = new List<string>();
                var sharing = new ImageSharing();
                ReportExporter.Write(options, !html, html, mds, htmls, sharing);
                if (!HasUnsavedSessionEdits) RefreshSessions(it.Dir);
                OpenGeneratedReports(html ? htmls : mds, sharing.Message);
            }
            catch (Exception ex) { ShowWarning("出力できませんでした: " + ex.Message); }
            finally { Cursor = Cursors.Default; }
        }
        async Task GenerateDocumentForSelected(bool pdf)
        {
            var it = SelectedSession;
            if (it == null || documentExporting) return;
            var options = SelectedReportOptions(it);
            if (options == null) return;
            var pandoc = txtPandocPath.Text.Trim();
            documentExporting = true;
            pageSessions.Enabled = false;
            statusLabel.Text = pdf ? "PDFを出力しています…" : "DOCXを出力しています…";
            try
            {
                var outputs = await Task.Run(() => new DocumentExporter(pdf, !pdf, pandoc).Export(options));
                if (IsDisposed) return;
                OpenGeneratedReports(outputs, "単独ファイルで共有可能");
            }
            catch (Exception ex)
            {
                if (!IsDisposed) ShowWarning("出力できませんでした: " + ex.Message);
            }
            finally
            {
                documentExporting = false;
                if (!IsDisposed) pageSessions.Enabled = true;
            }
        }

        void DeleteSelectedSession()
        {
            var it = SelectedSession;
            if (it == null) return;
            if (!Confirm("この記録をごみ箱へ移します。\n\n" + it.Dir + "\n\nよろしいですか?(ごみ箱から元に戻せます)")) return;
            try
            {
                SetPictures(null, null);
                interaction.RecycleDirectory(it.Dir);
                displayedSession = null;
                foreach (ListViewItem item in lvSessions.SelectedItems.Cast<ListViewItem>().ToArray()) item.Selected = false;
                ClearSessionDetail();
                RefreshSessions();
            }
            catch (Exception ex) { ShowWarning("削除できませんでした: " + ex.Message); }
        }
    }
}
