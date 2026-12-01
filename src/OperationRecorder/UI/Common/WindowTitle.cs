namespace OperationRecorderApp
{
    // 製品版を実行アセンブリから読み、独自画面のタイトルを一か所で組み立てる。
    public static class WindowTitle
    {
        public static string Create(string screen = null)
        {
            var title = "OperationRecorder - ver " + AppVersion.Current;
            return string.IsNullOrWhiteSpace(screen) ? title : screen + " - " + title;
        }
    }
}
