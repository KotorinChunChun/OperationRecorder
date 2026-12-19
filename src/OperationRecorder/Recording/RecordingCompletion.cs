using System;
using System.Collections.Generic;
using System.IO;
using OpRec;

namespace OperationRecorderApp;

// 停止・保存はバックグラウンドで行い、完了した段階と成果物をUIスレッドへ返す。
internal sealed class RecordingCompletion
{
    public bool Stopped { get; private set; }
    public string Error { get; private set; }
    public List<string> Markdown { get; } = [];
    public List<string> Html { get; } = [];
    public List<string> Documents { get; private set; } = [];
    public bool HasReports => Markdown.Count + Html.Count + Documents.Count > 0;

    public static RecordingCompletion Finish(IRecordingSession session, AppSettings settings, bool save,
        RecordingControllerDependencies dependencies)
    {
        var result = new RecordingCompletion();
        var native = session as NativeRecordingSession;
        try
        {
            if (!save) native?.DiscardTranscript();
            session.Stop();
            result.Stopped = true;
            if (!save)
            {
                if (dependencies.DeleteDirectory != null) dependencies.DeleteDirectory(session.SessionDir);
                else Directory.Delete(session.SessionDir, true);
                return result;
            }

            native?.Transcribe();
            if (session.SavedCount > 0 && settings.Templates.Count > 0)
                result.Export(settings, session.SessionDir, dependencies);
        }
        catch (Exception error)
        {
            result.Error = error.Message;
        }
        return result;
    }

    void Export(AppSettings settings, string directory, RecordingControllerDependencies dependencies)
    {
        ReportGenerator.Options Options() => new()
        {
            SessionDir = directory, TemplateDir = settings.EffectiveTemplateDir, Templates = settings.Templates,
            ReportDir = settings.ReportDir, Marks = settings.ToMarkOptions(),
        };

        if (settings.OutputMd || settings.OutputHtml)
        {
            if (dependencies.Export != null)
                dependencies.Export(settings, directory, Markdown, Html);
            else
            {
                var options = Options();
                if (string.IsNullOrWhiteSpace(options.ReportDir)) options.ReportDir = null;
                options.EmbedImages = settings.EmbedImages;
                options.Marks ??= MarkOptions.Default();
                ReportExporter.Write(options, settings.OutputMd, settings.OutputHtml, Markdown, Html);
            }
        }
        if (settings.OutputPdf || settings.OutputDocx)
        {
            var converter = new DocumentExporter(settings.OutputPdf, settings.OutputDocx, settings.PandocPath);
            Documents = converter.Export(Options());
        }
    }
}
