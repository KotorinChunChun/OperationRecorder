# 第三者ソフトウェアの配布通知

## 任意導入のHaas-ja-v1.5

「モデルを導入」でThird Intelligenceの[Haas-ja-v1.5-ONNX](https://huggingface.co/third-intelligence/Haas-ja-v1.5-ONNX/tree/c456bae7792f550169e40c6141ce311f112795c7)のINT8音声認識用ファイルと、[Haas-ASRのONNXランナー](https://github.com/third-intelligence/Haas-ASR/tree/b4c7a4febb51c91ca8ec9d11e1851ae61022866c/ondevice)を取得します。両者はApache License 2.0です。[ライセンス原文](https://github.com/third-intelligence/Haas-ASR/blob/b4c7a4febb51c91ca8ec9d11e1851ae61022866c/LICENSE)は専用環境の `venv/Lib/site-packages/ondevice/LICENSE` に保存されます。実行時は専用環境のONNX RuntimeとNumPyを使います。

## Windows SDK for .NET / C#/WinRT runtime

WGCのWinRT投影に.NET SDKが解決するMicrosoft.Windows.SDK.NET.Refを使用します。今回の検証で解決された版は10.0.19041.57です。出力にはMicrosoft.Windows.SDK.NET.dllとWinRT.Runtime.dllが含まれます。パッケージnuspecの著作権表示は© Microsoft Corporation. All rights reserved.、ライセンス参照は https://aka.ms/WinSDKLicenseURL です。SDK由来の依存を独自コードのMITライセンスと混同しません。

## Markdig 0.38.0

MarkdownからHTMLへの変換にMarkdigを使用しています。NuGetパッケージの`markdig.nuspec`に記載されたライセンスはBSD-2-Clauseです。

- プロジェクト: https://github.com/lunet-io/markdig
- パッケージ: https://www.nuget.org/packages/Markdig/0.38.0
- 原文: https://github.com/lunet-io/markdig/blob/f734e915682764162cee034aeb50a653e81cbef9/license.txt

以下はパッケージが参照するコミットのライセンス原文です。

```text
Copyright (c) 2018-2019, Alexandre Mutel
All rights reserved.

Redistribution and use in source and binary forms, with or without modification
, are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this
   list of conditions and the following disclaimer.

2. Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND
ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## NAudio.WinMM / NAudio.Core 2.2.1

マイク録音と文字起こし用WAVの読み書きにNAudioを使用しています。両NuGetパッケージのライセンスはMITです。

```text
Copyright (c) Mark Heath 2023

Permission is hereby granted, free of charge, to any person obtaining a copy of
this software and associated documentation files (the "Software"), to deal in
the Software without restriction, including without limitation the rights to
use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of
the Software, and to permit persons to whom the Software is furnished to do so,
subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## .NET

Windowsの音声認識には `System.Speech` 10.0.0を使用します。Copyright (c) .NET Foundation and Contributors。MITライセンスの許諾条項と免責条項は上記と同文です。[System.Speechの配布情報](https://www.nuget.org/packages/System.Speech/10.0.0)

正式インストーラーには.NET 10.0.14のランタイムを同梱します。配布元のライセンスと第三者通知は`runtime-licenses/`、メンテナンスプログラムの通知は`maintenance/runtime-licenses/`へ収録します。
