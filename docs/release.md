# OperationRecorderのリリース手順

正式配布はWindows 11 x64向けの自己完結インストーラーです。親KotorinToysの共通メンテナンスとInno Setup定義を使用し、OperationRecorderの独立Git管理を維持します。

## 生成と検証

1. 子の変更・版を確認し、`pwsh -NoProfile -File .\dev\scripts\Test-OperationRecorder.ps1 -Suite Core`を実行します。実入力・撮影の確認は`-Suite Desktop`を明示し、環境不足の`blocked`を合格と区別します。詳細は[自動テスト](testing.md)を参照してください。
2. 子のコミットと親のGitリンクを確定し、親の採用ソースだけを隔離してパッケージを生成します。

```powershell
cd C:\develop\KotorinToys
pwsh -File .\dev\scripts\stage-release-source.ps1 -Ref <採用親コミット>
pwsh -File <出力された隔離ソース>\dev\scripts\publish-packages.ps1 -Products OperationRecorder -RecordVersion <対象の親記録版>
```

生成結果のパスを指定して、インストーラーを作成します。

```powershell
pwsh -File <出力された隔離ソース>\dev\scripts\build-installers.ps1 -Products OperationRecorder -PackageDirectory <生成されたパッケージディレクトリー> -RecordVersion <対象の親記録版>
```

引数の正本は親の最新スクリプトです。版別の生ログ・ハッシュ台帳・検証結果は、親の`dev/history/vX.Y.Z/logs/<実行識別子>/`へ出力します。

対象外の子リポジトリが未配置の場合は、親とOperationRecorderの採用コミットだけを同じGit archive方式で抽出し、release-source.jsonへ採用元を記録します。未配置の別製品の復元や作業差分のコピーは行いません。

3. 発行物の`OperationRecorder.runtimeconfig.json`に`Microsoft.NETCore.App`と`Microsoft.WindowsDesktop.App`が含まれ、フレームワーク依存になっていないことを確認します。プロジェクトに固定した版を公開時の公式最新修正版と配布安全ゲートで照合します。
4. `MANUAL.md`、`operation-recorder/MANUAL.md`、`templates/`、`Assets/app.ico`、`docs/`、`config/shortcuts.json`、`config/replay-example.json`、`config/replay-learning-prompt.md`、`config/replay-learning-response.schema.json`、`scripts/Invoke-OperationReplay.ps1`、`scripts/New-OperationReplayWithCodex.ps1`、Markdigの`THIRD-PARTY-NOTICES.md`、.NETの`runtime-licenses/`、共通`maintenance/`を同梱します。利用者設定・記録・秘密情報を含めません。
5. インストール後の製品識別・起動・表示・正常停止と、記録・保存・未保存編集時の停止拒否を確認します。

## GitHub公開とカタログ登録

公開先は[OperationRecorder](https://github.com/KotorinChunChun/OperationRecorder)です。製品版をX.Y.Zとすると、タグ`vX.Y.Z`のReleaseに`OperationRecorder-X.Y.Z-setup.exe`、`OperationRecorder-SHA256SUMS.txt`、`OperationRecorder-packages.json`を登録し、匿名のHTTP再取得で容量・SHA-256を照合します。既存タグや資産は差し替えません。

親の公開`config/tools.json`へ版・公開状態とリポジトリURLを反映します。「公開情報一覧の更新」Actionsを実行し、release-indexブランチに対象タグ・資産が掲載されたことを確認します。タグ・公開日・インストーラーURL・容量・SHA-256は本体が一覧と製品別台帳から照合します。本体の「状態を更新」後、OperationRecorderを選択すると「インストール」または「アップデート」が利用できます。公開情報のキャッシュは最大5分残る場合があります。カタログ更新と子の公開だけで、本体の実行バイナリーを自動的に更新することはありません。

## 訂正版

軽微な修正や配布物の作り直しには、[KotorinToysの訂正公開手順](https://github.com/KotorinChunChun/KotorinToys/blob/main/docs/development/corrected-releases.md)を使います。訂正元の `vX.Y.Z` ブランチを維持し、最初の訂正は `vX.Y.Z.1` とします。次の訂正は直前に公開した第4成分に1を加えます。公開前のやり直しでは同じ番号を使い、一度公開した番号は取り下げ後も再利用しません。

- 訂正する版を `src/OperationRecorder/OperationRecorderApp.csproj` と `tool.json` に入れ、タグ、EXE、画面タイトル、管理IPC、Innoの導入登録、セットアップ名、配布台帳がすべて同じ4成分を返すことを確認します。初回版は3成分のままです。版別の要求・計画・報告と試験台帳は対象版の `dev/history/vX.Y.Z.N/` へ記録します。必要に応じて `dev/scripts/Update-TestCaseManifest.ps1` で試験台帳を生成します。
- 配布形式と製品ID `KotorinToys.OperationRecorder` を引き継ぎます。新規導入と旧版からの上書きで、導入済み版の検出、管理起動・停止、設定と記録の保持を確認します。実際のインストーラーの署名状態とSHA-256を検証します。署名する場合は発行元と時刻印を確認し、署名後のファイルでハッシュを確定します。
- 4成分対応済みのKotorinToysが利用者に届いた後、直前のRelease本文と通常版・開発版の区分を控えます。旧Releaseを先に取り下げ、旧タグを保持します。親の `config/withdrawn-releases.json` に対象タグと配布区分を記録し、公開索引から旧版が消えたことを確認します。
- 旧版の配布区分を引き継ぎ、訂正後の仕様と資産名で本文を整えます。[共通リリースノート](https://github.com/KotorinChunChun/KotorinToys/blob/main/docs/development/release-notes-template.md)に沿ってEdge向けダウンロード手順を入れ、親の `publish-releases.ps1` に `-CorrectionNotes` で本文を渡します。公開した資産を匿名取得して照合し、更新した公開索引と本体で訂正版が選ばれることを確認します。


配布の結果は子の`dev/history/vX.Y.Z/vX.Y.Z-imp.md`と、親の対象版報告へ残します。生ログや配布物はGitに登録しません。
