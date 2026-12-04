# Phase 9F 独立レビュー：未完了の作業記録

対象: renewal/develop `a1e2661f91ba3551c4b0131f587154ab8908320f`。指示書 `e745802fa3bbcf4794005b23ccde6f8b0c8cb66c`。開始時の作業ツリーはクリーンで、リモート対象ブランチは対象SHAと一致した。

## 進捗と制約

全体レビューは未完了。追跡382ファイルのうち、今回内容を確認したのは `.github/workflows/build-test.yml` の1ファイルのみで、残る381ファイルは独立レビュー未確認。ファイル分類別の照合、旧mainとの差分の機能別レビュー、呼出経路の検証、問題台帳の照合は未実施。旧main `ec1ebc34f290ef42844c4c852f7da2057bd3255a` との差分は187ファイル。従来の監査完了率を今回のレビューの根拠には使わない。

workflowはpush/pull_requestで起動する設定である。今回のコミットには `[skip ci]`、pushには `ci.skip` を使用する。

## 検証

- `DOTNET_ROOT=/workspace/.dotnet ./scripts/cloud-env.sh test`: 終了コード0、469成功、失敗0、スキップ0。
- `DOTNET_ROOT=/workspace/.dotnet ./scripts/cloud-env.sh build`: 終了コード0、警告0、エラー0。Windowsテストはコンパイルのみ。
- PowerShell fixture、FDD/SCD生成、公式脆弱性情報照合、Windows実行は今回未実施。実Google・実OAuth・実ユーザーデータは使用していない。

## 指摘と引継ぎ

不具合の検証は未着手であり、優先度別件数やP0/P1の不存在は判断できない。Cloud追加修正の要否も未判定。指定された独立レビューが未完了のため、その結果に基づくローカル引継ぎ可否は判断保留。

Superpowers `using-superpowers`、`requesting-code-review`、`verification-before-completion` を読み、証拠と未実施範囲の明示に適用。独立サブエージェントによるレビューは未実施。メインモデルはGPT-6.1 Terra、推論強度は確認できない。

## 継続調査（2026-12-04）

対象コードは引き続き `a1e2661`。その後の `acbc4e9` は本報告書のみの追加。開始時の作業ツリーはクリーンで、リモートは `acbc4e9` と一致した。今回、同期・認証、SQLite・バックアップ、配布をそれぞれ独立エージェントに割り当て、検索画面のページ状態・検索サービス・DB検索の一部を直接確認した。大規模ファイルの全体は確認しておらず、全ファイル監査は未完了。先の1/382に加え、部分確認したファイルは完了扱いにせず、完了率は1/382のままとする。

### 指摘候補（動作再現未実施）

- **R-001、P2相当、配布手順の互換性**：`README.md:158` はPowerShellのバージョンを指定せず `publish-release.ps1` の実行を案内する。`scripts/ReleaseLicenseMetadata.ps1:232` と `scripts/publish-release.ps1:179` は `[IO.Path]::GetRelativePath` を使用し、Windows PowerShell 5.1 の .NET Framework ではこのAPIがない。5.1で実行した場合に発行が失敗する懸念。PowerShell 7の明示と起動時のバージョン検査、または互換実装を推奨。Windows PowerShellでの実行による再現は未実施。Cloudでfixtureを用意して確認可能。一般利用者の配布手順確認に影響。
- **R-002、P2相当、条件付き配布障害**：`scripts/ReleaseLicenseMetadata.ps1:153-171,212-213` はNuGetの `license type="file"` で指定されたファイルを収集する一方、本文の存在をファイル名の `license` / `copying` 接頭辞で判断する。パッケージが他の合法な名前（例 `legal/terms.txt`）を指定し、他に該当する名前の文書がない場合、存在する指定ファイルを追加した後に「全文取得不可」として中断する。既存出力の保護を維持しつつ、検証済みの指定ファイル自体を本文として扱う修正を推奨。コード上の条件を確認したが実行再現と現行依存への該当は未確認。Cloud修正・合成fixtureによる検証が可能。

同期の固定OAuthユーザーキーについては `GoogleCalendarApi.cs:38-44` とJSONパス変更時の `MainViewModel.Settings.cs:122-176` を部分確認した。既存I-007と重複する懸念であり、SDKのトークン再利用と別client ID切替時の影響は未確認。新規の確定不具合には数えない。SQLite移行と復元の主要経路では事前検証、journal、rollback、transactionを部分確認したが、電源断・Windows ACL・別プロセス競合を含む安全性を保証するレビューではない。検索では範囲制限・検索ページ状態・打切り表示の接続を部分確認し、検索結果全体の正確性は未判定。

今回PowerShell、配布生成、追加テストは実施していない。前節の469件とビルドは前回の実測。指摘候補の再現と全範囲レビューを終えるまで、P0/P1の不存在、Cloud修正要否、引継ぎ可否は判定しない。

独立エージェント3件はGPT-6.1 Terra・lowを指定し、同期、データ保護、配布を担当した。再委任はない。独立エージェント報告はコードで一部照合し、未検証の事項を上記のとおり区別した。

## 追加レビュー結果（2026-12-04）

対象は引き続き `a1e2661f91ba3551c4b0131f587154ab8908320f`。この報告書のコミットはレビュー資料のみ。現在の追跡ファイルは383件で、対象SHAでのレビュー対象382件に本報告書自身を加えた数である。過去のソース監査状態は今回の独立レビュー状態へ転用していない。

### 確認された問題

1. **R-002 / P2 / 条件付きの配布停止（合成fixtureで再現）** — `scripts/ReleaseLicenseMetadata.ps1:153-171,212-213`。nuspecで `license type="file"` として既存の `legal/terms.txt` を宣言する合成パッケージを渡すと、metadata解決は `Resolved`、`licenseFileExists=True` になるが、文書コピー関数はファイル名が `license` / `copying` で始まらないため本文なしと判定し、`A full license text could not be collected ... (file)` で停止した。正常ファイルを誤って拒否し、配布成果物を作成できない。宣言済みでpackage root内にあるlicense fileを本文として認識することを推奨。隔離されたPowerShell 7.5.4上でproduction関数を使って再現し、既存fixtureも成功。現行18依存に同じ名前のlicense fileは見つかっていない。通常ファイル名でないlicense pathの依存追加時に発生する。
2. **R-003 / P2 / Windowsテストの構成依存（静的に確認）** — `FavGCalSchedulerClone.Core.Tests/BackupRestoreProcessCrashTests.cs:126-130`。子dotnet testプロセスが常に `-c Release --no-build --no-restore` を使う。Debugのみビルドした状態では子プロセスが実行できず、古いRelease成果物が残る場合は親と異なるバイナリを検証する。READMEで案内する構成未指定の通常 `dotnet test` に影響し得る。親の構成を子へ伝えるか、同一ビルド成果物を使う方法を推奨。今回この失敗モードを実行再現していない。Linux child-process test自体は過去のsuiteに含まれるが、この構成差を検証した証拠ではない。
3. **R-004 / P2 / 旧形式データ移行の無警告欠落（合成fixtureで再現）** — `FavGCalSchedulerClone.App/Services/FavGCalSchedulerImportService.cs:22-51,321-342,372-432` と `FavGCalSchedulerClone.App/Views/Dialogs/FavGCalImportDialog.cs:143-155`。有効なheaderとイベントrecord markerを持つFavScheduleファイルで、location文字列長だけを不正値にすると、production parserはrecordを読み飛ばす。Analyze結果は予定0件・解析エラー0件・警告0件であり、画面は検出予定0件と表示する。文字列長を正常値にした対照fixtureでは予定1件となった。移行元の一部予定が利用者へ通知されず移行から欠落する。レコードごとのparse failure数と警告を分析結果へ含め、正常recordを維持しつつ暗黙の欠落を示さないことを推奨。隔離合成データのみでproduction import parserを使い再現。既存I-032はGoogle Calendar export ZIPの上限で、このlegacy形式欠落とは別件。
4. **R-005 / P2候補 / クイック検索表示とページ操作の検索語不一致（静的追跡）** — `FavGCalSchedulerClone.App/ViewModels/MainViewModel.cs:303-311`, `MainViewModel.Search.cs:190-205`, MainWindow search results XAML。検索完了後にSearchQueryを変更しても結果一覧とそのpage stateは残る。次/前ページ処理は現在のSearchQueryと旧page stateのsnapshot/page indexで検索を行う一方、結果ペインに表示中結果の検索語を示す表示は確認できない。入力語と画面結果が異なる状態で利用者が誤認し得る。検索語変更時に結果を無効化する、または実行済み語を保持・表示しページ操作で同じ語を使う方針を推奨。実行再現とWindows UI確認は未実施。既存QuickSearchConcurrency testは検索途中のquery変更を扱うが、検索完了後の変更→ページ移動を確認していない。
5. **R-006 / P2候補 / 選択同期の再試行後に復旧済み新規予定を古いsnapshotで処理（静的追跡）** — `FavGCalSchedulerClone.Application/Services/GoogleCalendarSyncEngine.cs:334-375`。不明なcreate結果の復旧後、calendar dirty一覧を再読込する一方、selectedDirtyは復旧前の一覧から作られる。stable-ID復旧で更新されたlocal rowと古いplanのID情報が異なる際は安全側のskipが起こり得て、選択再同期に復旧した予定を同時にpushできない可能性。重複作成は確認していない。復旧後に選択対象を再読込してplanを組むことを推奨。同期fakeでのエンドツーエンド再現は未実施。
6. **R-007 / P2テスト品質 / 起動終了ソース検査の陳腐化（静的に確定）** — `FavGCalSchedulerClone.Tests/StartupShutdownRegressionTests.cs:17-23,101-119`。テストが文字列 `await _reminderService.StartAsync()` と `await startup.StopAsync` を検索するが、製品コードは `StartAsync(cancellationToken)` および `Task.WhenAll` 内の `startup.StopAsync(token)` を使用しており、該当literalは0件。これらのsource testは必ずassert失敗する形だが、通常の469件Core suiteには当該Windows test fileが含まれず、クロスビルドもテストを実行しない。終了処理の動作自体が誤りとはこの証拠から言えない。実際の起動終了状態テストへ置き換え、少なくともsource assertionを現契約に整合させることを推奨。Windows test runtime未実施。

上記のP2確定/再現指摘はR-002、R-003、R-004、R-007の4件（うちfixture動作再現2件、構成依存静的証拠1件、テストliteral静的証拠1件）。P2候補はR-005、R-006の2件。P0/P1は今回の限定確認から判断できず、「なし」とは結論しない。

### 実施した配布確認

隔離コピーでPowerShell 7.5.4を用いたwin-x64 FDD/SCDのproduction publish scriptを実行したとの独立実行記録をレビューし、成果物のmanifest、全SHA256SUMS、runtime packsと既知のapp LICENSE未宣言の扱いを確認。FDDは65 manifest entries/66 checksum rows、SCDは522/523で全hash一致、依存UNKNOWNなし。これはLinux cross-publishの確認で、Windowsでの起動・PowerShell 5.1互換・公開に関する法的適合を証明しない。`README.md:158` のPowerShell版未指定と `[IO.Path]::GetRelativePath` の.NET Framework非対応に関するR-001はコード上の互換性指摘として残す。Windows PowerShell 5.1上の実行は未確認。アプリLICENSEは未宣言のまま。

### 確認範囲と未確認

今回の追加担当別実読範囲は限定的である。legacy importer 676行とその呼出経路は全文、MainViewModel.ImportExport 283行は全文を確認。DB/backupは `BackupService.cs` 879行、`CalendarRepositoryAtomicWriter.cs` 464行、`DatabaseRestoreRecoveryJournal.cs` 142行、`MainViewModel.BackupRestore.cs` 261行を全文確認との独立報告を受領したが、`CalendarRepository.cs` 2547行と関連テスト群は部分確認に留まる。通知ではSingleInstanceActivation、ReminderDeliveryLedger、App/App.xaml.cs、ApplicationStartupServiceと関連テストを全文または指定範囲で確認し、ReminderNotificationService等は部分確認。同期エンジン、UI全体、Windows/Core全テストも未完了。

テスト確認担当が全文読解したのはCore test 18ファイルとWindows source test 8ファイル。その他のテストは未確認または部分確認。文字列・ソース形状だけを見るテストの一部は実際の経路を保証しない。レポート対象382 tracked filesのうち今回完全レビュー済みと個別に数えられるファイル一覧はまだ確定していないため、網羅率を「完了」とせず、全体レビュー未完了とする。独立サブエージェントの報告は、上記の重要箇所をローカルコードと再照合した。未照合の大規模ファイルや旧mainとの差分187ファイルの機能別評価が残る。

今回のCloudでR-002とR-004は具体的に再現済みで、次の開発作業で修正・再検証が必要。R-003/R-007もテスト信頼性の修正が望まれる。したがってCloud必須作業は未完了で、local handoff gateは通過していない。Windows実機のUI、DPAPI、ACL、通知/tray/IPC、実際のファイルロックは独立したローカル受入れ項目として残す。

モデルについて、このターン開始時の実行環境表示はGPT-6.1 Terra、その後の実行環境表示はGPT-6 Lunaへ変わった。指定されたPhase 9Fモデル指定はGPT-6.2 Terra・軽だったため、モデル・推論強度とも実行環境と一致したことを確認できない。実際に呼び出された各サブエージェントのモデルも確認手段がなく、モデル上限を守ったとは断言しない。上限を超える別モデルを指定・呼出していない。

Superpowersは `using-superpowers`、`requesting-code-review`、`verification-before-completion` を読み、必須手順を計画・独立レビュー・証拠確認へ適用。独立レビュー担当を同期、DB/backup、配布、UI、通知、テストへ割り当てた。チーム利用枠の制限により一部担当の追加追跡は停止した。全体レビューは完了していない。
