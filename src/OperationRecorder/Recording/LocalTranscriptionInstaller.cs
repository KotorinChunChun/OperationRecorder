using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace OperationRecorderApp
{
    internal sealed class LocalTranscriptionInstaller(string settingsDirectory, string haasStorageDirectory = null)
    {
        const string Marker = ".operation-recorder-model";
        const string Ready = ".ready";
        const string UvRelease = "https://github.com/astral-sh/uv/releases/download/0.13.7/uv-x86_64-pc-windows-msvc.zip";
        const string UvHash = "0cdc5b38fe5a8168ed6a25814f5ba43c21d313dd3187314fccb37b7cec46e021";

        static readonly (string File, string Hash)[] WhisperFiles =
        [
            ("config.json", "b55496ac7940a7ae47d2c01eab40edfd8701feec1229d9cce3b40014383fb828"),
            ("model.bin", "3e305921506d8872816023e4c273e75d2419fb89b24da97b4fe7bce14170d671"),
            ("tokenizer.json",
                "fb7b63191e9bb045082c79fd742a3106a12c99513ab30df4a0d47fa6cb6fd0ab"),
            ("vocabulary.txt", "34ce3fe1c5041027b3f8d42912270993f986dbc4bb34cf27f951e34a1e453913"),
        ];

        const string HaasRepository = "third-intelligence/Haas-ja-v1.5-ONNX/resolve/c456bae7792f550169e40c6141ce311f112795c7/Haas-ja-v1.5-int8";
        const string HaasRuntime = "https://raw.githubusercontent.com/third-intelligence/Haas-ASR/b4c7a4febb51c91ca8ec9d11e1851ae61022866c/";

        static readonly (string File, string Hash)[] HaasFiles =
        [
            ("config.json", "e3ccbbed7eb0e69088bfe80bf33a5daa1784875af8fda99095614c22bcd5c7b9"),
            ("decoder.bin", "204b6001f3b2e7b7bd0e1092f74b2ce65eac72ba6fb7016ea93a9c59aa74a02a"),
            ("encoder.onnx", "b273cdd8d185dfcac1814fde5bf7065af3f0f98fd699ddc6eb796c31fbbd80a1"),
            ("encoder_weights.bin", "5bdc29727071800d5164282b04024703d8bda5e4eeae5b8d5db9a57f3fc9072d"),
            ("mel_filterbank.f32", "eb5cf9eb93b8038062ebc849b14ec85098abe1c915bc22262be8ad336bcf563a"),
            ("mel_window.f32", "6a66c2c694505b41b8987c4885a618e1a32612b43a4935a208a3c9c956b22d02"),
            ("tokenizer.json", "84b89b105a1fad5df41331da14326f3edb80ecb9970a9bda5f1892b5c278a832"),
            ("vocab.json", "156c91933e9297a962ace483cf6a82af744e973c68ed6087b9b283ea0ed5c0d0"),
        ];

        static readonly (string File, string Hash)[] RunnerFiles =
        [
            ("LICENSE", "cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30"),
            ("ondevice/common/__init__.py", "8efedf7cca22143216192db5ce4d9a84c0929661b4320229e936efa9b7f058c0"),
            ("ondevice/common/decoder.py", "d7c02677fbb5dc9e6a0d5b8c962b2556bfaf9545b874a10936fc8418da753826"),
            ("ondevice/common/runtime.py", "3d34928b9ba0b6ae19716ef0d02dcaae875715b81e90c02f4bd0c5fd8da47922"),
            ("ondevice/common/tokenizer.py", "e915bc0ea1ac1e2c01b76a11dd3facc5d4dce730d148581faaa6647bacbf4b4a"),
            ("ondevice/onnx/__init__.py", "df46d290b9a809759452e995f86bb0537172b5777817443fb47b30b543c29ade"),
            ("ondevice/onnx/boosting.py", "009bb56df26418d48680cfd9657e4dcedf4fc9e7f10baa2c02389875813b121a"),
            ("ondevice/onnx/decoder.py", "ed1e31134ce3836c4aa92a4486488d7ede44044093fac8f05fbaaa7750fea856"),
            ("ondevice/onnx/run.py", "ba2ff7a155cf991d4a767c4d722df0d0ea2b3bde24cd91967ea0b5e781688b3b"),
        ];

        string Root(TranscriptionProvider provider)
        {
            if (provider is not (TranscriptionProvider.Haas or TranscriptionProvider.Whisper))
                throw new ArgumentException("WhisperかHaasを選んでください。");
            if (provider == TranscriptionProvider.Whisper)
                return Path.GetFullPath(Path.Combine(settingsDirectory, "local-models", "Whisper"));
            string directory = string.IsNullOrWhiteSpace(haasStorageDirectory) ? settingsDirectory : haasStorageDirectory;
            if (!Path.IsPathFullyQualified(directory) || Path.GetFullPath(directory).StartsWith(@"\\", StringComparison.Ordinal))
                throw new ArgumentException("Haasの保存先にはローカルの絶対パスを指定してください。");
            return Path.GetFullPath(Path.Combine(directory, "local-models", "Haas-ja-v1.5"));
        }

        static string RunnerPath(string root, string file) =>
            Path.Combine(root, "venv", "Lib", "site-packages", file == "LICENSE" ? "ondevice/LICENSE" : file);

        internal static bool HasHaas15Model(string directory) =>
            HaasFiles.All(entry => File.Exists(Path.Combine(directory, entry.File)));

        public void ResolveHaas(AppSettings settings)
        {
            string oldRoot = Path.Combine(settingsDirectory, "local-models", "Haas");
            bool empty = string.IsNullOrWhiteSpace(settings.HaasPython) && string.IsNullOrWhiteSpace(settings.HaasModel);
            bool legacy = string.Equals(settings.HaasPython, Path.Combine(oldRoot, "venv", "Scripts", "python.exe"), StringComparison.OrdinalIgnoreCase)
                && string.Equals(settings.HaasModel, Path.Combine(oldRoot, "model"), StringComparison.OrdinalIgnoreCase);
            if ((empty || legacy) && Installed(TranscriptionProvider.Haas))
                (settings.HaasPython, settings.HaasModel) = Paths(TranscriptionProvider.Haas);
        }

        public (string Python, string Model) Paths(TranscriptionProvider provider)
        {
            string root = Root(provider);
            return (Path.Combine(root, "venv", "Scripts", "python.exe"), Path.Combine(root, "model"));
        }

        public bool Installed(TranscriptionProvider provider)
        {
            try
            {
                string root = Root(provider);
                AutomationWorkspace.CheckLinks(root);
                var (python, model) = Paths(provider);
                string marker = Path.Combine(root, Marker);
                AutomationWorkspace.CheckLinks(marker);
                AutomationWorkspace.CheckLinks(python);
                AutomationWorkspace.CheckLinks(model);
                return File.Exists(marker) && File.ReadAllText(marker) == provider.ToString() &&
                    File.Exists(Path.Combine(root, Ready)) && File.Exists(python) &&
                    (provider != TranscriptionProvider.Haas || RunnerFiles.All(file => File.Exists(RunnerPath(root, file.File)))) &&
                    (provider == TranscriptionProvider.Haas ? HaasFiles : WhisperFiles).All(file => File.Exists(Path.Combine(model, file.File)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return false;
            }
        }

        public void Remove(TranscriptionProvider provider)
        {
            string root = Root(provider);
            AutomationWorkspace.CheckLinks(root);
            using var lease = Acquire(root);
            RemoveOwnedDirectory(provider, root);
        }

        static FileStream Acquire(string root)
        {
            string path = root + ".lock";
            AutomationWorkspace.CheckLinks(path);
            Directory.CreateDirectory(Path.GetDirectoryName(root));
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }

        static void RemoveOwnedDirectory(TranscriptionProvider provider, string root)
        {
            if (!Directory.Exists(root)) return;
            string marker = Path.Combine(root, Marker);
            AutomationWorkspace.CheckLinks(marker);
            if (!File.Exists(marker) || !string.Equals(File.ReadAllText(marker), provider.ToString(), StringComparison.Ordinal))
                throw new IOException("このツールが導入したフォルダーと確認できないため削除できません。");
            foreach (string entry in Directory.EnumerateFileSystemEntries(root))
                if (!string.Equals(entry, marker, StringComparison.OrdinalIgnoreCase)) RemoveEntry(entry);
            File.Delete(marker);
            try { Directory.Delete(root); }
            catch (IOException) { if (Directory.Exists(root)) File.WriteAllText(marker, provider.ToString()); throw; }
            catch (UnauthorizedAccessException) { if (Directory.Exists(root)) File.WriteAllText(marker, provider.ToString()); throw; }
        }

        static void RemoveEntry(string path)
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return;
            var attributes = File.GetAttributes(path);
            bool directory = (attributes & FileAttributes.Directory) != 0;
            if ((attributes & FileAttributes.ReparsePoint) == 0)
            {
                if ((attributes & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
                if (directory)
                    foreach (string entry in Directory.EnumerateFileSystemEntries(path)) RemoveEntry(entry);
            }
            if (directory) Directory.Delete(path);
            else File.Delete(path);
        }

        public async Task Install(TranscriptionProvider provider, IProgress<string> progress, CancellationToken cancellation)
        {
            string root = Root(provider);
            AutomationWorkspace.CheckLinks(root);
            using var lease = Acquire(root);
            if (Installed(provider)) return;
            if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
                throw new PlatformNotSupportedException("自動導入はx64版に対応しています。手動でPythonとモデルを参照してください。");
            if (Directory.Exists(root)) RemoveOwnedDirectory(provider, root);
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, Marker), provider.ToString());
            var (python, model) = Paths(provider);
            bool haas = provider == TranscriptionProvider.Haas;
            string package = haas ? "onnxruntime==1.32.0" : "faster-whisper==1.2.1";
            string repository = haas ? HaasRepository
                : "Systran/faster-whisper-small/resolve/536b0662742c02347bc0e980a01041f333bce120";
            try
            {
                using var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
                progress?.Report("Python環境を準備中…");
                string archive = Path.Combine(root, "uv.zip"), uv = Path.Combine(root, "uv.exe");
                await Download(client, UvRelease, UvHash, archive, cancellation).ConfigureAwait(false);
                using (var zip = ZipFile.OpenRead(archive))
                {
                    var entry = zip.Entries.Single(file => file.Name == "uv.exe");
                    entry.ExtractToFile(uv);
                }
                File.Delete(archive);
                await Execute(uv, root, cancellation, "python", "install", "3.12", "--no-bin").ConfigureAwait(false);
                await Execute(uv, root, cancellation, "venv", "--managed-python", "--python", "3.12", Path.Combine(root, "venv")).ConfigureAwait(false);
                await Execute(uv, root, cancellation, "pip", "install", "--python", python, "--only-binary", ":all:",
                    "--default-index", "https://pypi.org/simple", package, "numpy").ConfigureAwait(false);
                if (haas)
                {
                    progress?.Report("Haas-ja-v1.5の認識環境を準備中…");
                    foreach (var (file, hash) in RunnerFiles)
                    {
                        string target = RunnerPath(root, file);
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        await Download(client, HaasRuntime + file, hash, target, cancellation).ConfigureAwait(false);
                    }
                }
                await Execute(python, root, cancellation, "-I", "-c", haas ? "from ondevice.onnx.run import OnnxTranscriber" : "import faster_whisper").ConfigureAwait(false);
                Directory.CreateDirectory(model);
                foreach (var (file, hash) in haas ? HaasFiles : WhisperFiles)
                {
                    progress?.Report("モデルを取得中（" + file + "）…");
                    await Download(client, "https://huggingface.co/" + repository + "/" + file, hash,
                        Path.Combine(model, file), cancellation).ConfigureAwait(false);
                }
                if (haas)
                    await Execute(python, root, cancellation, "-I", "-c",
                        "from ondevice.onnx.run import OnnxTranscriber; import numpy as np; OnnxTranscriber('model', provider='cpu', threads=4).transcribe(np.zeros(16000, dtype=np.float32))").ConfigureAwait(false);
                File.WriteAllText(Path.Combine(root, Ready), "");
            }
            catch
            {
                try { RemoveOwnedDirectory(provider, root); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                throw;
            }
        }

        static async Task Download(HttpClient client, string url, string hash, string local, CancellationToken token)
        {
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var file = new FileStream(local, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, useAsync: true);
            await response.Content.CopyToAsync(file, token).ConfigureAwait(false);
            file.Position = 0;
            if (!string.Equals(hash, Convert.ToHexString(await SHA256.HashDataAsync(file, token).ConfigureAwait(false)), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("ダウンロードしたファイルの照合に失敗しました。");
        }

        static async Task Execute(string executable, string root, CancellationToken token, params string[] arguments)
        {
            var launch = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root };
            foreach (string key in launch.Environment.Keys.Where(key => key.StartsWith("UV_", StringComparison.OrdinalIgnoreCase)).ToArray())
                launch.Environment.Remove(key);
            launch.Environment["UV_NO_CONFIG"] = "1";
            launch.Environment["UV_NO_CACHE"] = "1";
            launch.Environment["UV_PYTHON_INSTALL_DIR"] = Path.Combine(root, "python");
            launch.Environment["UV_PYTHON_BIN_DIR"] = Path.Combine(root, "bin");
            foreach (string argument in arguments) launch.ArgumentList.Add(argument);
            using var process = Process.Start(launch) ?? throw new IOException("Pythonのセットアップを開始できません。");
            try { await process.WaitForExitAsync(token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().ConfigureAwait(false);
                throw;
            }
            if (process.ExitCode != 0) throw new IOException("Pythonのセットアップに失敗しました。ネットワーク接続を確認してください。");
        }
    }
}
