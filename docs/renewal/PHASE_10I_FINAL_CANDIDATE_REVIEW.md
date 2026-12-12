# Phase 10I以降の最終差分・配布候補レビュー

確認日: 2026-12-12 (JST)
対象ブランチ: `renewal/develop`
基準HEAD: `452baed92b88236e356ad602aaf5acc965d7fa59` (`origin/renewal/develop` と一致)
作業状態: 既存の未コミット差分を保全。今回の作業では製品コード、設定、依存関係、GitHub Actions設定を変更していない。管理資料を新規追加。

## 対象と要求適合

Phase 10I以降のHEADとの差分26ファイルを確認。範囲は既存不具合の修正、保存・同期競合の防止、UI上の説明/アクセシビリティ/可読性、回帰テストに限定され、新機能・仕様拡張は含まれない。

| 領域 | 変更と既存機能への影響 | 回帰・独立レビュー |
|---|---|---|
| カレンダー移動・同期 | 別カレンダーへ移す繰り返し例外は一括移動対象から除外し、個別編集の案内を表示。リモート発生予定の解決は候補が一意の場合のみ採用し、曖昧なら保留してローカル変更を保護。 | 例外の同期済み/未同期、重複・取消候補、カレンダー間混入を合成テストで確認。独立レビューで候補選択のフェイルクローズを確認。 |
| Undoとデータ競合 | Undoが読み取った既存予定、欠損ID、親、作成行、削除済みリモート行集合を記録し、SQLite書込みトランザクション内で保存・削除前に再照合。LastSyncedAtも比較。競合時はUndoを消費せず、他操作の変更を上書きしない。 | 編集競合、ID再利用、想定外の墓標追加、復元例外を合成テストで確認。独立レビューで状態照合と書込みが同一トランザクション内であることを確認。 |
| 保存先保護 | 新規 `OutputPathGuard` をInfrastructureに配置。DB本体/WAL/SHM/journal、ウィンドウ設定、祝日データ、tokenディレクトリ、設定されたOAuthクライアントと衝突する出力を拒否。Windows拡張パス/デバイス形式と既存ReparsePoint経路も拒否。バックアップ、CSV、同期診断の出力では一時ファイルと最終置換前検査を使用。 | 合成DB、sidecar、OAuthパス、拡張DOS/UNC/デバイス形式、junction、キャンセル、hardlink置換を確認。独立レビューで保護対象と一時保存手順を確認。 |
| UI/UX | 現在の月/週/日表示をテーマ連動で明示し、期間移動ボタンの名前/説明を動的化。予定の保存ボタンを見分けやすくし、通知削除ボタンに状態依存の説明を追加。ToDoの進捗100%と完了チェックを連動。検索・一括操作表示からDB実装語を外し、対象外予定を利用者に説明。イベント色の文字コントラストをWCAG 2.1 AA相当の4.5:1を目安に補正。 | TagServiceと表示状態の自動テスト、WPF Releaseビルドを実施。独立レビューは変更を限定的と評価。今回GUI描画・スクリーンリーダー実機確認は未実施。 |
| テスト安定性 | 合成ViewModelの非同期表示月保存を終了時に排出し、テスト用一時DBの削除と競合しないようにする。 | Release全テストを本資料記載の通り実行。 |

### 保存先ガードのTOCTOU評価

ガードは出力開始時に加え、一時ファイル作成後・最終置換直前にも保存先を確認する。既存のjunctionやその他のReparsePointを含む出力/保護対象経路は拒否される。最後の検査とrenameの間に、同じユーザー権限を持つ別プロセスが親ディレクトリを差し替える競合は理論上残る。成立には同一アカウント配下で書込み可能なディレクトリへの並行操作と短いタイミングが必要であり、通常の保存操作で発生するものではないため、大規模なハンドルベース対策は追加していない。

独立レビューはこのレースを狭いローカル競合と評価。hardlink ID/代替データストリームの完全な同一性判定は実装していない。書込みは一時ファイルから置換する方式だが、これら全形式の保護を保証するものではない。junctionは実テスト済み。シンボリックリンクの個別fixture作成は、このWindowsアカウントにリンク作成特権がなく実施できなかった。実装は出力パスの全既存要素で共通の `FileAttributes.ReparsePoint` を検査する。

## 独立レビュー

GPT-6 Luna・Lowによる独立レビューを実施。確認範囲は全uncommitted diff、Undoの状態照合とatomic writer、期待欠損ID/墓標集合、保存先ガード、UI差分、回帰テスト。Critical/High相当の指摘なし、ブロッカーなし。残る注意点は上記のTOCTOU、hardlink/ADS、GUI未確認、symlink fixture未実施。レビュー担当はコード変更・ビルド・テストを行っておらず、検証は別途実行した。

## Release検証

SDK: .NET SDK `10.0.404`。Windows x64。既存worktreeの変更を含む。

- `dotnet test FavGCalSchedulerClone.sln --configuration Release --no-restore --logger trx --results-directory <TEMP> --verbosity quiet`
  - App (`FavGCalSchedulerClone.Tests`): **1083 passed / 0 failed / 0 skipped**。
  - Core (`FavGCalSchedulerClone.Core.Tests`): **559 passed / 0 failed / 0 skipped**。
  - TRX: `%TEMP%\favgcal-release-tests-final\` (App/CoreのTRXを別ファイルで保存)。
- `dotnet build FavGCalSchedulerClone.sln --configuration Release --no-restore --verbosity quiet`: 成功、0 errors。既存NU1510 (`System.Security.Cryptography.ProtectedData`はframeworkで利用可能) warning 1件。

## FDD/SCD配布候補

配布スクリプトは出力先が固定のため、現在のソースを一時隔離コピーへ複製して実行した。元worktreeの既存 `publish`、既存アプリ、ユーザーデータ、設定、OAuth情報には触れていない。両実行ファイルは生成後に起動していない。

候補ルート: `%USERPROFILE%\.codex\toolchains\phase10-final-candidates-20261212`

| 項目 | FDD | SCD |
|---|---|---|
| 実行ファイル | `fdd\FavGCalSchedulerClone.App.exe` | `scd\FavGCalSchedulerClone.App.exe` |
| アプリバージョン | `0.1.0.0` | `0.1.0.0` |
| 種別 | Framework-dependent (`win-x64`) | Self-contained (`win-x64`) |
| Runtime | .NET 10 / Windows Desktop Runtimeを外部に必要とする | .NET Core 10.0.15とWindows Desktop Runtime 10.0.15を同梱 |
| Manifest payload | 65 files | 522 files |
| SHA256SUMS | 66 rows、mismatch 0 | 523 rows、mismatch 0 |
| NuGet license | 18 entries、unknown 0、文書34 | 18 entries、unknown 0、文書34 |
| Runtime license文書 | apphost 10.0.15、2文書 | Core runtime 2文書、Desktop runtime 1文書、apphost 2文書 |
| application LICENSE | 未宣言 | 未宣言 |
| EXE SHA-256 | `DF734A7D27EB5016C7209864A8ACC211FD283C6737696229A1D694F79D213D25` | `DF734A7D27EB5016C7209864A8ACC211FD283C6737696229A1D694F79D213D25` |
| manifest SHA-256 | `3E62190C0F9381E5B08C7375636FAA9AA2A23F3B5C2E8B9BDF8F83313BAED5F0` | `34DAB4F7E3D84B25C83D327C940B4CAC38C1F7C46C521DD6C0212E6FB551F8C3` |
| SHA256SUMS SHA-256 | `256AC3DC573EAA9039CD9E008E46ACEA8DDB01571280861680F6415C5881C923` | `D41901FE677E696A95C63D0AE6A7173F68423D83795A311AED9FB9F9D898C083` |

Manifest内の全payloadとSHA256SUMSの全行を実ファイルと照合し、不一致0を確認。認証情報、DB、token、個人予定CSV/ICS、ログは候補に含まれない。`Data/JapaneseHolidays.csv`は製品同梱の祝日データ。アプリ自身のLICENSEが未宣言のため、候補生成・検査は配布許可や公開承認を意味しない。

## UI・UXの手動確認項目

次回の受入モード起動では、予定データを作成した合成rootと同じGUIDの `--acceptance-id` を使用し、実OAuth/Google接続・通常AppDataへのfallbackを行わない。確認時はウィンドウタイトルの「(受入試験)」を確認する。

1. 1600x900程度と1920x1080で起動し、ウィンドウ幅を通常範囲で狭めても月/週/日、今日、期間移動、追加、検索などの上部操作が原則1段で読めて操作できること。
2. 月/週/日切替後、現在の表示がテーマ色で明瞭に選択され、キーボードフォーカスと両立すること。期間・年移動のラベル、ツールチップ、アクセシビリティ名が一致すること。
3. 予定編集画面で開始/終了とアラームが意図した横並び、登録/保存ボタンの可読性、通知の削除/既定値復帰説明を確認すること。
4. ToDoの進捗を100%にすると完了になり、完了を解除すると最後の未完了進捗へ戻ること。
5. 合成タグ色・予定色で文字が読みやすいこと。検索結果件数、一部表示の案内、一括対象外の案内が利用者に分かる表現であること。
6. 合成出力先でCSV/バックアップ/診断exportの保存とキャンセルを確認し、DB/token/OAuth JSON等を出力先に指定しないこと。

今回GUIでの描画/操作、実OAuth、実Calendar接続は行っていない。低解像度試験も対象外。

## GitHub Actionsと公開状態

`.github/workflows/build-test.yml` は `push` と `pull_request` で動作し、ブランチ/path filterはない。前回の最終検証時点のHEADは `[skip ci]` 付きコミットであり、履歴上も従来この抑止markerが使用されている。GitHub公式説明では `[skip ci]` は `push`/`pull_request` 起動を抑止するが、必須checkがskipによりPendingとなる場合がある。前回検証・候補生成時点ではcommit/Push/PR/Actions起動はしておらず、リモート `renewal/develop` は基準HEADと同一だった。後続のコミット/Push結果はGit履歴と完了報告で確認する。

参照: [GitHub Docs - Skipping workflow runs](https://docs.github.com/en/actions/how-tos/manage-workflow-runs/skip-workflow-runs)。

## レビュー用パッチ

今回のHEAD差分を、未追跡の `OutputPathGuard.cs` と本管理資料を含めてパッチ化する。生成配布物、DB/予定データ、OAuth/client secret、token、ユーザー固有情報はパッチに含めない。保存先は候補ルート内の `handoff\phase10-final-review.patch`。
