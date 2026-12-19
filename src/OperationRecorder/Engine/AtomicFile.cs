using System.IO;
using System.Text;

namespace OpRec;

// 保存先の範囲とリンクは、記録と自動操作それぞれの規則で呼び出し前に検証する。
internal static class AtomicFile
{
    public static void WriteText(string path, string temporary, string text)
    {
        bool created = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                stream.Write(Encoding.UTF8.GetBytes(text));
                stream.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
        finally
        {
            if (created && File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
