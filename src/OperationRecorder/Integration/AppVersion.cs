using System;

namespace OperationRecorderApp;

internal static class AppVersion
{
    internal static string Current { get; } = Format(typeof(AppVersion).Assembly.GetName().Version);

    // Windowsのアセンブリ版は初回版でも末尾に0を補う。公開版では正の訂正番号だけを表示する。
    private static string Format(Version version) => version.ToString(version.Revision > 0 ? 4 : 3);
}
